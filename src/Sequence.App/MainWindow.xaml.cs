using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;
using Sequence.PluginSdk;

namespace Sequence.App;

public partial class MainWindow : Window
{
    private enum ViewerDrag
    {
        None,
        Frame,
        Text
    }

    private readonly MainViewModel ViewModel = new();
    private readonly MediaImportService MediaImportService = new();
    private readonly ProjectService ProjectService = new();
    private readonly RenderQueue Queue = new();
    private readonly PluginService PluginService = new();
    private readonly UpdateService UpdateService = new();
    private readonly PlaybackEngine Engine;
    private readonly DispatcherTimer AutosaveTimer;
    private CancellationTokenSource? ExportCancellation;
    private ViewerDrag Drag;
    private Point DragOrigin;
    private double DragX;
    private double DragY;
    private Rect DragRect;
    private TimelineClip? DragClip;
    private bool CloseConfirmed;
    private bool CheckingForUpdates;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = ViewModel;
        Engine = new PlaybackEngine(ViewModel, Screen);
        AutosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Config.AutosaveSeconds) };
        AutosaveTimer.Tick += AutosaveTick;
        Loaded += WindowLoaded;
        Closing += WindowClosing;
        Library.OpenRequested += Entry => _ = OpenProjectAsync(Entry.FilePath);
        Library.NewRequested += () => _ = NewProjectAsync();
        Library.BrowseRequested += () => _ = BrowseProjectAsync();
        Closed += (_, _) =>
        {
            AutosaveTimer.Stop();
            Engine.Dispose();
        };
        SourceInitialized += (_, _) => MaximizedBounds.Attach(this);
        StateChanged += (_, _) => MaximizeButton.Content = WindowState == WindowState.Maximized ? "" : "";
        PreviewMouseLeftButtonDown += (_, _) => ViewModel.BeginGesture();
        AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => ViewModel.EndGesture()), true);
        AddHandler(Keyboard.PreviewLostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, Event) =>
        {
            if (Event.OldFocus is TextBox)
            {
                ViewModel.EndGesture();
                if (Mouse.LeftButton == MouseButtonState.Pressed)
                {
                    ViewModel.BeginGesture();
                }
            }
        }), true);
    }

    public MainViewModel Editor => ViewModel;

    public bool IsEditing => Library.Visibility != Visibility.Visible;

    public async Task OpenProjectAsync(string FilePath)
    {
        if (!await ConfirmLeaveAsync())
        {
            return;
        }

        bool FromAutosave = false;
        if (ProjectService.AutosaveTime(FilePath) is { } When)
        {
            PromptChoice Choice = PromptWindow.Ask(this, "Restore unsaved changes?",
                $"Sequence autosaved {Path.GetFileNameWithoutExtension(FilePath)} on {When:MMM d} at {When:t}, after the last time it was saved. You can pick up from the autosave or go back to the last save.",
                "Restore autosave", "Open last save");
            if (Choice == PromptChoice.Cancel)
            {
                return;
            }

            if (Choice == PromptChoice.Secondary)
            {
                ProjectService.DiscardRecovery(FilePath);
            }

            FromAutosave = Choice == PromptChoice.Primary;
        }

        try
        {
            ProjectState Project = await ProjectService.OpenPathAsync(FilePath, FromAutosave);
            Engine.Pause();
            ViewModel.LoadProject(Project);
            ProjectLibrary.Add(FilePath);
            ShowEditor();
            if (FromAutosave)
            {
                ViewModel.Status = "Restored the autosave. Save to keep it.";
            }
        }
        catch (Exception Exception)
        {
            ShowError("Couldn't open that project", Exception);
        }
    }

    internal void ShowEditor()
    {
        Library.Visibility = Visibility.Collapsed;
        EditorArea.Visibility = StatusBar.Visibility = EditorMenu.Visibility = ProjectTitle.Visibility = ExportButton.Visibility = HomeButton.Visibility = Visibility.Visible;
    }

    private void ShowLibrary()
    {
        Engine.Pause();
        ProjectService.Close();
        ViewModel.LoadProject(new ProjectState());
        EditorArea.Visibility = StatusBar.Visibility = EditorMenu.Visibility = ProjectTitle.Visibility = ExportButton.Visibility = HomeButton.Visibility = Visibility.Collapsed;
        Library.Visibility = Visibility.Visible;
        Library.Refresh(ProjectService);
    }

    private async Task<bool> ConfirmLeaveAsync()
    {
        if (!IsEditing)
        {
            return true;
        }

        Engine.Pause();
        if (!ProjectService.IsDirty(ViewModel.Project))
        {
            ProjectService.DiscardRecovery();
            return true;
        }

        PromptChoice Choice = PromptWindow.Ask(this, $"Save changes to {ViewModel.Project.ProjectName}?",
            "Anything you changed since the last save will be lost if you don't save.", "Save", "Don't save");
        if (Choice == PromptChoice.Secondary)
        {
            ProjectService.DiscardRecovery();
        }

        return Choice == PromptChoice.Secondary || Choice == PromptChoice.Primary && await SaveProject(false);
    }

    private async Task NewProjectAsync()
    {
        if (!await ConfirmLeaveAsync())
        {
            return;
        }

        NewProjectWindow Dialog = new() { Owner = this };
        if (Dialog.ShowDialog() != true || Dialog.Project is not { } Project || Dialog.FilePath is not { } FilePath)
        {
            return;
        }

        try
        {
            await ProjectService.CreateAsync(Project, FilePath);
            ProjectLibrary.Add(FilePath);
            ViewModel.LoadProject(Project);
            ShowEditor();
            ViewModel.Status = "Import media with Ctrl+I or drag files onto the window";
        }
        catch (Exception Exception)
        {
            ShowError("Couldn't create the project", Exception);
        }
    }

    private async Task BrowseProjectAsync()
    {
        if (ProjectService.ChooseProject() is { } FilePath)
        {
            await OpenProjectAsync(FilePath);
        }
    }

    private async void WindowClosing(object? Sender, CancelEventArgs Event)
    {
        if (!CloseConfirmed && Queue.HasWork)
        {
            int Count = Queue.Jobs.Count(Job => Job.IsActive);
            PromptChoice Choice = PromptWindow.Ask(this, Count == 1 ? "An export is still rendering" : $"{Count} exports are still rendering",
                "If you quit now, Sequence picks them up again from the start the next time it opens.", "Keep Sequence open", "Quit anyway");
            if (Choice != PromptChoice.Secondary)
            {
                Event.Cancel = true;
                return;
            }
        }

        if (CloseConfirmed || !IsEditing)
        {
            return;
        }

        Event.Cancel = true;
        if (await ConfirmLeaveAsync())
        {
            CloseConfirmed = true;
            _ = Dispatcher.InvokeAsync(Close);
        }
    }

    public async void ImportFromDialog()
    {
        IReadOnlyList<string> FilePaths = MediaImportService.ChooseFilePaths(PluginService.Importers.SelectMany(Importer => Importer.Extensions));
        await ImportPathsAsync(FilePaths);
    }

    public async Task<IReadOnlyList<MediaAsset>> ImportPathsAsync(IEnumerable<string> FilePaths)
    {
        List<MediaAsset> Assets = [];
        foreach (string FilePath in FilePaths)
        {
            string Extension = Path.GetExtension(FilePath);
            IMediaImporter? Importer = PluginService.Importers
                .Where(Importer => Importer.Extensions.Any(Item => string.Equals(PluginExtension(Item), Extension, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(Importer => Importer.Priority)
                .FirstOrDefault();
            if (Importer is null)
            {
                Assets.AddRange(MediaImportService.CreateAssets([FilePath]));
                continue;
            }

            try
            {
                ImportedMedia Imported = await Importer.ImportAsync(FilePath, CancellationToken.None);
                Assets.Add(CreatePluginAsset(Imported));
            }
            catch (Exception Exception)
            {
                PluginService.WriteLog($"{Importer.DisplayName} could not import {Path.GetFileName(FilePath)}: {Exception.Message}");
                ViewModel.Status = $"Couldn't import {Path.GetFileName(FilePath)} with {Importer.DisplayName}";
            }
        }

        await ViewModel.ImportAsync(Assets);
        return Assets;
    }

    public void ShowFormatDialog()
    {
        Engine.Pause();
        new FormatWindow(ViewModel) { Owner = this }.ShowDialog();
    }

    public async void RelinkSelectedMedia()
    {
        if (ViewModel.SelectedAsset is not { } Asset)
        {
            ViewModel.Status = "Select a media item to relink";
            return;
        }

        OpenFileDialog Dialog = new()
        {
            Title = $"Relink {Asset.Name}",
            FileName = Asset.Name,
            Filter = "Media files|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.png;*.jpg;*.jpeg;*.webp;*.bmp|All files|*.*"
        };
        if (Dialog.ShowDialog(this) == true)
        {
            await ViewModel.RelinkSelectedAssetAsync(Dialog.FileName);
        }
    }

    public bool ShowProjectSettings(bool ForExport)
    {
        Engine.Pause();
        bool Confirmed = new ProjectSettingsWindow(ViewModel, ForExport) { Owner = this }.ShowDialog() == true;
        Engine.ApplySettings();
        return Confirmed;
    }

    private async void WindowLoaded(object Sender, RoutedEventArgs Event)
    {
        Queue.Changed += QueueChanged;
        if (Queue.Jobs.Any(Job => Job.State == RenderState.Queued))
        {
            Queue.Start();
        }

        PluginService.Project = new PluginProjectAccess(ViewModel);
        PluginService.LoadFrom(Path.Combine(AppContext.BaseDirectory, Config.PluginFolderName));
        ViewModel.SetPluginCommands(PluginService.Commands);
        ViewModel.SetPluginExporters(PluginService.Exporters);
        int Count = PluginService.LoadedPlugins.Count;
        int Components = PluginService.Commands.Count + PluginService.Effects.Count + PluginService.Exporters.Count + PluginService.Importers.Count + PluginService.Workspaces.Count;
        PluginStatus.Text = Count == 0 ? "No plugins loaded" : $"{Count} plugin{(Count == 1 ? "" : "s")} · {Components} component{(Components == 1 ? "" : "s")}";

        string? ProjectPath = Environment.GetCommandLineArgs()
            .Skip(1)
            .FirstOrDefault(Argument => Path.GetExtension(Argument).Equals(Config.ProjectExtension, StringComparison.OrdinalIgnoreCase));
        AutosaveTimer.Start();
        UpdateService.DeleteDownloads();
        ShowLibrary();
        if (ProjectPath is not null && File.Exists(ProjectPath))
        {
            await OpenProjectAsync(ProjectPath);
        }

        if (ShowInTaskbar && UpdateService.CheckAutomatically)
        {
            await CheckForUpdatesAsync(false);
        }
    }

    private void NewClick(object Sender, RoutedEventArgs Event) => _ = NewProjectAsync();

    private void OpenClick(object Sender, RoutedEventArgs Event) => _ = BrowseProjectAsync();

    private async void HomeClick(object Sender, RoutedEventArgs Event)
    {
        if (await ConfirmLeaveAsync())
        {
            ShowLibrary();
        }
    }

    private async void SaveClick(object Sender, RoutedEventArgs Event) => await SaveProject(false);

    private async void SaveAsClick(object Sender, RoutedEventArgs Event) => await SaveProject(true);

    private async Task<bool> SaveProject(bool SaveAs)
    {
        try
        {
            if (await ProjectService.SaveAsync(ViewModel.Project, SaveAs) is { } FilePath)
            {
                ProjectLibrary.Add(FilePath);
                ViewModel.Status = $"Saved {Path.GetFileName(FilePath)}";
                return true;
            }
        }
        catch (Exception Exception)
        {
            ShowError("Couldn't save the project", Exception);
        }

        return false;
    }

    private void ImportClick(object Sender, RoutedEventArgs Event) => ImportFromDialog();

    private void RelinkMediaClick(object Sender, RoutedEventArgs Event) => RelinkSelectedMedia();

    private void RemoveUnusedMediaClick(object Sender, RoutedEventArgs Event) => ViewModel.RemoveUnusedMedia();

    private enum ExportScope
    {
        Timeline,
        Range,
        Clip
    }

    private void ExportClick(object Sender, RoutedEventArgs Event) => Export(ExportScope.Timeline);

    private void ExportRangeClick(object Sender, RoutedEventArgs Event) => Export(ExportScope.Range);

    private void ExportClipClick(object Sender, RoutedEventArgs Event) => Export(ExportScope.Clip);

    private void Export(ExportScope Scope)
    {
        if (ViewModel.IsTimelineEmpty)
        {
            ViewModel.Status = "Put something on the timeline before exporting";
            return;
        }

        if (!ShowProjectSettings(true))
        {
            return;
        }

        const string VideoFormats = "MP4 video|*.mp4|MOV video|*.mov|WebM video|*.webm";
        const string AudioFormats = "MP3 audio|*.mp3|WAV audio|*.wav|FLAC audio|*.flac|Ogg Vorbis audio|*.ogg";
        bool HasPicture = ViewModel.Project.AllClips.Any(Clip => Clip.Kind != MediaKind.Audio);
        SaveFileDialog Dialog = new()
        {
            Title = "Export",
            Filter = HasPicture ? $"{VideoFormats}|{AudioFormats}" : $"{AudioFormats}|{VideoFormats}",
            FileName = Scope switch
            {
                ExportScope.Range => $"{ViewModel.Project.ProjectName} range",
                ExportScope.Clip => ViewModel.SelectedClip?.Name ?? ViewModel.Project.ProjectName,
                _ => ViewModel.Project.ProjectName
            }
        };
        if (Dialog.ShowDialog(this) != true)
        {
            return;
        }

        ProjectState Project = Scope switch
        {
            ExportScope.Range when ViewModel.HasRange => ProjectService.CropToRange(ViewModel.Project, ViewModel.Project.RangeIn!.Value, ViewModel.Project.RangeOut!.Value),
            ExportScope.Clip when ViewModel.SelectedClip is { } Clip => ProjectService.IsolateClips(ViewModel.Project, [Clip, .. ViewModel.Partners(Clip)]),
            _ => ViewModel.Project
        };
        string? AudioCopy = ViewModel.ExportAudioCopy && !FfmpegExportService.AudioExtensions.Contains(Path.GetExtension(Dialog.FileName))
            ? Path.ChangeExtension(Dialog.FileName, ".wav")
            : null;
        Queue.Add(Project, Dialog.FileName, ViewModel.SelectedPreset, AudioCopy, ViewModel.Project.ProjectName);
        ViewModel.Status = Queue.Jobs.Count(Job => Job.IsActive) > 1
            ? $"Added {Path.GetFileName(Dialog.FileName)} to the render queue"
            : $"Rendering {Path.GetFileName(Dialog.FileName)}. Keep editing, it carries on in the background";
    }

    private void QueueChanged()
    {
        if (Queue.Active is { } Job)
        {
            ViewModel.ExportProgress = Job.Progress;
            ViewModel.Status = Job.State == RenderState.Paused
                ? $"Paused {Job.FileName} at {Job.Progress:P0}"
                : $"Rendering {Job.FileName} {Job.Progress:P0} · {Job.Message}";
            return;
        }

        if (ViewModel.ExportProgress >= 0 && ExportCancellation is null)
        {
            ViewModel.ExportProgress = -1;
            if (Queue.Jobs.LastOrDefault(Job => Job.IsFinished) is { } Finished)
            {
                ViewModel.Status = Finished.State switch
                {
                    RenderState.Done => Finished.AudioCopyPath is null ? $"Exported {Finished.FileName}" : $"Exported {Finished.FileName} and {Path.GetFileName(Finished.AudioCopyPath)}",
                    RenderState.Cancelled => "Export cancelled",
                    _ => $"{Finished.FileName} didn't finish: {Finished.Message}"
                };
            }
        }
    }

    private void RenderQueueClick(object Sender, RoutedEventArgs Event) => new RenderQueueWindow(Queue) { Owner = this }.Show();

    private void ProjectSettingsClick(object Sender, RoutedEventArgs Event) => ShowProjectSettings(false);

    private void FormatClick(object Sender, RoutedEventArgs Event) => ShowFormatDialog();

    private void UndoClick(object Sender, RoutedEventArgs Event) => ViewModel.Undo();

    private void RedoClick(object Sender, RoutedEventArgs Event) => ViewModel.Redo();

    private void SplitClick(object Sender, RoutedEventArgs Event) => ViewModel.Split();

    private void DuplicateClick(object Sender, RoutedEventArgs Event) => ViewModel.DuplicateSelected();

    private void ApplyTransitionClick(object Sender, RoutedEventArgs Event) => ViewModel.ApplyDefaultTransition();

    private void ApplyAudioCrossfadeClick(object Sender, RoutedEventArgs Event) => ViewModel.ApplyDefaultAudioCrossfade();

    private void DeleteClick(object Sender, RoutedEventArgs Event) => ViewModel.DeleteSelected(false);

    private void RippleDeleteClick(object Sender, RoutedEventArgs Event) => ViewModel.DeleteSelected(true);

    private void UnlinkClick(object Sender, RoutedEventArgs Event) => ViewModel.Unlink();

    private void AddTextClick(object Sender, RoutedEventArgs Event) => ViewModel.AddText();

    private void AddVideoTrackClick(object Sender, RoutedEventArgs Event) => ViewModel.Checkpoint(() => ViewModel.AddTrack(TrackKind.Video));

    private void AddAudioTrackClick(object Sender, RoutedEventArgs Event) => ViewModel.Checkpoint(() => ViewModel.AddTrack(TrackKind.Audio));

    private void ZoomFitClick(object Sender, RoutedEventArgs Event) => Timeline.ZoomToFit();

    private void AddMarkerClick(object Sender, RoutedEventArgs Event) => ViewModel.AddMarker();

    private void DeleteMarkerClick(object Sender, RoutedEventArgs Event) => ViewModel.DeleteMarker();

    private void PreviousMarkerClick(object Sender, RoutedEventArgs Event) => ViewModel.JumpToMarker(-1);

    private void NextMarkerClick(object Sender, RoutedEventArgs Event) => ViewModel.JumpToMarker(1);

    private void SetRangeInClick(object Sender, RoutedEventArgs Event) => ViewModel.SetRangeIn();

    private void SetRangeOutClick(object Sender, RoutedEventArgs Event) => ViewModel.SetRangeOut();

    private void ClearRangeClick(object Sender, RoutedEventArgs Event) => ViewModel.ClearRange();

    private void ThemeClick(object Sender, RoutedEventArgs Event) => ThemeService.Apply((string)((FrameworkElement)Sender).Tag);

    private async void CheckUpdatesClick(object Sender, RoutedEventArgs Event) => await CheckForUpdatesAsync(true);

    private void AutomaticUpdatesClick(object Sender, RoutedEventArgs Event)
    {
        UpdateService.SetCheckAutomatically(AutomaticUpdatesMenu.IsChecked);
    }

    private void HelpMenuOpened(object Sender, RoutedEventArgs Event)
    {
        AutomaticUpdatesMenu.IsChecked = UpdateService.CheckAutomatically;
        VersionMenu.Header = $"Sequence {UpdateService.CurrentVersionText}";
    }

    private void ViewReleasesClick(object Sender, RoutedEventArgs Event) => OpenUrl(Config.ReleasesUrl);

    private async Task CheckForUpdatesAsync(bool Manual)
    {
        if (CheckingForUpdates)
        {
            return;
        }

        CheckingForUpdates = true;
        bool ShowErrors = Manual;
        try
        {
            if (Manual)
            {
                ViewModel.Status = "Checking for updates…";
            }

            UpdateRelease Release = await UpdateService.GetLatestAsync();
            if (!UpdateService.IsNewer(Release.Tag, UpdateService.CurrentVersion))
            {
                if (Manual)
                {
                    ViewModel.Status = $"Sequence {UpdateService.CurrentVersionText} is up to date";
                    PromptWindow.Ask(this, "Sequence is up to date", $"You're running the latest version, {UpdateService.CurrentVersionText}.", "Done", null, null);
                }

                return;
            }

            if (!Manual && UpdateService.IsSkipped(Release))
            {
                return;
            }

            bool CanInstall = Release.Installer?.Digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true;
            string Notes = string.Join("\n", Release.Notes.ReplaceLineEndings("\n").Split('\n')
                .Select(Line => Line.Trim().TrimStart('#').Trim())
                .Where(Line => Line.Length > 0)
                .Select(Line => Line.StartsWith("* ") || Line.StartsWith("- ") ? $"• {Line[2..]}" : Line)
                .Take(Config.UpdateNoteLines));
            string Message = $"Sequence {Release.Version} is ready."
                + (Notes.Length > 0 ? $"\n\n{Notes}" : "")
                + (CanInstall ? "\n\nSequence will close, install it and open again." : "\n\nThis release can be downloaded from GitHub.");
            PromptChoice Choice = PromptWindow.Ask(this, "Update available", Message, CanInstall ? "Update now" : "Open release", "Skip this version", "Later");
            if (Choice == PromptChoice.Secondary)
            {
                UpdateService.Skip(Release.Tag);
                ViewModel.Status = $"Skipped Sequence {Release.Version}";
                return;
            }

            if (Choice != PromptChoice.Primary)
            {
                ViewModel.Status = $"Sequence {Release.Version} is available";
                return;
            }

            ShowErrors = true;
            if (!CanInstall)
            {
                OpenUrl(Release.PageUrl.ToString());
                return;
            }

            ViewModel.Status = $"Downloading Sequence {Release.Version}…";
            Progress<double> Progress = new(Value => ViewModel.Status = $"Downloading Sequence {Release.Version} · {Value:P0}");
            string InstallerPath = await UpdateService.DownloadInstallerAsync(Release, Progress);
            if (!await ConfirmLeaveAsync())
            {
                ViewModel.Status = "Update ready when you are";
                return;
            }

            UpdateService.InstallAndRestart(InstallerPath);
            CloseConfirmed = true;
            Close();
        }
        catch (Exception Exception) when (Exception is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
        {
            ViewModel.Status = "Couldn't finish the update";
            if (ShowErrors)
            {
                PromptChoice Choice = PromptWindow.Ask(this, "Couldn't finish the update", "Sequence couldn't reach GitHub, verify the installer, or open it. You can download the release from GitHub instead.", "Open releases", null, "Close");
                if (Choice == PromptChoice.Primary)
                {
                    OpenUrl(Config.ReleasesUrl);
                }
            }
        }
        finally
        {
            CheckingForUpdates = false;
        }
    }

    internal static void OpenUrl(string Url)
    {
        Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true });
    }

    private void ViewMenuOpened(object Sender, RoutedEventArgs Event)
    {
        foreach (MenuItem Item in ThemeMenu.Items.OfType<MenuItem>())
        {
            Item.IsChecked = (string)Item.Tag == ThemeService.Current;
        }
    }

    private async void PluginCommandClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is not IEditorCommand Command)
        {
            return;
        }

        IReadOnlyDictionary<string, string> Context = new Dictionary<string, string>
        {
            ["ProjectJson"] = ProjectService.Serialize(ViewModel.Project),
            ["ProjectPath"] = ProjectService.CurrentPath ?? "",
            ["PlayheadSeconds"] = ViewModel.PlayheadSeconds.ToString(CultureInfo.InvariantCulture),
            ["SelectedClipId"] = ViewModel.SelectedClip?.Id.ToString() ?? "",
            ["SelectedAssetPath"] = ViewModel.SelectedAsset?.FilePath ?? ""
        };
        try
        {
            if (!Command.CanExecute(Context))
            {
                ViewModel.Status = $"{Command.DisplayName} isn't available here";
                return;
            }

            ViewModel.Status = $"Running {Command.DisplayName}…";
            await Command.ExecuteAsync(Context, CancellationToken.None);
            ViewModel.Status = $"Finished {Command.DisplayName}";
        }
        catch (Exception Exception)
        {
            HandlePluginFailure(Command, Command.DisplayName, Exception);
        }
    }

    private void HandlePluginFailure(object Component, string Name, Exception Exception)
    {
        if (Exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException || PluginService.Owner(Component) is not { } Record)
        {
            ShowError($"{Name} didn't finish", Exception);
            return;
        }

        PluginService.TurnOff(Record, $"Stopped after an error in {Name}: {Exception.Message}");
        ViewModel.SetPluginCommands(PluginService.Commands);
        ViewModel.SetPluginExporters(PluginService.Exporters);
        ViewModel.Status = $"Turned off {Record.Name}";
        PromptWindow.Ask(this, $"{Record.Name} stopped working",
            $"{Name} failed with \"{Exception.Message}\", so Sequence turned the plugin off to keep editing safe. You can turn it back on in Plugins > Manage plugins.", "OK", Cancel: null);
    }

    private void ManagePluginsClick(object Sender, RoutedEventArgs Event)
    {
        new PluginsWindow(PluginService, Path.Combine(AppContext.BaseDirectory, Config.PluginFolderName)) { Owner = this }.ShowDialog();
    }

    private async void PluginExporterClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is not IProjectExporter Exporter || ViewModel.IsExporting)
        {
            return;
        }

        string Patterns = string.Join(";", Exporter.Extensions.Select(Extension => $"*{PluginExtension(Extension)}"));
        SaveFileDialog Dialog = new()
        {
            Title = Exporter.DisplayName,
            Filter = $"{Exporter.DisplayName}|{Patterns}|All files|*.*",
            FileName = ViewModel.Project.ProjectName,
            DefaultExt = PluginExtension(Exporter.Extensions.FirstOrDefault() ?? "")
        };
        if (Dialog.ShowDialog(this) != true)
        {
            return;
        }

        ExportCancellation = new CancellationTokenSource();
        try
        {
            ViewModel.ExportProgress = 0;
            Progress<double> Progress = new(Value =>
            {
                ViewModel.ExportProgress = Value;
                ViewModel.Status = $"{Exporter.DisplayName} {Value:P0} · Esc cancels";
            });
            ExportRequest Request = new(ProjectService.Serialize(ViewModel.Project), Dialog.FileName, ViewModel.SelectedPreset.Name);
            await Exporter.ExportAsync(Request, Progress, ExportCancellation.Token);
            ViewModel.Status = $"Exported {Path.GetFileName(Dialog.FileName)} with {Exporter.DisplayName}";
        }
        catch (OperationCanceledException)
        {
            ViewModel.Status = "Export cancelled";
        }
        catch (Exception Exception)
        {
            HandlePluginFailure(Exporter, Exporter.DisplayName, Exception);
        }
        finally
        {
            ViewModel.ExportProgress = -1;
            ExportCancellation.Dispose();
            ExportCancellation = null;
        }
    }

    private void PlayClick(object Sender, RoutedEventArgs Event) => Engine.Toggle();

    private void GoToStartClick(object Sender, RoutedEventArgs Event) => SeekTo(0);

    private void GoToEndClick(object Sender, RoutedEventArgs Event) => SeekTo(ViewModel.DurationSeconds);

    private void PreviousFrameClick(object Sender, RoutedEventArgs Event) => SeekTo(ViewModel.PlayheadSeconds - ViewModel.FrameSeconds);

    private void NextFrameClick(object Sender, RoutedEventArgs Event) => SeekTo(ViewModel.PlayheadSeconds + ViewModel.FrameSeconds);

    private void SeekTo(double Seconds)
    {
        Engine.Pause();
        ViewModel.PlayheadSeconds = Math.Clamp(Seconds, 0, Math.Max(ViewModel.DurationSeconds, 0));
    }

    private void JumpToEdit(int Direction)
    {
        double Now = ViewModel.PlayheadSeconds;
        IEnumerable<double> Edits = ViewModel.Project.AllClips.SelectMany(Clip => new[] { Clip.Start, Clip.End }).Append(0).Distinct().Order();
        double? Target = Direction > 0
            ? Edits.Where(Time => Time > Now + 0.001).Cast<double?>().FirstOrDefault()
            : Edits.Where(Time => Time < Now - 0.001).Cast<double?>().LastOrDefault();
        if (Target is not null)
        {
            SeekTo(Target.Value);
        }
    }

    private void WindowPreviewKeyDown(object Sender, KeyEventArgs Event)
    {
        if (Keyboard.FocusedElement is TextBox)
        {
            if (Event.Key == Key.Escape || (Event.Key == Key.Enter && Keyboard.FocusedElement is TextBox { AcceptsReturn: false }))
            {
                Keyboard.ClearFocus();
                FocusManager.SetFocusedElement(this, this);
                Event.Handled = true;
            }
            else
            {
                ViewModel.BeginGesture();
            }

            return;
        }

        bool Control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool Shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool Alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        if (!IsEditing)
        {
            Event.Handled = Control && Event.Key is Key.N or Key.O or Key.U;
            if (Event.Handled)
            {
                if (Event.Key == Key.U)
                {
                    _ = CheckForUpdatesAsync(true);
                }
                else
                {
                    _ = Event.Key == Key.N ? NewProjectAsync() : BrowseProjectAsync();
                }
            }

            return;
        }

        Event.Handled = true;
        switch (Event.Key == Key.System ? Event.SystemKey : Event.Key)
        {
            case Key.Space:
                Engine.Toggle();
                break;
            case Key.K when !Control:
                Engine.Pause();
                break;
            case Key.L when !Control:
                Engine.Play();
                break;
            case Key.Left:
                SeekTo(ViewModel.PlayheadSeconds - (Shift ? 1 : ViewModel.FrameSeconds));
                break;
            case Key.Right:
                SeekTo(ViewModel.PlayheadSeconds + (Shift ? 1 : ViewModel.FrameSeconds));
                break;
            case Key.Up:
                JumpToEdit(-1);
                break;
            case Key.Down:
                JumpToEdit(1);
                break;
            case Key.Home:
                SeekTo(0);
                break;
            case Key.End:
                SeekTo(ViewModel.DurationSeconds);
                break;
            case Key.Z when Control && Shift:
            case Key.Y when Control:
                ViewModel.Redo();
                break;
            case Key.Z when Control:
                ViewModel.Undo();
                break;
            case Key.Z when Shift:
                Timeline.ZoomToFit();
                break;
            case Key.B when Control:
            case Key.K when Control:
                ViewModel.Split();
                break;
            case Key.Delete:
            case Key.Back:
                ViewModel.DeleteSelected(Shift);
                break;
            case Key.D when Control && Shift:
                ViewModel.ApplyDefaultAudioCrossfade();
                break;
            case Key.D when Control:
                ViewModel.DuplicateSelected();
                break;
            case Key.D when Shift:
                ViewModel.ApplyDefaultTransition();
                break;
            case Key.S when Control:
                _ = SaveProject(Shift);
                break;
            case Key.O when Control:
                OpenClick(Sender, Event);
                break;
            case Key.N when Control:
                NewClick(Sender, Event);
                break;
            case Key.N:
                ViewModel.SnapEnabled = !ViewModel.SnapEnabled;
                ViewModel.Status = ViewModel.SnapEnabled ? "Snapping on" : "Snapping off";
                break;
            case Key.M when Shift && !Control:
                ViewModel.JumpToMarker(1);
                break;
            case Key.M when !Control:
                ViewModel.AddMarker();
                break;
            case Key.I when Control:
                ImportFromDialog();
                break;
            case Key.I:
                ViewModel.SetRangeIn();
                break;
            case Key.O:
                ViewModel.SetRangeOut();
                break;
            case Key.X when Alt:
                ViewModel.ClearRange();
                break;
            case Key.F when Control:
                Timeline.FocusSearch();
                break;
            case Key.M when Control:
                ExportClick(Sender, Event);
                break;
            case Key.T when Control:
                ViewModel.AddText();
                break;
            case Key.U when Control:
                _ = CheckForUpdatesAsync(true);
                break;
            case Key.OemPlus:
            case Key.Add:
                Timeline.ZoomBy(1.5);
                break;
            case Key.OemMinus:
            case Key.Subtract:
                Timeline.ZoomBy(1 / 1.5);
                break;
            case Key.Escape:
                if (ExportCancellation is not null)
                {
                    ExportCancellation.Cancel();
                }
                else
                {
                    ViewModel.SelectedClip = null;
                }

                break;
            default:
                Event.Handled = false;
                break;
        }
    }

    private void ViewerMouseDown(object Sender, MouseButtonEventArgs Event)
    {
        DragOrigin = Event.GetPosition(ViewerCanvas);
        if ((Event.OriginalSource as FrameworkElement)?.DataContext is TimelineClip { Kind: MediaKind.Text } Text)
        {
            if (!ViewModel.CanEdit(Text))
            {
                ViewModel.Status = "Unlock the track before moving this text";
                return;
            }

            Drag = ViewerDrag.Text;
            DragClip = Text;
            (DragX, DragY) = (Text.PositionX, Text.PositionY);
        }
        else if (ViewModel.ViewerClip is { } Clip)
        {
            if (!ViewModel.CanEdit(Clip))
            {
                ViewModel.Status = "Unlock the track before reframing this clip";
                return;
            }

            Drag = ViewerDrag.Frame;
            DragClip = Clip;
            DragRect = ViewModel.ViewerRect;
            (DragX, DragY) = Reframe.FocalAt(Clip, ViewModel.SourceTimeAtPlayhead(Clip));
            ViewModel.IsReframing = true;
            if (Clip.Fit == FitMode.Fit && Clip.Zoom <= 1)
            {
                ViewModel.Status = "The whole picture already fits. Switch the clip to Fill or zoom in to reframe it.";
            }
        }
        else
        {
            return;
        }

        Engine.Pause();
        ViewModel.SelectedClip = DragClip;
        ViewerHost.CaptureMouse();
        Event.Handled = true;
    }

    private void ViewerMouseMove(object Sender, MouseEventArgs Event)
    {
        if (Drag == ViewerDrag.None || DragClip is null)
        {
            ViewerHost.Cursor = ViewModel.ViewerClip is null ? null : Cursors.SizeAll;
            return;
        }

        Vector Moved = Event.GetPosition(ViewerCanvas) - DragOrigin;
        if (Drag == ViewerDrag.Text)
        {
            DragClip.PositionX = DragX + Moved.X / ViewModel.Project.CanvasWidth;
            DragClip.PositionY = DragY + Moved.Y / ViewModel.Project.CanvasHeight;
            return;
        }

        ViewModel.MoveFocal(DragClip, DragX - Moved.X / DragRect.Width, DragY - Moved.Y / DragRect.Height);
        ViewModel.UpdateViewer();
    }

    private void ViewerMouseUp(object Sender, MouseButtonEventArgs Event)
    {
        Drag = ViewerDrag.None;
        DragClip = null;
        ViewModel.IsReframing = false;
        ViewerHost.ReleaseMouseCapture();
    }

    private void ViewerMouseWheel(object Sender, MouseWheelEventArgs Event)
    {
        if (ViewModel.ViewerClip is not { } Clip)
        {
            return;
        }

        ViewModel.BeginGesture();
        ViewModel.SelectedClip = Clip;
        Clip.Zoom *= Math.Pow(1.08, Event.Delta / 120.0);
        ViewModel.UpdateViewer();
    }

    private void MinimizeClick(object Sender, RoutedEventArgs Event) => WindowState = WindowState.Minimized;

    private void MaximizeClick(object Sender, RoutedEventArgs Event) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindowClick(object Sender, RoutedEventArgs Event) => Close();

    private void TitleBarMouseDown(object Sender, MouseButtonEventArgs Event)
    {
        if (Event.ClickCount == 2)
        {
            MaximizeClick(Sender, Event);
        }
        else if (Event.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void WindowDragOver(object Sender, DragEventArgs Event)
    {
        Event.Effects = Event.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        Event.Handled = true;
    }

    private async void WindowDrop(object Sender, DragEventArgs Event)
    {
        if (Event.Data.GetData(DataFormats.FileDrop) is not string[] FilePaths)
        {
            return;
        }

        string? Project = FilePaths.FirstOrDefault(FilePath => Path.GetExtension(FilePath).Equals(Config.ProjectExtension, StringComparison.OrdinalIgnoreCase));
        if (Project is not null)
        {
            await OpenProjectAsync(Project);
            return;
        }

        if (IsEditing)
        {
            await ImportPathsAsync(FilePaths);
        }
    }

    private void ShowError(string Heading, Exception Exception)
    {
        ViewModel.Status = Heading;
        PromptWindow.Ask(this, Heading, Exception.Message, "OK", Cancel: null);
    }

    private async void AutosaveTick(object? Sender, EventArgs Event)
    {
        if (!IsEditing)
        {
            return;
        }

        try
        {
            if (await ProjectService.SaveRecoveryAsync(ViewModel.Project))
            {
                ViewModel.Status = $"Autosaved at {DateTime.Now:t}";
            }
        }
        catch (Exception Exception)
        {
            ViewModel.Status = $"Autosave couldn't finish: {Exception.Message}";
        }
    }

    private static MediaAsset CreatePluginAsset(ImportedMedia Imported)
    {
        MediaKind Kind = Imported.MediaType.Equals("Still", StringComparison.OrdinalIgnoreCase)
            ? MediaKind.Image
            : Enum.TryParse(Imported.MediaType, true, out MediaKind Parsed) ? Parsed : MediaKind.Video;
        MediaAsset Asset = new()
        {
            FilePath = Imported.FilePath,
            Name = Path.GetFileNameWithoutExtension(Imported.FilePath),
            Kind = Kind,
            Duration = Imported.Duration.TotalSeconds > 0 ? Imported.Duration.TotalSeconds : Kind == MediaKind.Image ? Config.DefaultImageSeconds : Config.DefaultClipSeconds,
            HasAudio = Kind == MediaKind.Audio
        };
        if (Metadata(Imported, "Width") is { } Width && int.TryParse(Width, out int ParsedWidth))
        {
            Asset.Width = ParsedWidth;
        }

        if (Metadata(Imported, "Height") is { } Height && int.TryParse(Height, out int ParsedHeight))
        {
            Asset.Height = ParsedHeight;
        }

        if (Metadata(Imported, "HasAudio") is { } HasAudio && bool.TryParse(HasAudio, out bool ParsedHasAudio))
        {
            Asset.HasAudio = ParsedHasAudio;
        }

        return Asset;
    }

    private static string? Metadata(ImportedMedia Imported, string Key)
    {
        return Imported.Metadata.FirstOrDefault(Item => string.Equals(Item.Key, Key, StringComparison.OrdinalIgnoreCase)).Value;
    }

    private static string PluginExtension(string Extension)
    {
        string Value = Extension.TrimStart('*');
        if (string.IsNullOrWhiteSpace(Value))
        {
            return "";
        }

        return Value.StartsWith('.') ? Value : $".{Value}";
    }
}
