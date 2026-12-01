# OmenCore Lite installer.
# Copies OmenCoreLite.exe and OmenCore.HardwareWorker.exe (from this script's folder) to C:\Program Files\OmenCoreLite,
# adds a Start menu shortcut and an entry in Settings > Apps (with an uninstaller), moves an existing
# "start with Windows" task to the new location, and starts Lite. Run "Install OmenCore Lite.cmd".
# Windows PowerShell 5.1 compatible.

$ErrorActionPreference = 'Stop'

$AppName    = 'OmenCore Lite'
$InstallDir = Join-Path $env:ProgramFiles 'OmenCoreLite'
$Files      = @('OmenCoreLite.exe', 'OmenCore.HardwareWorker.exe')
$UninstKey  = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OmenCoreLite'
$Shortcut   = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'OmenCore Lite.lnk'
$SourceDir  = $PSScriptRoot

function Test-Admin {
    $p = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    return $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Pause-Exit([int]$code) {
    Write-Host ''
    Read-Host 'Press Enter to close' | Out-Null
    exit $code
}

# Installing into Program Files needs admin: ask once and run this script again elevated.
if (-not (Test-Admin)) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    exit 0
}

Write-Host "Installing $AppName to $InstallDir" -ForegroundColor Cyan
Write-Host ''

foreach ($f in $Files) {
    if (-not (Test-Path (Join-Path $SourceDir $f))) {
        Write-Host "Missing $f next to this installer ($SourceDir)." -ForegroundColor Red
        Pause-Exit 1
    }
}

# Lite must exit by itself: on exit it hands the fans back to the BIOS. Killing it would skip that.
while (Get-Process -Name 'OmenCoreLite' -ErrorAction SilentlyContinue) {
    Write-Host 'OmenCore Lite is running. Exit it from its tray icon (right-click > Exit), then press Enter.' -ForegroundColor Yellow
    Read-Host | Out-Null
}
# The worker closes shortly after Lite.
for ($i = 0; $i -lt 20 -and (Get-Process -Name 'OmenCore.HardwareWorker' -ErrorAction SilentlyContinue); $i++) {
    Start-Sleep -Milliseconds 500
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
foreach ($f in $Files) {
    Copy-Item -Path (Join-Path $SourceDir $f) -Destination (Join-Path $InstallDir $f) -Force
    Write-Host "  copied $f"
}
Copy-Item -Path (Join-Path $SourceDir 'Uninstall-OmenCoreLite.ps1') -Destination (Join-Path $InstallDir 'Uninstall-OmenCoreLite.ps1') -Force

$exe = Join-Path $InstallDir 'OmenCoreLite.exe'
$version = (Get-Item $exe).VersionInfo.FileVersion

# Start menu shortcut (all users).
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($Shortcut)
$lnk.TargetPath = $exe
$lnk.WorkingDirectory = $InstallDir
$lnk.IconLocation = "$exe,0"
$lnk.Description = 'HP OMEN fan, mode and keyboard control'
$lnk.Save()
Write-Host '  Start menu shortcut added'

# Settings > Apps entry with an uninstaller.
New-Item -Path $UninstKey -Force | Out-Null
$uninstallCmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\Uninstall-OmenCoreLite.ps1`""
$values = @{
    DisplayName     = $AppName
    DisplayVersion  = $version
    Publisher       = 'OmenCore Lite'
    InstallLocation = $InstallDir
    DisplayIcon     = "$exe,0"
    UninstallString = $uninstallCmd
}
foreach ($k in $values.Keys) { Set-ItemProperty -Path $UninstKey -Name $k -Value $values[$k] }
Set-ItemProperty -Path $UninstKey -Name NoModify -Value 1 -Type DWord
Set-ItemProperty -Path $UninstKey -Name NoRepair -Value 1 -Type DWord
$sizeKb = [int](($Files | ForEach-Object { (Get-Item (Join-Path $InstallDir $_)).Length } | Measure-Object -Sum).Sum / 1KB)
Set-ItemProperty -Path $UninstKey -Name EstimatedSize -Value $sizeKb -Type DWord
Write-Host '  added to Settings > Apps'

# An existing "start with Windows" task (for example from an AppData copy) now points here.
$svc = New-Object -ComObject Schedule.Service
$svc.Connect()
$root = $svc.GetFolder('\')
try { $task = $root.GetTask('OmenCoreLite') } catch { $task = $null }
if ($task) {
    $def = $task.Definition
    foreach ($a in $def.Actions) { $a.Path = $exe; $a.WorkingDirectory = $InstallDir }
    # 6 = create or update, 3 = interactive token (same as Lite registers it)
    $root.RegisterTaskDefinition('OmenCoreLite', $def, 6, $null, $null, 3, $null) | Out-Null
    Write-Host '  "start with Windows" now starts the installed copy'
}
# The on-demand launch task is (re)created by Lite itself when it starts from Program Files.

Write-Host ''
Write-Host "$AppName $version installed." -ForegroundColor Green
Write-Host 'Starting it now. From now on, opening it does not ask for admin.'
Start-Process -FilePath $exe -WorkingDirectory $InstallDir
Pause-Exit 0
