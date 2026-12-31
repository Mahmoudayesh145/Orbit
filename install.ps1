param(
    [switch]$Launch,
    [switch]$DesktopShortcut
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$releaseDir = Join-Path $root "bin\Release"
$sourceExe = Join-Path $releaseDir "OrbitLauncher.exe"
$sourceCfg = Join-Path $releaseDir "OrbitLauncher.exe.config"
$uninstallSrc = Join-Path $root "uninstall.ps1"

if (-not (Test-Path $sourceExe)) {
    Write-Host "Release binary not found; building first..." -ForegroundColor Yellow
    & (Join-Path $root "build.ps1") -Configuration Release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

# Stop running instance cleanly before updating installed binary
$running = Get-Process -Name "OrbitLauncher" -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping running OrbitLauncher instance..." -ForegroundColor Yellow
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 400
}

$installDir = Join-Path $env:LOCALAPPDATA "Programs\OrbitLauncher"
New-Item -ItemType Directory -Force -Path $installDir | Out-Null

$installedExe = Join-Path $installDir "OrbitLauncher.exe"
Copy-Item -Path $sourceExe -Destination $installedExe -Force
if (Test-Path $sourceCfg) {
    Copy-Item -Path $sourceCfg -Destination (Join-Path $installDir "OrbitLauncher.exe.config") -Force
}
if (Test-Path $uninstallSrc) {
    Copy-Item -Path $uninstallSrc -Destination (Join-Path $installDir "uninstall.ps1") -Force
}

# Create Start Menu shortcut so Windows Search / Start Menu immediately discovers OrbitLauncher
$programsDir = [Environment]::GetFolderPath("Programs")
$startMenuShortcut = Join-Path $programsDir "OrbitLauncher.lnk"

$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($startMenuShortcut)
$lnk.TargetPath = $installedExe
$lnk.WorkingDirectory = $installDir
$lnk.Description = "OrbitLauncher - Minimalist floating desktop application launcher"
$lnk.IconLocation = "$installedExe,0"
$lnk.Save()

if ($DesktopShortcut) {
    $desktopDir = [Environment]::GetFolderPath("Desktop")
    $desktopShortcutPath = Join-Path $desktopDir "OrbitLauncher.lnk"
    $dLnk = $shell.CreateShortcut($desktopShortcutPath)
    $dLnk.TargetPath = $installedExe
    $dLnk.WorkingDirectory = $installDir
    $dLnk.Description = "OrbitLauncher - Minimalist floating desktop application launcher"
    $dLnk.IconLocation = "$installedExe,0"
    $dLnk.Save()
}

# Register App Paths so Win+R ("OrbitLauncher") and Windows Search resolve cleanly
$appPathsKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\OrbitLauncher.exe"
New-Item -Path $appPathsKey -Force | Out-Null
Set-ItemProperty -Path $appPathsKey -Name "(default)" -Value $installedExe
Set-ItemProperty -Path $appPathsKey -Name "Path" -Value $installDir

# Register Uninstall metadata so it appears cleanly in Windows Settings -> Apps
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\OrbitLauncher"
New-Item -Path $uninstallKey -Force | Out-Null
Set-ItemProperty -Path $uninstallKey -Name "DisplayName" -Value "OrbitLauncher"
Set-ItemProperty -Path $uninstallKey -Name "DisplayIcon" -Value "$installedExe,0"
Set-ItemProperty -Path $uninstallKey -Name "DisplayVersion" -Value "1.0.0"
Set-ItemProperty -Path $uninstallKey -Name "Publisher" -Value "OrbitLauncher"
Set-ItemProperty -Path $uninstallKey -Name "InstallLocation" -Value $installDir
Set-ItemProperty -Path $uninstallKey -Name "NoModify" -Value 1 -Type DWord
Set-ItemProperty -Path $uninstallKey -Name "NoRepair" -Value 1 -Type DWord
$uninstallCmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$installDir\uninstall.ps1`""
Set-ItemProperty -Path $uninstallKey -Name "UninstallString" -Value $uninstallCmd

# If autostart was already enabled (in Run key or saved config), update command and StartupApproved bytes
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$approvedKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"
$configPath = Join-Path $env:LOCALAPPDATA "OrbitLauncher\config.json"
$configWantsStartup = $false
if (Test-Path $configPath) {
    try {
        $cfgJson = Get-Content -Path $configPath -Raw | ConvertFrom-Json
        if ($cfgJson.StartWithWindows -eq $true) { $configWantsStartup = $true }
    } catch { }
}
$existingRun = if (Test-Path $runKey) { (Get-ItemProperty -Path $runKey -Name "OrbitLauncher" -ErrorAction SilentlyContinue).OrbitLauncher } else { $null }
if ($existingRun -or $configWantsStartup) {
    New-Item -Path $runKey -Force | Out-Null
    Set-ItemProperty -Path $runKey -Name "OrbitLauncher" -Value "`"$installedExe`" --startup"
    New-Item -Path $approvedKey -Force | Out-Null
    $approvedBytes = [byte[]](0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00)
    Set-ItemProperty -Path $approvedKey -Name "OrbitLauncher" -Value $approvedBytes -Type Binary
}

# Notify Windows Shell to refresh Start Menu & icon caches for instant Search visibility
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ShellNotify {
    [DllImport("shell32.dll")]
    public static extern void SHChangeNotify(int wEventId, int uFlags, IntPtr dwItem1, IntPtr dwItem2);
}
'@ -ErrorAction SilentlyContinue
[ShellNotify]::SHChangeNotify(0x08000000, 0x0000, [IntPtr]::Zero, [IntPtr]::Zero)

Write-Host "Installed OrbitLauncher to: $installDir" -ForegroundColor Green
Write-Host "Start Menu shortcut created: $startMenuShortcut" -ForegroundColor Green
Write-Host "You can now open Windows Search and type 'OrbitLauncher' to launch it." -ForegroundColor Cyan

if ($Launch) {
    Start-Process -FilePath $installedExe
}
