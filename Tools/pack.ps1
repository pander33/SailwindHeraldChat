param(
    [string]$SailwindDir = '',
    [string]$SailwindCoopServerDll = ''
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$manifestPath = Join-Path $repo 'manifest.json'
if (-not (Test-Path $manifestPath)) {
    throw "Missing manifest.json at $manifestPath"
}

$manifest = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$modName = [string]$manifest.name
$version = [string]$manifest.version_number

$clientCsproj = Join-Path $repo 'SailwindHeraldChat.csproj'
$serverCsproj = Join-Path $repo 'ServerPlugin\SailwindHeraldChat.ServerPlugin.csproj'
$iconPath = Join-Path $repo 'icon.png'
$genIconScript = Join-Path $PSScriptRoot 'generate-icon.ps1'

if (-not (Test-Path $iconPath)) {
    & $genIconScript
    if ($LASTEXITCODE -ne 0) { throw 'generate-icon.ps1 failed.' }
}

$clientBuildArgs = @('build', $clientCsproj, '-c', 'Release', '--nologo', '-p:DeployToGame=false')
if (-not [string]::IsNullOrWhiteSpace($SailwindDir)) {
    $clientBuildArgs += "-p:SailwindDir=$SailwindDir"
}
Write-Host "=== Building Client Mod ==="
& dotnet @clientBuildArgs
if ($LASTEXITCODE -ne 0) { throw "Client build failed ($LASTEXITCODE)" }

$serverBuildArgs = @('build', $serverCsproj, '-c', 'Release', '--nologo')
if (-not [string]::IsNullOrWhiteSpace($SailwindCoopServerDll)) {
    $serverBuildArgs += "-p:SailwindCoopServerDll=$SailwindCoopServerDll"
}
Write-Host "=== Building Server Plugin ==="
& dotnet @serverBuildArgs
if ($LASTEXITCODE -ne 0) { throw "ServerPlugin build failed ($LASTEXITCODE)" }

$clientDll = Join-Path $repo 'bin\Release\SailwindHeraldChat.dll'
$serverDll = Join-Path $repo 'ServerPlugin\bin\Release\net10.0\SailwindHeraldChat.ServerPlugin.dll'
if (-not (Test-Path $clientDll)) { throw "Missing built client DLL: $clientDll" }
if (-not (Test-Path $serverDll)) { throw "Missing built server plugin DLL: $serverDll" }

$distDir = Join-Path $repo 'dist'
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function New-PosixZip {
    param(
        [string]$ZipPath,
        [hashtable]$Entries
    )
    if (Test-Path $ZipPath) {
        Remove-Item -LiteralPath $ZipPath -Force
    }
    $zip = [System.IO.Compression.ZipFile]::Open($ZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entryName in ($Entries.Keys | Sort-Object)) {
            $srcPath = $Entries[$entryName]
            if (-not (Test-Path $srcPath)) {
                throw "Missing package source file: $srcPath"
            }
            $posix = $entryName -replace '\\', '/'
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip,
                $srcPath,
                $posix,
                [System.IO.Compression.CompressionLevel]::Optimal)
        }
    }
    finally {
        $zip.Dispose()
    }

    $verify = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        if ($verify.Entries.Count -eq 0) {
            throw "Package is empty: $ZipPath"
        }
        foreach ($e in $verify.Entries) {
            if ($e.FullName.Contains('\')) {
                throw "Backslash entry found in zip $($ZipPath): $($e.FullName)"
            }
            if ($e.Length -le 0) {
                throw "Empty entry found in zip $($ZipPath): $($e.FullName)"
            }
        }
        Write-Host "Verified POSIX zip: $ZipPath ($($verify.Entries.Count) entries)"
    }
    finally {
        $verify.Dispose()
    }
}

$clientZip = Join-Path $distDir "$modName-$version.zip"
New-PosixZip -ZipPath $clientZip -Entries @{
    'manifest.json'                                            = $manifestPath
    'icon.png'                                                 = $iconPath
    'README.md'                                                = (Join-Path $repo 'README.md')
    'CHANGELOG.md'                                             = (Join-Path $repo 'CHANGELOG.md')
    'LICENSE'                                                  = (Join-Path $repo 'LICENSE')
    'BepInEx/plugins/SailwindHeraldChat/SailwindHeraldChat.dll' = $clientDll
}

$serverZip = Join-Path $distDir "$modName-ServerPlugin-$version.zip"
New-PosixZip -ZipPath $serverZip -Entries @{
    'server_plugins/SailwindHeraldChat.ServerPlugin.dll'  = $serverDll
    'server_plugins/SailwindHeraldChat.README.md'         = (Join-Path $repo 'README.md')
    'server_plugins/SailwindHeraldChat.LICENSE'           = (Join-Path $repo 'LICENSE')
}

Write-Host "Packaging complete."
