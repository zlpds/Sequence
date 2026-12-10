#define AppName "Sequence"
#ifndef AppVersion
#define AppVersion "0.2.0"
#endif
#define AppPublisher "Sequence"
#define AppExeName "Sequence.exe"

[Setup]
AppId={{766B85AA-1858-4C67-9F5E-D790072BB2E5}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL=https://github.com/zlpds/Sequence
AppSupportURL=https://github.com/zlpds/Sequence/issues
AppUpdatesURL=https://github.com/zlpds/Sequence/releases
DefaultDirName={autopf}\Sequence
DefaultGroupName=Sequence
DisableProgramGroupPage=yes
OutputDir=..\builds
OutputBaseFilename=SequenceSetup
SetupIconFile=..\src\Sequence.App\Assets\Sequence.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\{#AppExeName}
ChangesAssociations=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[InstallDelete]
Type: files; Name: "{app}\*.dll"

[Files]
Source: "..\builds\Sequence\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Sequence"; Filename: "{app}\{#AppExeName}"
Name: "{group}\Uninstall Sequence"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Sequence"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch Sequence"; Flags: nowait postinstall skipifsilent

[Registry]
Root: HKA; Subkey: "Software\Classes\.sequence"; ValueType: string; ValueName: ""; ValueData: "Sequence.Project"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Sequence.Project"; ValueType: string; ValueName: ""; ValueData: "Sequence project"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Sequence.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExeName},0"
Root: HKA; Subkey: "Software\Classes\Sequence.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""

