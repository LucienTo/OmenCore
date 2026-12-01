; OmenCore Lite setup (Inno Setup 6). Built by build-lite.ps1, which passes:
;   /DMyAppVersion=<VERSION.txt>   /DSourceDir=<publish\lite-win-x64>   /DOutputDir=<artifacts>
; Installs to Program Files (the no-prompt launch task is only safe from an admin-only folder), adds a Start menu
; shortcut and an uninstaller, and lets Lite register its own scheduled tasks.

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\lite-win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define MyAppName "OmenCore Lite"
#define MyAppExe "OmenCoreLite.exe"

[Setup]
; Never change AppId: it is how Windows recognises an update of the same app.
AppId={{0A37F305-C54C-4FCF-B0B9-1A7AF472614C}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher=OmenCore Lite
AppPublisherURL=https://github.com/LucienTo/OmenCore
AppSupportURL=https://github.com/LucienTo/OmenCore/issues
DefaultDirName={autopf}\OmenCoreLite
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
LicenseFile=..\LICENSE
SetupIconFile=..\src\OmenCore.Lite\Assets\OmenCoreLite.ico
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
OutputDir={#OutputDir}
OutputBaseFilename=OmenCoreLite-{#MyAppVersion}-Setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
VersionInfoVersion={#MyAppVersion}
; Lite holds this mutex while it runs. Setup asks you to exit it from the tray: Lite hands the fans back to the BIOS
; when it exits, so it must not be force-closed (hence also no Restart Manager closing).
AppMutex=OmenCoreLite_SingleInstance_Mutex
CloseApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startup"; Description: "Start OmenCore Lite when I sign in to Windows"

[Files]
Source: "{#SourceDir}\OmenCoreLite.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\OmenCore.HardwareWorker.exe"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; Left behind by the earlier script installer.
Type: files; Name: "{app}\Uninstall-OmenCoreLite.ps1"

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Comment: "HP OMEN fan, mode and keyboard control"

[Run]
; Lite registers (or removes) its own log-on task, pointing at this install.
Filename: "{app}\{#MyAppExe}"; Parameters: "--register-startup"; Tasks: startup; Flags: runhidden waituntilterminated
Filename: "{app}\{#MyAppExe}"; Parameters: "--unregister-startup"; Tasks: not startup; Flags: runhidden waituntilterminated
Filename: "{app}\{#MyAppExe}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/delete /tn ""OmenCoreLite"" /f"; Flags: runhidden; RunOnceId: "DelStartupTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/delete /tn ""OmenCoreLite Launch"" /f"; Flags: runhidden; RunOnceId: "DelLaunchTask"

[Code]
// The earlier script installer registered its own Apps entry; remove it so the app is listed once.
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    RegDeleteKeyIncludingSubkeys(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\OmenCoreLite');
end;
