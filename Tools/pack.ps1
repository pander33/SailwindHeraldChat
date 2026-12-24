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
if ([string]::IsNullOrWhiteSpace($modName)) { throw 'manifest.json is missing a name.' }
if ([string]$manifest.description -and ([string]$manifest.description).Length -gt 250) {
    throw "manifest.json description exceeds 250 characters ($(([string]$manifest.description).Length))"
}

$pluginSource = Get-Content (Join-Path $repo 'HeraldChatPlugin.cs') -Raw
if ($pluginSource -notmatch 'ModVersion\s*=\s*"(\d+\.\d+\.\d+)"') {
    throw 'Could not find HeraldChatPlugin.ModVersion in HeraldChatPlugin.cs'
}
$codeVersion = $Matches[1]
if ($codeVersion -ne $version) {
    throw "manifest.json version_number ($version) does not match HeraldChatPlugin.ModVersion ($codeVersion)"
}

$clientCsproj = Join-Path $repo 'SailwindHeraldChat.csproj'
$serverCsproj = Join-Path $repo 'ServerPlugin\SailwindHeraldChat.ServerPlugin.csproj'
$iconPath = Join-Path $repo 'icon.png'
$genIconScript = Join-Path $PSScriptRoot 'generate-icon.ps1'

if (-not (Test-Path $iconPath)) {
    & $genIconScript
    if ($LASTEXITCODE -ne 0) { throw 'generate-icon.ps1 failed.' }
}

$pngBytes = [System.IO.File]::ReadAllBytes($iconPath)
if ($pngBytes.Length -lt 24 -or $pngBytes[0] -ne 0x89 -or $pngBytes[1] -ne 0x50 -or $pngBytes[2] -ne 0x4E -or $pngBytes[3] -ne 0x47) {
    throw 'icon.png is not a valid PNG image'
}
$w = ([int]$pngBytes[16] -shl 24) -bor ([int]$pngBytes[17] -shl 16) -bor ([int]$pngBytes[18] -shl 8) -bor [int]$pngBytes[19]
$h = ([int]$pngBytes[20] -shl 24) -bor ([int]$pngBytes[21] -shl 16) -bor ([int]$pngBytes[22] -shl 8) -bor [int]$pngBytes[23]
if ($w -ne 256 -or $h -ne 256) {
    throw "icon.png must be 256x256 for Thunderstore (actual: ${w}x${h})"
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
$serverManifest = Join-Path $repo 'ServerPlugin\bin\Release\net10.0\SailwindHeraldChat.ServerPlugin.plugin.json'
if (-not (Test-Path $clientDll)) { throw "Missing built client DLL: $clientDll" }
if (-not (Test-Path $serverDll)) { throw "Missing built server plugin DLL: $serverDll" }
if (-not (Test-Path $serverManifest)) { throw "Missing server plugin manifest: $serverManifest" }
$serverAssemblyVersion = [Reflection.AssemblyName]::GetAssemblyName($serverDll).Version.ToString(3)
$serverPermissionVersion = [string](Get-Content $serverManifest -Raw -Encoding UTF8 | ConvertFrom-Json).version
if ($serverAssemblyVersion -ne $version -or $serverPermissionVersion -ne $version) {
    throw "Server plugin assembly ($serverAssemblyVersion) and permission manifest ($serverPermissionVersion) must match release $version"
}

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

$thunderstoreZip = Join-Path $distDir "$modName-$version-thunderstore.zip"
New-PosixZip -ZipPath $thunderstoreZip -Entries @{
    'manifest.json'            = $manifestPath
    'icon.png'                 = $iconPath
    'README.md'                = (Join-Path $repo 'README.md')
    'CHANGELOG.md'             = (Join-Path $repo 'CHANGELOG.md')
    'LICENSE'                  = (Join-Path $repo 'LICENSE')
    'SailwindHeraldChat.dll'   = $clientDll
    'world-content.herald-scroll.json' = (Join-Path $repo 'world-content.herald-scroll.json')
}

$clientZip = Join-Path $distDir "$modName-$version.zip"
New-PosixZip -ZipPath $clientZip -Entries @{
    'manifest.json'                                            = $manifestPath
    'icon.png'                                                 = $iconPath
    'README.md'                                                = (Join-Path $repo 'README.md')
    'CHANGELOG.md'                                             = (Join-Path $repo 'CHANGELOG.md')
    'LICENSE'                                                  = (Join-Path $repo 'LICENSE')
    'BepInEx/plugins/SailwindHeraldChat/SailwindHeraldChat.dll' = $clientDll
    'world-content.herald-scroll.json' = (Join-Path $repo 'world-content.herald-scroll.json')
}

$serverZip = Join-Path $distDir "$modName-ServerPlugin-$version.zip"
New-PosixZip -ZipPath $serverZip -Entries @{
    'server_plugins/SailwindHeraldChat.ServerPlugin.dll'         = $serverDll
    'server_plugins/SailwindHeraldChat.ServerPlugin.plugin.json' = $serverManifest
    'server_plugins/SailwindHeraldChat.README.md'                = (Join-Path $repo 'README.md')
    'server_plugins/SailwindHeraldChat.LICENSE'                  = (Join-Path $repo 'LICENSE')
    'world-content.herald-scroll.json' = (Join-Path $repo 'world-content.herald-scroll.json')
}

Write-Host "Packaging complete."
Write-Host "  Thunderstore: $thunderstoreZip"
Write-Host "  Manual/GitHub: $clientZip"
Write-Host "  Server plugin: $serverZip"
