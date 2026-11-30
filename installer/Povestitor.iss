; Inno Setup 6 script for Povestitor. Built by release.ps1 when Inno Setup is installed (https://jrsoftware.org/isinfo.php).
; Installs for the current user only (no administrator rights), into %LocalAppData%\Programs\Povestitor.
; The library lives in %LocalAppData%\Povestitor\Data (the "installed" marker tells the program), so it survives
; updates and uninstalling; the Whisper model is downloaded by the program itself, only when asked.

#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\Povestitor"
#endif

[Setup]
AppId={{6F0C2B8E-6C55-4E58-9A2B-3C4B1F6D7A21}
AppName=Povestitor
AppVersion={#AppVersion}
AppPublisher=Digital Immersive Box
AppPublisherURL=https://digitalimmersivebox.com
DefaultDirName={localappdata}\Programs\Povestitor
DefaultGroupName=Povestitor
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=Povestitor-{#AppVersion}-setup
SetupIconFile=..\src\Povestitor\Assets\povestitor.ico
UninstallDisplayIcon={app}\Povestitor.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
LicenseFile=..\THIRD-PARTY-NOTICES.txt

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "Data\*,Models\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "installed.txt"; DestDir: "{app}"; DestName: "installed"; Flags: ignoreversion

[Icons]
Name: "{group}\Povestitor"; Filename: "{app}\Povestitor.exe"
Name: "{autodesktop}\Povestitor"; Filename: "{app}\Povestitor.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Povestitor.exe"; Description: "{cm:LaunchProgram,Povestitor}"; Flags: nowait postinstall skipifsilent
