param(
    [string]$SailwindDir = '',
    [string]$SailwindCoopServerDll = ''
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$clientSmoke = Join-Path $repo 'Tools\HeraldClientSmoke\HeraldClientSmoke.csproj'
$serverSmoke = Join-Path $repo 'Tools\HeraldServerSmoke\HeraldServerSmoke.csproj'
$packScript = Join-Path $PSScriptRoot 'pack.ps1'

Write-Host "=== Step 1: Build & Package Verification ==="
$packArgs = @{}
if (-not [string]::IsNullOrWhiteSpace($SailwindDir)) { $packArgs['SailwindDir'] = $SailwindDir }
if (-not [string]::IsNullOrWhiteSpace($SailwindCoopServerDll)) { $packArgs['SailwindCoopServerDll'] = $SailwindCoopServerDll }
& $packScript @packArgs
if ($LASTEXITCODE -ne 0) { throw "pack.ps1 failed ($LASTEXITCODE)" }

Write-Host "`n=== Step 2: HeraldClientSmoke (net46 + Cecil + Solo/Bound) ==="
$cArgs = @('run', '--project', $clientSmoke, '-c', 'Release', '--nologo')
if (-not [string]::IsNullOrWhiteSpace($SailwindDir)) { $cArgs += @("-p:SailwindDir=$SailwindDir", '--', $SailwindDir) }
& dotnet @cArgs
if ($LASTEXITCODE -ne 0) { throw "HeraldClientSmoke failed ($LASTEXITCODE)" }

Write-Host "`n=== Step 3: HeraldServerSmoke (net10.0 ServerPluginHost) ==="
$sArgs = @('run', '--project', $serverSmoke, '-c', 'Release', '--nologo')
if (-not [string]::IsNullOrWhiteSpace($SailwindCoopServerDll)) { $sArgs += "-p:SailwindCoopServerDll=$SailwindCoopServerDll" }
& dotnet @sArgs
if ($LASTEXITCODE -ne 0) { throw "HeraldServerSmoke failed ($LASTEXITCODE)" }

Write-Host "`n=== Step 4: git diff --check ==="
& git -C $repo diff --check
if ($LASTEXITCODE -ne 0) { throw "git diff --check found whitespace issues." }

Write-Host "`nALL VERIFICATION CHECKS PASSED."
