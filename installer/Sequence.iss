#define AppName "Sequence"
#ifndef AppVersion
#define AppVersion "0.2.0"
#endif
#define AppPublisher "Sequence"
#define AppExeName "Sequence.exe"
#define AppUserModelId "Sequence.Editor"
#define SpeechEngineUrl "https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-x64.zip"
#define SpeechEngineSha256 "ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b"
#define SpeechModelUrl "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base-q5_1.bin"
#define SpeechModelFile "ggml-base-q5_1.bin"
#define SpeechModelSha256 "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898"

[Setup]
#ifdef Test
AppId={{0D7B3A4E-5A55-4E8B-9C1B-5E7E0F2C9A11}
OutputBaseFilename=SequenceSetupTest
DefaultGroupName=Sequence Test
Compression=none
#else
AppId={{766B85AA-1858-4C67-9F5E-D790072BB2E5}
OutputBaseFilename=SequenceSetup
DefaultGroupName=Sequence
ChangesAssociations=yes
#endif
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL=https://github.com/zlpds/Sequence
AppSupportURL=https://github.com/zlpds/Sequence/issues
AppUpdatesURL=https://github.com/zlpds/Sequence/releases
DefaultDirName={autopf}\Sequence
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableReadyPage=yes
DisableDirPage=auto
OutputDir=..\builds
SetupIconFile=..\src\Sequence.App\Assets\Sequence.ico
#ifndef Test
Compression=lzma2
SolidCompression=yes
#endif
WizardStyle=modern dark hidebevels
WizardBackColor=#1F1F22
WizardImageFile=Side1.png,Side2.png
WizardSmallImageFile=Small58.png,Small116.png
WizardImageBackColor=#161618
WizardSmallImageBackColor=#1F1F22
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\{#AppExeName}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
SetupWindowTitle=Install %1
WizardSelectDir=Where should Sequence go?
SelectDirDesc=It installs for you only, so it doesn't need admin rights.
SelectDirLabel3=Sequence will be installed in this folder.
WizardSelectComponents=Choose what to install
SelectComponentsDesc=Everything is ticked. Untick what you don't need.
SelectComponentsLabel2=You can add or remove any of these later in Plugins > Manage plugins, so Sequence can be as light as you like.
ButtonInstall=&Install
WizardInstalling=Installing Sequence
InstallingLabel=This takes about a minute.
FinishedHeadingLabel=Sequence is ready
FinishedLabelNoIcons=Sequence is installed.
FinishedLabel=Sequence is installed. Open it from the Start menu any time.
ClickFinish=
StatusExtractFiles=Copying Sequence…
StatusCreateIcons=Adding shortcuts…
StatusCreateRegistryEntries=Setting up file types…
StatusSavingUninstall=Finishing…
RunEntryExec=Open Sequence

[Types]
Name: "custom"; Description: "Custom"; Flags: iscustom

[Components]
Name: "main"; Description: "Sequence"; Types: custom; Flags: fixed
Name: "mcp"; Description: "AI app connector (MCP), so ChatGPT, Claude and other AI apps can work in your projects when you ask them"; Types: custom
Name: "voice"; Description: "Voice isolation model, to take noise out from behind voices"; Types: custom
Name: "speech"; Description: "Speech to text, for transcripts, captions and cutting by words (downloads 69 MB)"; Types: custom; ExtraDiskSpaceRequired: 69000000
Name: "desktop"; Description: "Desktop shortcut"; Types: custom

[InstallDelete]
Type: files; Name: "{app}\{#AppExeName}"
Type: files; Name: "{app}\*.dll"
Type: filesandordirs; Name: "{app}\plugins\McpServer"; Components: not mcp
Type: files; Name: "{app}\Models\rnnoise-sh.rnnn"; Components: not voice

[UninstallDelete]
Type: filesandordirs; Name: "{app}\plugins"
Type: filesandordirs; Name: "{app}\Models"
Type: filesandordirs; Name: "{app}\extras"

[Files]
Source: "..\builds\Sequence\*"; Excludes: "\{#AppExeName},\plugins\McpServer\*,\Models\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: main
Source: "..\builds\Sequence\plugins\McpServer\*"; DestDir: "{app}\plugins\McpServer"; Flags: ignoreversion; Components: mcp
Source: "..\builds\Sequence\Models\*"; DestDir: "{app}\Models"; Flags: ignoreversion; Components: voice
; Last, so nothing can open Sequence while its files are half replaced.
Source: "..\builds\Sequence\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion; Components: main

[Icons]
Name: "{group}\Sequence"; Filename: "{app}\{#AppExeName}"; AppUserModelID: "{#AppUserModelId}"; Comment: "Edit video and audio"
Name: "{group}\Uninstall Sequence"; Filename: "{uninstallexe}"
#ifdef Test
Name: "{autodesktop}\Sequence Test"; Filename: "{app}\{#AppExeName}"; Components: desktop
#else
Name: "{autodesktop}\Sequence"; Filename: "{app}\{#AppExeName}"; AppUserModelID: "{#AppUserModelId}"; Comment: "Edit video and audio"; Components: desktop
#endif

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Open Sequence"; Flags: nowait postinstall skipifsilent

#ifndef Test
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
Root: HKCU; Subkey: "Software\Microsoft\DirectX\UserGpuPreferences"; ValueType: none; ValueName: "{app}\{#AppExeName}"; Flags: uninsdeletevalue dontcreatekey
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
#endif

[Code]
const
  Accent = $F0B86C;
  Muted = $A8A0A0;
  Bright = $EAE8E8;
  Track = $2F2B2B;
  Panel = $221F1F;
  Edge = $433C3C;

var
  Updating: Boolean;
  Heading, Detail: TNewStaticText;
  Groove, Fill: TBitmapImage;
  SpeechMissed: Boolean;

function OpenProcess(Access: LongWord; Inherit: Boolean; Id: LongWord): THandle;
external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: LongWord): LongWord;
external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
external 'CloseHandle@kernel32.dll stdcall';

function DataFolder: String;
begin
  Result := ExpandConstant('{%SEQUENCE_DATA_FOLDER|{localappdata}\Sequence}');
end;

function SpeechFolder: String;
begin
  Result := DataFolder + '\Speech';
end;

function Asked(const Name: String): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
    if Pos(Uppercase(Name), Uppercase(ParamStr(Index))) = 1 then
      Result := True;
end;

procedure ShowProgress(const Done, Total: Int64);
begin
  if (Fill <> nil) and (Total > 0) then
    Fill.Width := Round(Groove.Width * Done / Total);
end;

function Downloading(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  ShowProgress(Progress, ProgressMax);
  Result := True;
end;

procedure SetText(const Text: String);
begin
  if Detail <> nil then
    Detail.Caption := Text
  else
    WizardForm.StatusLabel.Caption := Text;
end;

procedure FetchSpeech;
begin
  if FileExists(SpeechFolder + '\bin\whisper-cli.exe') and FileExists(SpeechFolder + '\models\{#SpeechModelFile}') then
    Exit;
  try
    ForceDirectories(SpeechFolder + '\models');
    if not FileExists(SpeechFolder + '\bin\whisper-cli.exe') then
    begin
      SetText('Downloading speech to text…');
      DownloadTemporaryFile('{#SpeechEngineUrl}', 'engine.zip', '{#SpeechEngineSha256}', @Downloading);
      FileCopy(ExpandConstant('{tmp}\engine.zip'), SpeechFolder + '\engine.zip', False);
    end;

    if not FileExists(SpeechFolder + '\models\{#SpeechModelFile}') then
    begin
      SetText('Downloading the speech model…');
      DownloadTemporaryFile('{#SpeechModelUrl}', '{#SpeechModelFile}', '{#SpeechModelSha256}', @Downloading);
      FileCopy(ExpandConstant('{tmp}\{#SpeechModelFile}'), SpeechFolder + '\models\{#SpeechModelFile}', False);
    end;
  except
    Log(GetExceptionMessage);
    SpeechMissed := True;
  end;
end;

function Words(const Parent: TWinControl; const Text: String; const Top, Size: Integer; const Color: TColor; const Bold: Boolean): TNewStaticText;
begin
  Result := TNewStaticText.Create(WizardForm);
  Result.Parent := Parent;
  Result.AutoSize := False;
  Result.WordWrap := True;
  Result.Left := ScaleX(24);
  Result.Top := Top;
  Result.Width := Parent.ClientWidth - ScaleX(48);
  Result.Height := ScaleY(Size * 3);
  Result.Font.Name := 'Segoe UI';
  Result.Font.Size := Size;
  Result.Font.Color := Color;
  if Bold then
    Result.Font.Style := [fsBold];
  Result.Caption := Text;
end;

procedure Bar(const Parent: TWinControl; const Left, Top, Width: Integer);
begin
  Groove := TBitmapImage.Create(WizardForm);
  Groove.Parent := Parent;
  Groove.SetBounds(Left, Top, Width, ScaleY(6));
  Groove.BackColor := Track;
  Fill := TBitmapImage.Create(WizardForm);
  Fill.Parent := Parent;
  Fill.SetBounds(Left, Top, 0, ScaleY(6));
  Fill.BackColor := Accent;
end;

procedure Line(const Left, Top, Width, Height: Integer);
var
  Stroke: TBitmapImage;
begin
  Stroke := TBitmapImage.Create(WizardForm);
  Stroke.Parent := WizardForm;
  Stroke.SetBounds(Left, Top, Width, Height);
  Stroke.BackColor := Edge;
end;

procedure LookLikeTheUpdater;
var
  Index: Integer;
begin
  WizardForm.Caption := 'Updating Sequence';
  WizardForm.BorderStyle := bsNone;
  WizardForm.FormStyle := fsStayOnTop;
  WizardForm.Color := Panel;
  WizardForm.ClientWidth := ScaleX(420);
  WizardForm.ClientHeight := ScaleY(128);
  WizardForm.Position := poScreenCenter;
  for Index := 0 to WizardForm.ControlCount - 1 do
    WizardForm.Controls[Index].Visible := False;
  Heading := Words(WizardForm, 'Updating Sequence', ScaleY(22), 11, Bright, True);
  Detail := Words(WizardForm, 'Installing version {#AppVersion}. Sequence opens again when it''s done.', ScaleY(52), 9, Muted, False);
  Bar(WizardForm, ScaleX(24), ScaleY(96), WizardForm.ClientWidth - ScaleX(48));
  Line(0, 0, WizardForm.ClientWidth, 1);
  Line(0, WizardForm.ClientHeight - 1, WizardForm.ClientWidth, 1);
  Line(0, 0, 1, WizardForm.ClientHeight);
  Line(WizardForm.ClientWidth - 1, 0, 1, WizardForm.ClientHeight);
end;

procedure InitializeWizard;
begin
  Updating := WizardSilent or Asked('/UPDATE');
  if Updating then
    LookLikeTheUpdater
end;

procedure HideButtons;
begin
  WizardForm.CancelButton.Visible := False;
  WizardForm.NextButton.Visible := False;
  WizardForm.BackButton.Visible := False;
  WizardForm.OuterNotebook.Visible := False;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Closing: THandle;
  Tries: Integer;
begin
  Result := '';
  if not Updating then
    Exit;
  HideButtons;
  WizardForm.Show;
  WizardForm.Refresh;
  CreateMutex('SequenceUpdating');
  Closing := OpenProcess($00100000, False, StrToIntDef(ExpandConstant('{param:WAITPID|0}'), 0));
  if Closing = 0 then
    Exit;
  for Tries := 1 to 600 do
  begin
    if WaitForSingleObject(Closing, 50) = 0 then
      Break;
    WizardForm.Refresh;
  end;
  CloseHandle(Closing);
end;

procedure DeinitializeSetup;
var
  Code: Integer;
begin
  if Asked('/WAITPID=') then
    Exec(ExpandConstant('{param:DIR}\{#AppExeName}'), '--updated', '', SW_SHOWNORMAL, ewNoWait, Code);
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := Updating and (PageID <> wpInstalling);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpInstalling) and not Updating then
  begin
    WizardForm.FilenameLabel.Visible := False;
    WizardForm.ProgressGauge.Visible := False;
    Bar(WizardForm.ProgressGauge.Parent, WizardForm.ProgressGauge.Left, WizardForm.ProgressGauge.Top + ScaleY(4), WizardForm.ProgressGauge.Width);
  end;
  if CurPageID = wpSelectComponents then
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
  if Updating and (CurPageID = wpInstalling) then
    HideButtons;
end;

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
begin
  ShowProgress(CurProgress, MaxProgress);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsComponentSelected('speech') and (not Updating or Asked('/COMPONENTS=')) then
    FetchSpeech;
  if (CurStep = ssPostInstall) and not Updating and ForceDirectories(DataFolder) then
    SaveStringToFile(DataFolder + '\welcome', '', False);
  if (CurStep = ssPostInstall) and SpeechMissed and not Updating then
    WizardForm.FinishedLabel.Caption := 'Sequence is installed. Speech to text couldn''t download, so it will download the first time you use it.';
end;
