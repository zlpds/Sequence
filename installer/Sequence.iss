#define AppName "Sequence"
#ifndef AppVersion
#define AppVersion "0.2.0"
#endif
#define AppPublisher "Sequence"
#define AppExeName "Sequence.exe"
#define AppUserModelId "Sequence.Editor"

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
Name: "{group}\Sequence"; Filename: "{app}\{#AppExeName}"; AppUserModelID: "{#AppUserModelId}"; Comment: "Edit video and audio"
Name: "{group}\Uninstall Sequence"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Sequence"; Filename: "{app}\{#AppExeName}"; AppUserModelID: "{#AppUserModelId}"; Comment: "Edit video and audio"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch Sequence"; Flags: nowait postinstall skipifsilent

[Registry]
Root: HKA; Subkey: "Software\Classes\.sequence"; ValueType: string; ValueName: ""; ValueData: "Sequence.Project"; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKA; Subkey: "Software\Classes\.sequence\OpenWithProgids"; ValueType: string; ValueName: "Sequence.Project"; ValueData: ""; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKA; Subkey: "Software\Classes\Sequence.Project"; ValueType: string; ValueName: ""; ValueData: "Sequence project"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Sequence.Project"; ValueType: string; ValueName: "AppUserModelID"; ValueData: "{#AppUserModelId}"
Root: HKA; Subkey: "Software\Classes\Sequence.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExeName},0"
Root: HKA; Subkey: "Software\Classes\Sequence.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "Sequence"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExeName},0"
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}\SupportedTypes"; ValueType: string; ValueName: ".sequence"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\{#AppExeName}"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExeName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\{#AppExeName}"; ValueType: string; ValueName: "Path"; ValueData: "{app}"
Root: HKA; Subkey: "Software\Sequence"; Flags: uninsdeletekeyifempty
Root: HKA; Subkey: "Software\Sequence\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "Sequence"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Sequence\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Edit video and audio on your own computer."
Root: HKA; Subkey: "Software\Sequence\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: "{app}\{#AppExeName},0"
Root: HKA; Subkey: "Software\Sequence\Capabilities\FileAssociations"; ValueType: string; ValueName: ".sequence"; ValueData: "Sequence.Project"
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "Sequence"; ValueData: "Software\Sequence\Capabilities"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Sequence.Video"; ValueType: string; ValueName: ""; ValueData: "Video"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Sequence.Video"; ValueType: string; ValueName: "FriendlyTypeName"; ValueData: "Video"
Root: HKA; Subkey: "Software\Classes\Sequence.Video\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExeName},0"
Root: HKA; Subkey: "Software\Classes\Sequence.Video\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\video\shell\EditInSequence"; ValueType: string; ValueName: ""; ValueData: "Edit in Sequence"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\video\shell\EditInSequence"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#AppExeName},0"
Root: HKA; Subkey: "Software\Classes\SystemFileAssociations\video\shell\EditInSequence\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""
Root: HKA; Subkey: "Software\Classes\.mp4\OpenWithProgids"; ValueType: string; ValueName: "Sequence.Video"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}\SupportedTypes"; ValueType: string; ValueName: ".mp4"; ValueData: ""
Root: HKA; Subkey: "Software\Sequence\Capabilities\FileAssociations"; ValueType: string; ValueName: ".mp4"; ValueData: "Sequence.Video"
Root: HKA; Subkey: "Software\Classes\.mov\OpenWithProgids"; ValueType: string; ValueName: "Sequence.Video"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}\SupportedTypes"; ValueType: string; ValueName: ".mov"; ValueData: ""
Root: HKA; Subkey: "Software\Sequence\Capabilities\FileAssociations"; ValueType: string; ValueName: ".mov"; ValueData: "Sequence.Video"
Root: HKA; Subkey: "Software\Classes\.m4v\OpenWithProgids"; ValueType: string; ValueName: "Sequence.Video"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}\SupportedTypes"; ValueType: string; ValueName: ".m4v"; ValueData: ""
Root: HKA; Subkey: "Software\Sequence\Capabilities\FileAssociations"; ValueType: string; ValueName: ".m4v"; ValueData: "Sequence.Video"
Root: HKA; Subkey: "Software\Classes\.mkv\OpenWithProgids"; ValueType: string; ValueName: "Sequence.Video"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}\SupportedTypes"; ValueType: string; ValueName: ".mkv"; ValueData: ""
Root: HKA; Subkey: "Software\Sequence\Capabilities\FileAssociations"; ValueType: string; ValueName: ".mkv"; ValueData: "Sequence.Video"
Root: HKA; Subkey: "Software\Classes\.webm\OpenWithProgids"; ValueType: string; ValueName: "Sequence.Video"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}\SupportedTypes"; ValueType: string; ValueName: ".webm"; ValueData: ""
Root: HKA; Subkey: "Software\Sequence\Capabilities\FileAssociations"; ValueType: string; ValueName: ".webm"; ValueData: "Sequence.Video"
Root: HKA; Subkey: "Software\Classes\.avi\OpenWithProgids"; ValueType: string; ValueName: "Sequence.Video"; ValueData: ""; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExeName}\SupportedTypes"; ValueType: string; ValueName: ".avi"; ValueData: ""
Root: HKA; Subkey: "Software\Sequence\Capabilities\FileAssociations"; ValueType: string; ValueName: ".avi"; ValueData: "Sequence.Video"

