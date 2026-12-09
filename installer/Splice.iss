#define AppName "Splice"
#define AppVersion "0.1.0"
#define AppPublisher "Splice"
#define AppExeName "Splice.exe"

[Setup]
AppId={{766B85AA-1858-4C67-9F5E-D790072BB2E5}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\Splice
DefaultGroupName=Splice
OutputDir=..\builds
OutputBaseFilename=SpliceSetup
SetupIconFile=..\src\Splice.App\Assets\Splice.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
UninstallDisplayIcon={app}\{#AppExeName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "..\builds\Splice\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Splice"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\Splice"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch Splice"; Flags: nowait postinstall skipifsilent

[Registry]
Root: HKA; Subkey: "Software\Classes\.splice"; ValueType: string; ValueName: ""; ValueData: "Splice.Project"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Splice.Project"; ValueType: string; ValueName: ""; ValueData: "Splice project"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Splice.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExeName},0"
Root: HKA; Subkey: "Software\Classes\Splice.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""

