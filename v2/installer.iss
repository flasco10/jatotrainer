; jatotrainer v2 installer. Same AppId and folder as v1's installer.iss, so it upgrades a v1 install in place
; (and v1's in-app updater, which runs any newer "*-Setup.exe" release silently, moves v1 users to v2).
; Build: publish-win-x64.ps1 first, then ISCC v2\installer.iss (CI passes /DAppVersion=<tag>).
#define AppName "jatotrainer"
#ifndef AppVersion
  #define AppVersion "2.3.1"
#endif
; Only for local install tests: a different AppId keeps a test install apart from the real one.
#ifndef AppIdGuid
  #define AppIdGuid "{7C6A5D83-BAC3-41AA-BAA4-D6382FC1D287}"
#endif

[Setup]
AppId={{#AppIdGuid}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=jatotrainer
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
LicenseFile=..\LICENSE
DefaultDirName={localappdata}\Programs\jatotrainer
DefaultGroupName=jatotrainer
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\installer-output
OutputBaseFilename=jatotrainer-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\assets\jatotrainer.ico
UninstallDisplayIcon={app}\jatotrainer.exe
CloseApplications=yes
SetupLogging=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[InstallDelete]
; v1's Python runtime and its separate osu! reader: v2 is one exe. Without this they'd stay behind forever
; (the old installer only ever added files, which is how v1 installs grew to ~450 MB).
Type: filesandordirs; Name: "{app}\_internal"
Type: files; Name: "{app}\Jatotrainer.OsuReader.exe"

[Files]
; Installed as jatotrainer.exe so v1's shortcuts, uninstall entry and "reopen after update" keep working.
Source: "dist\win-x64\Jatotrainer.App.exe"; DestDir: "{app}"; DestName: "jatotrainer.exe"; Flags: ignoreversion
Source: "dist\win-x64\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "dist\win-x64\FFMPEG-BUILD.txt"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist
Source: "dist\win-x64\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs skipifsourcedoesntexist

Source: "dist\win-x64\minacalc\*"; DestDir: "{app}\minacalc"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{group}\jatotrainer"; Filename: "{app}\jatotrainer.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\jatotrainer"; Filename: "{app}\jatotrainer.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\jatotrainer.exe"; Description: "Launch jatotrainer"; Flags: nowait postinstall skipifsilent
; In-app updates install silently, so reopen the app afterwards.
Filename: "{app}\jatotrainer.exe"; Flags: nowait; Check: WizardSilent
