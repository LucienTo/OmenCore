# OmenCore Lite uninstaller (run from Settings > Apps, or directly). Windows PowerShell 5.1 compatible.
# Removes the program folder, both scheduled tasks, the Start menu shortcut and the Apps entry.
# Settings in %APPDATA%\OmenCoreLite are kept unless you choose to delete them.

$ErrorActionPreference = 'Stop'

$InstallDir = Join-Path $env:ProgramFiles 'OmenCoreLite'
$UninstKey  = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OmenCoreLite'
$Shortcut   = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'OmenCore Lite.lnk'

$p = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    exit 0
}

Write-Host 'Uninstalling OmenCore Lite' -ForegroundColor Cyan

# Lite must exit by itself so it hands the fans back to the BIOS.
while (Get-Process -Name 'OmenCoreLite' -ErrorAction SilentlyContinue) {
    Write-Host 'OmenCore Lite is running. Exit it from its tray icon (right-click > Exit), then press Enter.' -ForegroundColor Yellow
    Read-Host | Out-Null
}
for ($i = 0; $i -lt 20 -and (Get-Process -Name 'OmenCore.HardwareWorker' -ErrorAction SilentlyContinue); $i++) {
    Start-Sleep -Milliseconds 500
}

$svc = New-Object -ComObject Schedule.Service
$svc.Connect()
$root = $svc.GetFolder('\')
foreach ($name in @('OmenCoreLite', 'OmenCoreLite Launch')) {
    try { $root.DeleteTask($name, 0); Write-Host "  task '$name' removed" } catch { }
}

if (Test-Path $Shortcut) { Remove-Item -Force $Shortcut; Write-Host '  Start menu shortcut removed' }
if (Test-Path $UninstKey) { Remove-Item -Recurse -Force $UninstKey; Write-Host '  removed from Settings > Apps' }

$settings = Join-Path $env:APPDATA 'OmenCoreLite'
if (Test-Path $settings) {
    $answer = Read-Host "Also delete your settings in $settings ? (y/n)"
    if ($answer -match '^[yY]') { Remove-Item -Recurse -Force $settings; Write-Host '  settings removed' }
}

# This script lives in the folder it deletes: remove the folder from a separate process once this one has exited.
if (Test-Path $InstallDir) {
    Start-Process cmd.exe -WindowStyle Hidden -ArgumentList "/c timeout /t 2 /nobreak >nul & rmdir /s /q `"$InstallDir`""
    Write-Host '  program folder removed'
}

Write-Host ''
Write-Host 'OmenCore Lite is uninstalled.' -ForegroundColor Green
Read-Host 'Press Enter to close' | Out-Null
