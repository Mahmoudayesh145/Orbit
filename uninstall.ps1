$ErrorActionPreference = "SilentlyContinue"

$running = Get-Process -Name "OrbitLauncher" -ErrorAction SilentlyContinue
if ($running) {
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 400
}

$programsDir = [Environment]::GetFolderPath("Programs")
$startMenuShortcut = Join-Path $programsDir "OrbitLauncher.lnk"
if (Test-Path $startMenuShortcut) { Remove-Item -Force $startMenuShortcut }

$desktopDir = [Environment]::GetFolderPath("Desktop")
$desktopShortcutPath = Join-Path $desktopDir "OrbitLauncher.lnk"
if (Test-Path $desktopShortcutPath) { Remove-Item -Force $desktopShortcutPath }

Remove-Item -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\OrbitLauncher.exe" -Recurse -Force
Remove-Item -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\OrbitLauncher" -Recurse -Force

$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (Test-Path $runKey) {
    Remove-ItemProperty -Path $runKey -Name "OrbitLauncher" -ErrorAction SilentlyContinue
}
$approvedKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"
if (Test-Path $approvedKey) {
    Remove-ItemProperty -Path $approvedKey -Name "OrbitLauncher" -ErrorAction SilentlyContinue
}

$installDir = Join-Path $env:LOCALAPPDATA "Programs\OrbitLauncher"
if (Test-Path $installDir) {
    Remove-Item -Path $installDir -Recurse -Force
}

Write-Host "OrbitLauncher has been uninstalled." -ForegroundColor Green
