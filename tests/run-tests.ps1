$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$wpfDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
$appExe = Join-Path $root "bin\Release\OrbitLauncher.exe"
$testSrc = Join-Path $root "tests\TestRunner.cs"
$testExe = Join-Path $root "bin\Release\OrbitLauncher.Tests.exe"

if (-not (Test-Path $appExe)) {
    throw "Build OrbitLauncher.exe first via build.ps1"
}

Write-Host "Compiling automated test runner..." -ForegroundColor Cyan
& $csc /nologo /platform:x64 /target:exe `
    /out:$testExe `
    /reference:$appExe `
    /reference:"System.dll" `
    /reference:"System.Core.dll" `
    /reference:"System.Drawing.dll" `
    /reference:"System.Runtime.Serialization.dll" `
    /reference:"$wpfDir\WindowsBase.dll" `
    /reference:"$wpfDir\PresentationCore.dll" `
    /reference:"$wpfDir\PresentationFramework.dll" `
    /reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Xaml.dll" `
    $testSrc

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "Executing automated tests..." -ForegroundColor Cyan
& $testExe
exit $LASTEXITCODE
