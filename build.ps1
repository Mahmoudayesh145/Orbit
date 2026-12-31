param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release",
    [switch]$Run,
    [switch]$Install
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$msbuild = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
$proj = Join-Path $root "OrbitLauncher.csproj"

if (-not (Test-Path $msbuild)) {
    throw "MSBuild not found at $msbuild"
}

Write-Host "Building OrbitLauncher ($Configuration|x64)..." -ForegroundColor Cyan
& $msbuild $proj /t:Rebuild /p:Configuration=$Configuration /p:Platform=x64 /nologo /v:m
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$exe = Join-Path $root "bin\$Configuration\OrbitLauncher.exe"
Write-Host "Built: $exe" -ForegroundColor Green

if ($Install) {
    $installScript = Join-Path $root "install.ps1"
    if ($Run) {
        & $installScript -Launch
    } else {
        & $installScript
    }
    exit $LASTEXITCODE
}

if ($Run) {
    Start-Process -FilePath $exe
}
