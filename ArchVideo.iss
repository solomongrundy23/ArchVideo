#define MyAppName "ArchVideo"
#define MyAppVersion "1.0.3"
#define MyAppPublisher "solomongrundy23"
#define MyAppExeName "ArchVideo.exe"

[Setup]
AppId={{0FC74DA0-7B8E-482A-B8E6-59F73FF82B4C}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\ArchVideo
DefaultGroupName=ArchVideo
DisableProgramGroupPage=yes
OutputDir=dist
OutputBaseFilename=ArchVideo-Setup-{#MyAppVersion}
SetupIconFile=Assets\AppIcon.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked

[Files]
Source: "bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\ArchVideo"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall ArchVideo"; Filename: "{uninstallexe}"
Name: "{autodesktop}\ArchVideo"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch ArchVideo"; Flags: nowait postinstall skipifsilent
