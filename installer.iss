#ifndef AppVer
  #define AppVer "1.1.0"
#endif
[Setup]
AppName=Void Launcher
AppVersion={#AppVer}
CloseApplications=yes
DefaultDirName={autopf}\VoidLauncher
DefaultGroupName=Void Launcher
PrivilegesRequired=lowest
OutputDir=output
OutputBaseFilename=VoidLauncher-Setup
ArchitecturesAllowed=x64compatible
Compression=lzma2
SolidCompression=yes

[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: recursesubdirs

[Icons]
Name: "{group}\Void Launcher"; Filename: "{app}\VoidLauncher.exe"
Name: "{autodesktop}\Void Launcher"; Filename: "{app}\VoidLauncher.exe"

[Run]
Filename: "{app}\VoidLauncher.exe"; Description: "Uruchom Void Launcher"; Flags: nowait postinstall
