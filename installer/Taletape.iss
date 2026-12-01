; Inno Setup 6 script for Taletape. Built by release.ps1 when Inno Setup is installed (https://jrsoftware.org/isinfo.php).
; Installs for the current user only (no administrator rights), into %LocalAppData%\Programs\Taletape.
; The library lives in %LocalAppData%\Taletape\Data (the "installed" marker tells the program), so it survives
; updates and uninstalling; the Whisper model is downloaded by the program itself, only when asked.

#ifndef AppVersion
  #define AppVersion "1.2.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\Taletape"
#endif

[Setup]
; Same AppId as when the app was called Povestitor, so this installs over that copy as an update.
AppId={{6F0C2B8E-6C55-4E58-9A2B-3C4B1F6D7A21}
AppName=Taletape
AppVersion={#AppVersion}
AppPublisher=Digital Immersive Box
AppPublisherURL=https://digitalimmersivebox.com
DefaultDirName={localappdata}\Programs\Taletape
DefaultGroupName=Taletape
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=Taletape-{#AppVersion}-setup
SetupIconFile=..\src\Taletape\Assets\taletape.ico
UninstallDisplayIcon={app}\Taletape.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
LicenseFile=..\THIRD-PARTY-NOTICES.txt

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Left over from when the app was called Povestitor (the library is elsewhere and is not touched).
Type: files; Name: "{app}\Povestitor.*"
Type: files; Name: "{group}\Povestitor.lnk"
Type: files; Name: "{autodesktop}\Povestitor.lnk"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "Data\*,Models\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "installed.txt"; DestDir: "{app}"; DestName: "installed"; Flags: ignoreversion

[Icons]
Name: "{group}\Taletape"; Filename: "{app}\Taletape.exe"
Name: "{autodesktop}\Taletape"; Filename: "{app}\Taletape.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Taletape.exe"; Description: "{cm:LaunchProgram,Taletape}"; Flags: nowait postinstall skipifsilent
