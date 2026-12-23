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
    private readonly List<Task> Working = [];
    private readonly PluginService PluginService = new();
    private readonly UpdateService UpdateService = new();
    internal readonly PlaybackEngine Engine;
    private readonly DispatcherTimer AutosaveTimer;
    private readonly DispatcherTimer PresenceTimer;
    private readonly DispatcherTimer UpdateTimer = new() { Interval = TimeSpan.FromMinutes(Config.UpdateCheckMinutes) };
    private readonly DiscordPresence Presence = new(Config.DiscordApplicationId);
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
        Engine.FramePresented += Overlay.InvalidateVisual;
        Overlay.TextSize = Clip => ViewerTexts.ItemContainerGenerator.ContainerFromItem(Clip) is FrameworkElement Shown ? Shown.RenderSize : null;
        ViewModel.PropertyChanged += (_, Event) =>
        {
            if (Event.PropertyName is nameof(MainViewModel.SelectedClip) or nameof(MainViewModel.IsPlaying) or nameof(MainViewModel.SourceMode) or nameof(MainViewModel.PlayheadSeconds))
            {
                Overlay.InvalidateVisual();
            }
        };
        Commands = new CommandTable(CreateCommands());
        Commands.Changed += UpdateMenuShortcuts;
        UpdateMenuShortcuts();
        AutosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Config.AutosaveSeconds) };
        PresenceTimer = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Background, (_, _) => UpdatePresence(), Dispatcher);
        AutosaveTimer.Tick += AutosaveTick;
        CrashReporter.Rescue = () =>
        {
            if (IsEditing)
            {
                ProjectService.SaveRecoveryNow(ViewModel.Project);
            }
        };
        CrashReporter.Plugins = () => string.Join(", ", PluginService.Records.Where(Record => Record.Enabled).Select(Record => $"{Record.Name} {Record.Version}"));
        Loaded += WindowLoaded;
        Closing += WindowClosing;
        Library.OpenRequested += Entry => _ = OpenProjectAsync(Entry.FilePath);
        Library.NewRequested += () => _ = NewProjectAsync();
        Library.BrowseRequested += () => _ = BrowseProjectAsync();
        Closed += (_, _) =>
        {
            AutosaveTimer.Stop();
            PresenceTimer.Stop();
            UpdateTimer.Stop();
            Presence.Dispose();
            Voiceover?.Stop();
            Engine.Dispose();
            if (Sequence.App.Engine.Gpu.IsReady)
            {
                Sequence.App.Engine.Gpu.Confirm();
            }
        };
        SourceInitialized += (_, _) => MaximizedBounds.Attach(this);
        StateChanged += (_, _) => MaximizeButton.Content = WindowState == WindowState.Maximized ? "" : "";
        PreviewMouseLeftButtonDown += (_, _) =>
        {
            LeaveClickedOffBox();
            ViewModel.BeginGesture();
        };
        PreviewMouseRightButtonDown += (_, _) => LeaveClickedOffBox();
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
            Task<(List<string> Undo, List<string> Redo)?> History = ProjectService.LoadHistoryAsync(Project);
            ProjectLibrary.Add(FilePath);
            ShowEditor();
            if (FromAutosave)
            {
                ViewModel.Status = "Restored the autosave. Save to keep it.";
            }

            if (await History is { } Steps && ViewModel.Project == Project && !ViewModel.CanUndo && !ViewModel.CanRedo)
            {
                ViewModel.ResumeHistory(Steps.Undo, Steps.Redo);
                if (FromAutosave)
                {
                    ViewModel.Status = "Restored the autosave and its undo history. Save to keep it.";
                }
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
        SetBinding(TitleProperty, new System.Windows.Data.Binding("Project.ProjectName") { StringFormat = $"{{0}} - {Config.AppName}" });
    }

    private void ShowLibrary()
    {
        Engine.Pause();
        ProjectService.Close();
        ViewModel.LoadProject(new ProjectState());
        EditorArea.Visibility = StatusBar.Visibility = EditorMenu.Visibility = ProjectTitle.Visibility = ExportButton.Visibility = HomeButton.Visibility = Visibility.Collapsed;
        Library.Visibility = Visibility.Visible;
        Title = Config.AppName;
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
            await StartProjectAsync(Project, FilePath);
        }
        catch (Exception Exception)
        {
            ShowError("Couldn't create the project", Exception);
        }
    }

    internal async Task StartProjectAsync(ProjectState Project, string FilePath)
    {
        await ProjectService.CreateAsync(Project, FilePath);
        ProjectLibrary.Add(FilePath);
        ViewModel.LoadProject(Project);
        ShowEditor();
        ViewModel.Status = "Import media with Ctrl+I or drag files onto the window";
    }

    internal string? OpenProblem(string? FilePath) =>
        IsEditing && ProjectService.IsDirty(ViewModel.Project) ? "The open project has unsaved changes. Save it first."
        : FilePath is not null && ProjectService.AutosaveTime(FilePath) is not null ? "That project has autosaved changes from last time, and only the user can choose whether to restore them."
        : null;

    internal async Task<string> SaveWithoutAskingAsync()
    {
        if (ProjectService.CurrentPath is null)
        {
            string FilePath = ProjectLibrary.UniquePath(ProjectLibrary.DefaultFolder, ViewModel.Project.ProjectName);
            await ProjectService.CreateAsync(ViewModel.Project, FilePath);
            ProjectLibrary.Add(FilePath);
        }
        else if (!await SaveProject(false))
        {
            throw new IOException("Sequence couldn't save the project.");
        }

        return ProjectService.CurrentPath!;
    }

    private async Task Follow(Task Work)
    {
        Working.Add(Work);
        await Work;
        Working.Remove(Work);
    }

    internal async Task<WorkState> WaitAsync(double Seconds, CancellationToken Cancellation)
    {
        Stopwatch Waited = Stopwatch.StartNew();
        while ((Working.Any(Work => !Work.IsCompleted) || Queue.HasWork) && Waited.Elapsed.TotalSeconds < Seconds)
        {
            await Task.Delay(100, Cancellation);
        }

        if (Working.Find(Work => Work.IsFaulted) is { } Failed)
        {
            Working.Remove(Failed);
            await Failed;
        }

        return new WorkState(Working.All(Work => Work.IsCompleted), ViewModel.Status, [.. Queue.Jobs.TakeLast(Config.ExportsReported)
            .Select(Job => new ExportState(Job.OutputPath, Job.State.ToString(), Math.Round(Job.Progress, 3), Job.Message, Job.IsFinished))]);
    }

    internal void QueueExport(ProjectState Project, string FilePath, ExportPreset Preset) => Queue.Add(Project, FilePath, Preset, null, ViewModel.Project.ProjectName);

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
            if (Captions.Extensions.Contains(Extension))
            {
                ViewModel.ImportCaptions(FilePath);
                continue;
            }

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
        _ = Presence.SetEnabledAsync(Sequence.App.Engine.EngineSettings.Current.DiscordPresence);
        return Confirmed;
    }

    public void ShowSettings()
    {
        new SettingsWindow(UpdateService, Commands) { Owner = this }.ShowDialog();
        Engine.ApplySettings();
        _ = Presence.SetEnabledAsync(Sequence.App.Engine.EngineSettings.Current.DiscordPresence);
    }

    private void UpdatePresence()
    {
        if (!Sequence.App.Engine.EngineSettings.Current.DiscordPresence)
        {
            return;
        }

        string Details = !IsEditing ? "Looking through projects"
            : Sequence.App.Engine.EngineSettings.Current.DiscordProjectName ? $"Editing {ViewModel.Project.ProjectName}" : "Editing a project";
        (string State, string Image) = Queue.Active is { } Job ? ($"Exporting {Job.Progress:P0}", "exporting")
            : ViewModel.IsPlaying ? ("Watching it back", "watching")
            : IsEditing ? ("Cutting", "editing")
            : ("Idle", "projects");
        _ = Presence.ShowAsync(Details, State, Image);
    }

    private async void WindowLoaded(object Sender, RoutedEventArgs Event)
    {
        _ = Presence.SetEnabledAsync(Sequence.App.Engine.EngineSettings.Current.DiscordPresence);
        PresenceTimer.Start();
        Queue.Changed += QueueChanged;
        if (Queue.Jobs.Any(Job => Job.State == RenderState.Queued))
        {
            Queue.Start();
        }

        PluginService.Project = new PluginProjectAccess(ViewModel, this);
        PluginService.LoadFrom(Path.Combine(AppContext.BaseDirectory, Config.PluginFolderName));
        RefreshPlugins();

        AutosaveTimer.Start();
        UpdateService.DeleteDownloads();
        ShowLibrary();
        await OpenArgumentsAsync(Environment.GetCommandLineArgs().Skip(1));

        if (ShowInTaskbar)
        {
            UpdateTimer.Tick += async (_, _) => await LookForUpdateAsync();
            UpdateTimer.Start();
            await LookForUpdateAsync();
        }
    }

    private async Task LookForUpdateAsync()
    {
        if (!UpdateService.CheckAutomatically || CheckingForUpdates)
        {
            return;
        }

        try
        {
            ShowOutdated(await UpdateService.GetLatestAsync());
        }
        catch (Exception Error) when (Error is HttpRequestException or TaskCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {
        }
    }

    internal void ShowOutdated(UpdateRelease Release)
    {
        bool Outdated = UpdateService.IsNewer(Release.Tag, UpdateService.CurrentVersion) && !UpdateService.IsSkipped(Release);
        OutdatedButton.Content = $"Outdated · get v{Release.Version}";
        OutdatedButton.Visibility = Outdated ? Visibility.Visible : Visibility.Collapsed;
    }

    internal async void Bring(string[] Arguments)
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        if (!System.Windows.Interop.ComponentDispatcher.IsThreadModal)
        {
            await OpenArgumentsAsync(Arguments);
        }
    }

    private async Task OpenArgumentsAsync(IEnumerable<string> Arguments)
    {
        string[] Files = Arguments.Where(File.Exists).ToArray();
        if (Files.FirstOrDefault(Argument => Path.GetExtension(Argument).Equals(Config.ProjectExtension, StringComparison.OrdinalIgnoreCase)) is { } ProjectPath)
        {
            await OpenProjectAsync(ProjectPath);
        }
        else if (Files.FirstOrDefault(Argument => QuickTrim.Extensions.Contains(Path.GetExtension(Argument))) is { } VideoPath)
        {
            await QuickOpenAsync(VideoPath);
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
                try
                {
                    await ProjectService.SaveHistoryAsync(ViewModel.Project, ViewModel.UndoHistory, ViewModel.RedoHistory);
                }
                catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
                {
                    ViewModel.Status = $"Saved {Path.GetFileName(FilePath)}, but not its undo history: {Error.Message}";
                }

                return true;
            }
        }
        catch (Exception Exception)
        {
            ShowError("Couldn't save the project", Exception);
        }

        return false;
    }

    private async Task CollectAsync()
    {
        OpenFolderDialog Dialog = new() { Title = "Choose where to collect the project and its media" };
        if (Dialog.ShowDialog(this) != true)
        {
            return;
        }

        PromptChoice Choice = PromptWindow.Ask(this, "Collect project and media",
            "Sequence copies the project and every media file it uses into one folder, so it opens on another computer with nothing missing. A zip is easier to send.",
            "Make a zip", "Just a folder");
        if (Choice == PromptChoice.Cancel)
        {
            return;
        }

        try
        {
            ViewModel.ExportProgress = 0;
            Progress<double> Progress = new(Value =>
            {
                ViewModel.ExportProgress = Value;
                ViewModel.Status = $"Collecting media {Value:P0}";
            });
            string Result = await ArchiveService.CollectAsync(ViewModel.Project, Dialog.FolderName, Choice == PromptChoice.Primary, Progress);
            ViewModel.Status = $"Collected into {Result}";
        }
        catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException)
        {
            ShowError("Couldn't collect the project", Exception);
        }
        finally
        {
            ViewModel.ExportProgress = -1;
        }
    }

    private async Task RelinkFolderAsync()
    {
        if (ViewModel.MissingMediaCount == 0)
        {
            ViewModel.Status = "Nothing is missing";
            return;
        }

        OpenFolderDialog Dialog = new() { Title = "Choose a folder to look for the missing media in" };
        if (Dialog.ShowDialog(this) == true)
        {
            List<MediaAsset> Missing = ViewModel.MissingMedia;
            Dictionary<MediaAsset, string> Found = await Task.Run(() => ArchiveService.FindIn(Missing, Dialog.FolderName));
            ViewModel.ApplyRelinks(Found, Missing.Count);
        }
    }

    private async Task SaveVersionAsync()
    {
        if (ProjectService.CurrentPath is null && !await SaveProject(false))
        {
            return;
        }

        try
        {
            ProjectService.Backup Saved = await ProjectService.SaveVersionAsync(ViewModel.Project, "");
            ViewModel.Status = $"Saved {Saved.Title}. File > Versions and backups goes back to it";
        }
        catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowError("Couldn't save a version", Exception);
        }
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

        const string VideoFormats = "MP4 video|*.mp4|MOV video|*.mov|WebM video|*.webm|MKV video|*.mkv|PNG image sequence|*.png|TIFF image sequence|*.tif|JPEG image sequence|*.jpg";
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
            ViewModel.ExportPaused = Job.State == RenderState.Paused;
            ViewModel.Status = Job.State == RenderState.Paused
                ? $"Paused {Job.FileName} at {Job.Progress:P0}"
                : $"Rendering {Job.FileName} {Job.Progress:P0} · {Job.Message}";
            return;
        }

        if (ViewModel.ExportProgress >= 0 && ExportCancellation is null)
        {
            ViewModel.ExportPaused = false;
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

    private async void CheckUpdatesClick(object Sender, RoutedEventArgs Event) => await CheckForUpdatesAsync();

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

    private void SetupClick(object Sender, RoutedEventArgs Event) => new WelcomeWindow(Commands) { Owner = this }.ShowDialog();

    private void ReportClick(object Sender, RoutedEventArgs Event) =>
        CrashWindow.Open(this, CrashReporter.Latest(), "Report a crash or problem", "This sends the most recent error Sequence logged. Describe what went wrong below.");

    private async Task CheckForUpdatesAsync()
    {
        if (CheckingForUpdates)
        {
            return;
        }

        CheckingForUpdates = true;
        try
        {
            ViewModel.Status = "Checking for updates…";
            UpdateRelease Release = await UpdateService.GetLatestAsync();
            ShowOutdated(Release);
            if (!UpdateService.IsNewer(Release.Tag, UpdateService.CurrentVersion))
            {
                ViewModel.Status = $"Sequence {UpdateService.CurrentVersionText} is up to date";
                PromptWindow.Ask(this, "Sequence is up to date", $"You're running the latest version, {UpdateService.CurrentVersionText}.", "Done", null, null);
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
                ShowOutdated(Release);
                ViewModel.Status = $"Skipped Sequence {Release.Version}";
                return;
            }

            if (Choice != PromptChoice.Primary)
            {
                ViewModel.Status = $"Sequence {Release.Version} is available";
                return;
            }

            if (!CanInstall)
            {
                OpenUrl(Release.PageUrl.ToString());
                return;
            }

            ViewModel.Status = $"Downloading Sequence {Release.Version}…";
            UpdateWindow Updating = new(Release) { Owner = this };
            Updating.Show();
            string InstallerPath;
            try
            {
                InstallerPath = await UpdateService.DownloadInstallerAsync(Release, Updating.Progress, Updating.Token);
            }
            catch (OperationCanceledException) when (Updating.Token.IsCancellationRequested)
            {
                ViewModel.Status = "Update cancelled";
                return;
            }
            catch
            {
                Updating.Close();
                throw;
            }

            Updating.Finish();

            if (!await ConfirmLeaveAsync())
            {
                Updating.Close();
                ViewModel.Status = "Update ready when you are";
                return;
            }

            IsEnabled = false;
            try
            {
                await UpdateService.StartInstallerAsync(InstallerPath);
            }
            catch
            {
                IsEnabled = true;
                Updating.Close();
                throw;
            }

            CloseConfirmed = true;
            Close();
        }
        catch (Exception Exception) when (Exception is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or InvalidDataException or Win32Exception)
        {
            ViewModel.Status = "Couldn't finish the update";
            PromptChoice Choice = PromptWindow.Ask(this, "Couldn't finish the update", "Sequence couldn't reach GitHub, verify the installer, or open it. You can download the release from GitHub instead.", "Open releases", null, "Close");
            if (Choice == PromptChoice.Primary)
            {
                OpenUrl(Config.ReleasesUrl);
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

    private void FileMenuOpened(object Sender, RoutedEventArgs Event)
    {
        if (Event.OriginalSource == Sender)
        {
            RecentMenu.ItemsSource = ProjectLibrary.Recent().Where(FilePath => !string.Equals(FilePath, ProjectService.CurrentPath, StringComparison.OrdinalIgnoreCase)).Take(10).Select(FilePath => new RecentProject(FilePath)).ToList();
            RecentMenu.IsEnabled = RecentMenu.HasItems;
        }
    }

    private void RecentClick(object Sender, RoutedEventArgs Event) => _ = OpenProjectAsync(((RecentProject)((FrameworkElement)Sender).DataContext).FilePath);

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
        RefreshPlugins();
        ViewModel.Status = $"Turned off {Record.Name}";
        PromptWindow.Ask(this, $"{Record.Name} stopped working",
            $"{Name} failed with \"{Exception.Message}\", so Sequence turned the plugin off to keep editing safe. You can turn it back on in Plugins > Manage plugins.", "OK", Cancel: null);
    }

    private void ManagePluginsClick(object Sender, RoutedEventArgs Event)
    {
        new PluginsWindow(PluginService, Path.Combine(AppContext.BaseDirectory, Config.PluginFolderName)) { Owner = this }.ShowDialog();
        RefreshPlugins();
    }

    private void RefreshPlugins()
    {
        ViewModel.SetPluginCommands(PluginService.Commands);
        ViewModel.SetPluginExporters(PluginService.Exporters);
        ViewModel.NotifyEffectChoices();
        int Count = PluginService.LoadedPlugins.Count;
        int Components = PluginService.Commands.Count + PluginService.Effects.Count + PluginService.Exporters.Count + PluginService.Importers.Count + PluginService.Workspaces.Count;
        PluginStatus.Text = Count == 0 ? "No plugins loaded" : $"{Count} plugin{(Count == 1 ? "" : "s")} · {Components} component{(Components == 1 ? "" : "s")}";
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
        ViewModel.ViewerTime = Math.Clamp(Seconds, 0, Math.Max(ViewModel.ViewerDuration, 0));
        ViewModel.ApplyDynamicTrim();
    }

    private void MatchFrame()
    {
        Engine.Pause();
        ViewModel.MatchFrame();
        if (ViewModel.SourceAsset is not null)
        {
            ShowSource(true);
        }
    }

    private void ShowPasteAttributes()
    {
        if (!ViewModel.CanPasteAttributes)
        {
            ViewModel.PasteAttributes([]);
            return;
        }

        if (PasteAttributesWindow.Ask(this) is { Count: > 0 } Groups)
        {
            ViewModel.PasteAttributes(Groups);
        }
    }

    private void ShowFullScreen() => new FullScreenWindow(this, Screen) { Owner = this }.Show();

    public void ShowMulticam(bool Show)
    {
        if (Show && !ViewModel.HasMulticam)
        {
            ViewModel.Status = "Select camera angles and use Make a multicam clip first";
            MulticamViewerButton.IsChecked = false;
            return;
        }

        if (ViewModel.SourceMode)
        {
            ShowSource(false);
        }

        ViewModel.MulticamView = Show;
        MulticamViewerButton.IsChecked = Show;
        TimelineViewerButton.IsChecked = !Show;
        ViewerTexts.Visibility = Show ? Visibility.Collapsed : Visibility.Visible;
        Engine.Refresh();
    }

    private void ViewerModeClick(object Sender, RoutedEventArgs Event)
    {
        string Mode = (string)((FrameworkElement)Sender).Tag;
        if (Mode == "Multicam")
        {
            ShowMulticam(true);
            return;
        }

        if (ViewModel.MulticamView)
        {
            ShowMulticam(false);
        }

        ShowSource(Mode == "Source");
    }

    public void ShowSource(bool Source)
    {
        if (Source && ViewModel.SourceAsset is null)
        {
            ViewModel.Status = "Pick a clip in the media pool to open it in the source viewer";
            SourceViewerButton.IsChecked = ViewModel.SourceMode;
            TimelineViewerButton.IsChecked = !ViewModel.SourceMode;
            return;
        }

        Engine.Pause();
        ViewModel.MulticamView &= !Source;
        MulticamViewerButton.IsChecked = ViewModel.MulticamView;
        ViewModel.SourceMode = Source;
        SourceViewerButton.IsChecked = Source;
        TimelineViewerButton.IsChecked = !Source && !ViewModel.MulticamView;
        ViewerTexts.Visibility = Source ? Visibility.Collapsed : Visibility.Visible;
        Engine.Refresh();
        ViewModel.Status = Source ? "Source viewer: I and O mark the source, comma inserts, full stop overwrites" : "Showing the timeline";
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

    private void LeaveBox()
    {
        Keyboard.ClearFocus();
        FocusManager.SetFocusedElement(this, this);
    }

    private void LeaveClickedOffBox()
    {
        if (Keyboard.FocusedElement is TextBox { IsMouseOver: false })
        {
            LeaveBox();
        }
    }

    private void WindowPreviewKeyDown(object Sender, KeyEventArgs Event)
    {
        if (Keyboard.FocusedElement is TextBox)
        {
            if (Event.Key == Key.Escape || (Event.Key == Key.Enter && Keyboard.FocusedElement is TextBox { AcceptsReturn: false }))
            {
                LeaveBox();
                Event.Handled = true;
            }
            else
            {
                ViewModel.BeginGesture();
            }

            return;
        }

        Event.Handled = Commands.TryRun(Chord.From(Event), IsEditing);
    }

    private void CommandClick(object Sender, RoutedEventArgs Event)
    {
        if (Sender is FrameworkElement { Tag: string Id } && Commands.Find(Id) is { } Command && Command.CanRun?.Invoke() != false)
        {
            Command.Run();
        }
    }

    public CommandTable Commands { get; private set; } = null!;

    private void UpdateMenuShortcuts()
    {
        foreach (MenuItem Item in EditorMenu.Items.OfType<MenuItem>().SelectMany(Descendants))
        {
            if (Item.Tag is string Id && Commands.Find(Id) is { } Command)
            {
                Item.InputGestureText = Command.Shortcut;
            }
        }

        static IEnumerable<MenuItem> Descendants(MenuItem Item) => Item.Items.OfType<MenuItem>().SelectMany(Descendants).Prepend(Item);
    }

    public void ShowCommandPalette() => new CommandPaletteWindow(Commands, IsEditing) { Owner = this }.ShowDialog();

    private IEnumerable<EditorCommand> CreateCommands()
    {
        bool Editing() => IsEditing;
        EditorCommand Make(string Id, string Name, string Category, Action Run, string[] Keys, string[]? Premiere = null, string[]? Resolve = null, bool Anywhere = false, bool Clip = false)
        {
            Dictionary<string, string[]> Presets = [];
            if (Premiere is not null)
            {
                Presets["Premiere Pro"] = Premiere;
            }

            if (Resolve is not null)
            {
                Presets["DaVinci Resolve"] = Resolve;
            }

            Action Guarded = !Clip ? Run : () =>
            {
                if (ViewModel.SelectionCount == 0 && ViewModel.SelectedKeyframes.Count == 0)
                {
                    ViewModel.Status = $"{Name}: select a clip first";
                    return;
                }

                Run();
            };
            return new EditorCommand { Id = Id, Name = Name, Category = Category, Run = Guarded, Keys = Keys, Presets = Presets, Anywhere = Anywhere, CanRun = Anywhere ? null : Editing };
        }

        RoutedEventArgs None = new();
        return
        [
            Make("palette", "Command palette", "General", ShowCommandPalette, ["Ctrl+Shift+P"], Anywhere: true),
            Make("shortcuts", "Keyboard shortcuts", "General", () => new KeyboardShortcutsWindow(Commands) { Owner = this }.ShowDialog(), ["Ctrl+Alt+K"], Anywhere: true),
            Make("new", "New project", "File", () => _ = NewProjectAsync(), ["Ctrl+N"], Anywhere: true),
            Make("open", "Open project", "File", () => _ = BrowseProjectAsync(), ["Ctrl+O"], Anywhere: true),
            Make("home", "All projects", "File", () => HomeClick(this, None), []),
            Make("save", "Save", "File", () => _ = SaveProject(false), ["Ctrl+S"]),
            Make("save-as", "Save as", "File", () => _ = SaveProject(true), ["Ctrl+Shift+S"]),
            Make("import", "Import media", "File", ImportFromDialog, ["Ctrl+I"]),
            Make("relink", "Relink selected media", "File", RelinkSelectedMedia, []),
            Make("remove-unused", "Remove unused media", "File", ViewModel.RemoveUnusedMedia, []),
            Make("export", "Export", "File", () => Export(ExportScope.Timeline), ["Ctrl+M"], Resolve: ["Ctrl+Shift+E"]),
            Make("export-range", "Export marked range", "File", () => Export(ExportScope.Range), []),
            Make("export-clip", "Export selected clip", "File", () => Export(ExportScope.Clip), []),
            Make("render-queue", "Render queue", "File", () => RenderQueueClick(this, None), [], Anywhere: true),
            Make("project-settings", "Project settings", "File", () => ShowProjectSettings(false), []),
            Make("settings", "Settings", "General", ShowSettings, ["Ctrl+,"], Anywhere: true),
            Make("updates", "Check for updates", "Help", () => _ = CheckForUpdatesAsync(), ["Ctrl+U"], Anywhere: true),
            Make("plugins", "Manage plugins", "Plugins", () => ManagePluginsClick(this, None), [], Anywhere: true),
            Make("undo", "Undo", "Edit", ViewModel.Undo, ["Ctrl+Z"]),
            Make("redo", "Redo", "Edit", ViewModel.Redo, ["Ctrl+Shift+Z", "Ctrl+Y"]),
            Make("split", "Split at playhead", "Edit", () => ViewModel.Split(), ["Ctrl+B", "Ctrl+K"], ["Ctrl+K"], ["Ctrl+B", "Ctrl+\\"]),
            Make("duplicate", "Duplicate", "Edit", ViewModel.DuplicateSelected, ["Ctrl+D"], [], [], Clip: true),
            Make("dissolve", "Apply dissolve", "Edit", ViewModel.ApplyDefaultTransition, ["Shift+D"], ["Ctrl+D"], ["Ctrl+T"]),
            Make("crossfade", "Apply audio crossfade", "Edit", ViewModel.ApplyDefaultAudioCrossfade, ["Ctrl+Shift+D"], ["Ctrl+Shift+D"], ["Ctrl+Shift+T"]),
            Make("delete", "Delete", "Edit", () => ViewModel.DeleteSelected(false), ["Del", "Backspace"], Clip: true),
            Make("ripple-delete", "Ripple delete", "Edit", () => ViewModel.DeleteSelected(true), ["Shift+Del", "Shift+Backspace"], ["Shift+Del"], ["Shift+Backspace", "Shift+Del"], Clip: true),
            Make("unlink", "Unlink audio and video", "Edit", ViewModel.Unlink, [], ["Ctrl+L"], ["Ctrl+Alt+L"], Clip: true),
            Make("deselect", "Clear the selection", "Edit", Deselect, ["Esc"]),
            Make("add-text", "Add text", "Timeline", ViewModel.AddText, ["Ctrl+T"], ["Ctrl+Alt+T"], []),
            Make("add-video-track", "Add video track", "Timeline", () => ViewModel.Checkpoint(() => ViewModel.AddTrack(TrackKind.Video)), []),
            Make("add-audio-track", "Add audio track", "Timeline", () => ViewModel.Checkpoint(() => ViewModel.AddTrack(TrackKind.Audio)), []),
            Make("format", "Change format", "Timeline", ShowFormatDialog, []),
            Make("add-marker", "Add marker", "Markers", ViewModel.AddMarker, ["M"]),
            Make("previous-marker", "Previous marker", "Markers", () => ViewModel.JumpToMarker(-1), ["Ctrl+Shift+M"], ["Ctrl+Shift+M"], ["Shift+Up"]),
            Make("next-marker", "Next marker", "Markers", () => ViewModel.JumpToMarker(1), ["Shift+M"], ["Shift+M"], ["Shift+Down"]),
            Make("delete-marker", "Remove marker at playhead", "Markers", ViewModel.DeleteMarker, []),
            Make("range-in", "Set range in", "Markers", () => { if (ViewModel.SourceMode) { ViewModel.MarkSource(true); } else { ViewModel.SetRangeIn(); } }, ["I"]),
            Make("range-out", "Set range out", "Markers", () => { if (ViewModel.SourceMode) { ViewModel.MarkSource(false); } else { ViewModel.SetRangeOut(); } }, ["O"]),
            Make("clear-range", "Clear range", "Markers", ViewModel.ClearRange, ["Alt+X"], ["Ctrl+Shift+X"], ["Alt+X"]),
            Make("snapping", "Snapping on or off", "Timeline", ToggleSnapping, ["N"], ["S"], ["N"]),
            Make("zoom-in", "Zoom in", "Timeline", () => Timeline.ZoomBy(1.5), ["=", "Add"]),
            Make("zoom-out", "Zoom out", "Timeline", () => Timeline.ZoomBy(1 / 1.5), ["-", "Subtract"]),
            Make("zoom-fit", "Zoom to fit", "Timeline", Timeline.ZoomToFit, ["Shift+Z"], ["\\"], ["Shift+Z"]),
            Make("find", "Find in timeline", "Timeline", Timeline.FocusSearch, ["Ctrl+F"]),
            Make("play", "Play or pause", "Playback", Engine.Toggle, ["Space"]),
            Make("pause", "Pause", "Playback", Engine.Pause, ["K"]),
            Make("play-forward", "Play forwards, faster each press", "Playback", () => Engine.Shuttle(1), ["L"]),
            Make("play-backward", "Play backwards, faster each press", "Playback", () => Engine.Shuttle(-1), ["J"]),
            Make("copy", "Copy clips", "Edit", ViewModel.CopySelection, ["Ctrl+C"]),
            Make("cut", "Cut clips", "Edit", ViewModel.CutSelection, ["Ctrl+X"]),
            Make("paste", "Paste clips at the playhead", "Edit", () => ViewModel.PasteClips(false), ["Ctrl+V"]),
            Make("paste-insert", "Paste and push the rest along", "Edit", () => ViewModel.PasteClips(true), ["Ctrl+Shift+V"]),
            Make("frame-back", "One frame back", "Playback", () => SeekTo(ViewModel.ViewerTime - ViewModel.FrameSeconds), ["Left"]),
            Make("frame-forward", "One frame forward", "Playback", () => SeekTo(ViewModel.ViewerTime + ViewModel.FrameSeconds), ["Right"]),
            Make("second-back", "One second back", "Playback", () => SeekTo(ViewModel.ViewerTime - 1), ["Shift+Left"]),
            Make("second-forward", "One second forward", "Playback", () => SeekTo(ViewModel.ViewerTime + 1), ["Shift+Right"]),
            Make("previous-edit", "Previous edit point", "Playback", () => JumpToEdit(-1), ["Up"]),
            Make("next-edit", "Next edit point", "Playback", () => JumpToEdit(1), ["Down"]),
            Make("start", "Go to start", "Playback", () => SeekTo(0), ["Home"]),
            Make("exit", "Exit", "File", Close, ["Alt+F4"], Anywhere: true),
            Make("mixer", "Show or hide the mixer", "View", () => ViewModel.ShowMixer = !ViewModel.ShowMixer, []),
            Make("safe-zones", "Show or hide safe zones", "View", () => ViewModel.Project.ShowSafeAreas = !ViewModel.Project.ShowSafeAreas, []),
            Make("releases", "View releases on GitHub", "Help", () => ViewReleasesClick(this, None), [], Anywhere: true),
            Make("report", "Report a crash or problem", "Help", () => ReportClick(this, None), [], Anywhere: true),
            Make("setup", "Test playback and choose a shortcut layout", "Help", () => SetupClick(this, None), [], Anywhere: true),
            Make("shortcut-sheet", "Keyboard shortcut sheet", "Help", () => new ShortcutSheetWindow(Commands) { Owner = this }.Show(), ["F1"], Anywhere: true),
            Make("end", "Go to end", "Playback", () => SeekTo(ViewModel.ViewerDuration), ["End"]),
            Make("select-all", "Select all clips", "Edit", ViewModel.SelectAll, ["Ctrl+A"]),
            Make("select-track", "Select every clip on the selected clip's track", "Edit", ViewModel.SelectSelectedTrack, ["Ctrl+Shift+A"], Clip: true),
            Make("save-version", "Save a numbered version", "File", () => _ = SaveVersionAsync(), ["Ctrl+Alt+S"]),
            Make("collect", "Collect project and media", "File", () => _ = CollectAsync(), []),
            Make("relink-folder", "Relink missing media from a folder", "File", () => _ = RelinkFolderAsync(), []),
            Make("versions", "Versions and backups", "File", () => new VersionsWindow(ProjectService, ViewModel) { Owner = this }.ShowDialog(), []),
            Make("adjustment", "Add adjustment layer", "Timeline", ViewModel.AddAdjustmentLayer, []),
            Make("new-timeline", "New timeline", "Timeline", ViewModel.NewTimeline, ["Ctrl+Alt+N"]),
            Make("nest", "Nest selection into a compound clip", "Timeline", ViewModel.NestSelection, ["Alt+G"], ["Alt+G"], ["Alt+G"]),
            Make("open-compound", "Open compound clip", "Timeline", ViewModel.OpenSelectedCompound, ["Ctrl+Enter"], Clip: true),
            Make("break-apart", "Break compound clip apart", "Timeline", ViewModel.BreakApart, ["Ctrl+Alt+G"]),
            Make("insert", "Insert from source", "Edit", () => ViewModel.PlaceFromSource(SourceEdit.Insert), [","], [","], ["F9"]),
            Make("overwrite", "Overwrite from source", "Edit", () => ViewModel.PlaceFromSource(SourceEdit.Overwrite), ["."], ["."], ["F10"]),
            Make("replace", "Replace the clip under the playhead with the source", "Edit", () => ViewModel.PlaceFromSource(SourceEdit.Replace), ["F11"]),
            Make("fit-to-fill", "Fit the source into the marked range", "Edit", () => ViewModel.PlaceFromSource(SourceEdit.FitToFill), ["Shift+F11"]),
            Make("place-on-top", "Place the source on the first free track above", "Edit", () => ViewModel.PlaceFromSource(SourceEdit.PlaceOnTop), ["F12"]),
            Make("append", "Add the source to the end of the timeline", "Edit", () => ViewModel.PlaceFromSource(SourceEdit.Append), ["Shift+F12"]),
            Make("ripple-overwrite", "Ripple overwrite the clip under the playhead", "Edit", () => ViewModel.PlaceFromSource(SourceEdit.RippleOverwrite), ["Shift+F10"]),
            Make("match-frame", "Match frame: open this frame's source", "Edit", MatchFrame, ["F"]),
            Make("paste-attributes", "Paste attributes onto the selection", "Edit", ShowPasteAttributes, ["Alt+V"]),
            Make("select-forward", "Select every clip from the playhead on", "Edit", () => ViewModel.SelectFrom(true, false), ["Y"], ["A"], ["Y"]),
            Make("select-backward", "Select every clip up to the playhead", "Edit", () => ViewModel.SelectFrom(false, false), ["Alt+Y"], ["Shift+A"], ["Alt+Y"]),
            Make("select-forward-track", "Select clips from the playhead on, on this track", "Edit", () => ViewModel.SelectFrom(true, true), ["Shift+Y"]),
            Make("dynamic-trim", "Dynamic trim: roll the nearest cut with J, K and L", "Trim", () => ViewModel.ToggleDynamicTrim(false), ["Alt+W"], ["Alt+W"], ["W"]),
            Make("dynamic-ripple", "Dynamic trim: ripple the nearest cut with J, K and L", "Trim", () => ViewModel.ToggleDynamicTrim(true), ["Alt+Shift+W"], ["Alt+Shift+W"], ["Shift+W"]),
            Make("loop", "Loop playback", "Playback", () => ViewModel.Loop = !ViewModel.Loop, ["Ctrl+/"]),
            Make("scrub-sound", "Hear sound while scrubbing on or off", "Playback", () => ViewModel.ScrubSound = !ViewModel.ScrubSound, ["Shift+S"]),
            Make("full-screen", "Full-screen viewer", "View", ShowFullScreen, ["Ctrl+Shift+F"]),
            Make("make-multicam", "Make a multicam clip from the selected angles", "Timeline", () => _ = Follow(ViewModel.MakeMulticamAsync(true)), []),
            Make("detect-scenes", "Cut the selected clips at their scene changes", "Timeline", () => _ = Follow(ViewModel.DetectScenesAsync()), []),
            Make("render-in-place", "Render the selected clips in place", "Timeline", () => _ = Follow(ViewModel.RenderInPlaceAsync(RenderedFolder)), []),
            Make("restore-original", "Restore clips rendered in place", "Timeline", ViewModel.RestoreOriginal, []),
            Make("cache-range", "Render the marked range into the cache", "Playback", () => _ = Follow(ViewModel.CacheRangeAsync()), []),
            Make("grab-still", "Grab a still for the gallery", "Color", () => _ = Follow(ViewModel.GrabStillAsync()), ["Ctrl+Shift+G"]),
            Make("mask-object", "Add an object mask", "Effects", () => ViewModel.AddModelMask(MaskStore.BuiltIn.Id), []),
            Make("smart-cache", "Smart render cache on or off", "Playback", () => ViewModel.SmartCache = !ViewModel.SmartCache, []),
            Make("clear-cache", "Clear the render cache", "Playback", ViewModel.ClearCache, []),
            Make("multicam-viewer", "Show the multicam angles in the viewer", "View", () => ShowMulticam(!ViewModel.MulticamView), ["Shift+4"]),
            .. Enumerable.Range(0, 9).Select(Angle => Make($"angle-{Angle + 1}", $"Cut to angle {Angle + 1}", "Multicam", () => ViewModel.SwitchAngle(Angle), [$"{Angle + 1}"])),
            .. Enumerable.Range(0, 9).Select(Angle => Make($"switch-angle-{Angle + 1}", $"Switch this shot to angle {Angle + 1} without cutting", "Multicam", () => ViewModel.SwitchAngle(Angle, false), [$"Alt+{Angle + 1}"])),
            Make("lift", "Lift the range or selection", "Edit", () => ViewModel.Lift(false), [";"], [";"], ["Shift+["]),
            Make("extract", "Extract the range or selection", "Edit", () => ViewModel.Lift(true), ["'"], ["'"], ["Shift+]"]),
            Make("ripple-trim-start", "Ripple trim start to playhead", "Trim", () => ViewModel.RippleTrimToPlayhead(true), ["Q"], ["Q"], ["Ctrl+Shift+["]),
            Make("ripple-trim-end", "Ripple trim end to playhead", "Trim", () => ViewModel.RippleTrimToPlayhead(false), ["W"], ["W"], ["Ctrl+Shift+]"]),
            Make("extend-edit", "Roll the nearest cut to the playhead", "Trim", ViewModel.ExtendEditToPlayhead, ["E"], ["E"], ["E"]),
            Make("nudge-left", "Move selection one frame earlier", "Trim", () => ViewModel.Nudge(-1), ["Alt+Left"], ["Alt+Left"], [","], Clip: true),
            Make("nudge-right", "Move selection one frame later", "Trim", () => ViewModel.Nudge(1), ["Alt+Right"], ["Alt+Right"], ["."], Clip: true),
            Make("slip-left", "Slip selection one frame earlier", "Trim", () => ViewModel.Slip(-1), ["Ctrl+Alt+Left"], ["Ctrl+Alt+Left"], ["Shift+,"]),
            Make("slip-right", "Slip selection one frame later", "Trim", () => ViewModel.Slip(1), ["Ctrl+Alt+Right"], ["Ctrl+Alt+Right"], ["Shift+."]),
            Make("slide-left", "Slide selection one frame earlier", "Trim", () => ViewModel.Slide(-1), ["Alt+Shift+Left"], ["Alt+Shift+Left"], ["Alt+,"], Clip: true),
            Make("slide-right", "Slide selection one frame later", "Trim", () => ViewModel.Slide(1), ["Alt+Shift+Right"], ["Alt+Shift+Right"], ["Alt+."], Clip: true),
            Make("trim-end-shorter", "Trim end one frame shorter", "Trim", () => ViewModel.TrimSelection(false, -1), ["Ctrl+Left"], Clip: true),
            Make("trim-end-longer", "Trim end one frame longer", "Trim", () => ViewModel.TrimSelection(false, 1), ["Ctrl+Right"], Clip: true),
            Make("trim-start-earlier", "Trim start one frame earlier", "Trim", () => ViewModel.TrimSelection(true, 1), ["Ctrl+Shift+Left"], Clip: true),
            Make("trim-start-later", "Trim start one frame later", "Trim", () => ViewModel.TrimSelection(true, -1), ["Ctrl+Shift+Right"], Clip: true),
            Make("magnetic", "Magnetic timeline on or off", "Timeline", () => ViewModel.Magnetic = !ViewModel.Magnetic, ["Alt+M"]),
            Make("source-viewer", "Show the source viewer", "View", () => ShowSource(true), ["Shift+2"]),
            Make("timeline-viewer", "Show the timeline in the viewer", "View", () => ShowSource(false), ["Shift+3"]),
            Make("speed-half", "Half speed", "Speed", () => ViewModel.SetSpeed(0.5), []),
            Make("speed-normal", "Normal speed", "Speed", () => ViewModel.SetSpeed(1), []),
            Make("speed-double", "Double speed", "Speed", () => ViewModel.SetSpeed(2), []),
            Make("reverse", "Play the clip backwards", "Speed", ViewModel.ToggleReverse, ["Ctrl+R"], ["Ctrl+R"], ["Ctrl+R"], Clip: true),
            Make("freeze", "Add a freeze frame", "Speed", ViewModel.AddFreezeFrame, ["Shift+F"], ["Ctrl+Shift+K"], ["Shift+R"]),
            Make("copy-keyframes", "Copy keyframes", "Keyframes", ViewModel.CopyKeyframes, ["Ctrl+Alt+C"], Clip: true),
            Make("paste-keyframes", "Paste keyframes at the playhead", "Keyframes", () => ViewModel.PasteKeyframes(), ["Ctrl+Alt+V"], Clip: true),
            Make("reverse-keyframes", "Reverse keyframes", "Keyframes", () => ViewModel.TransformKeyframes(1, 0, true), [], Clip: true),
            Make("delete-keyframes", "Delete selected keyframes", "Keyframes", ViewModel.DeleteKeyframes, [], Clip: true),
            Make("add-shape", "Add shape", "Timeline", ViewModel.AddShape, []),
            Make("add-null", "Add null object", "Timeline", ViewModel.AddNull, []),
            Make("import-captions", "Import captions", "File", ImportCaptionsFromDialog, []),
            Make("import-project", "Import from another project", "File", ImportProjectFromDialog, []),
            Make("import-timeline", "Import a timeline from Premiere, Resolve or Final Cut (XML, FCPXML, EDL, OTIO)", "File", ImportTimelineFromDialog, []),
            Make("export-timeline", "Export the timeline as XML, EDL or OTIO", "File", ExportTimelineToDialog, []),
            Make("save-project-preset", "Save project settings as a preset", "File", SaveProjectPreset, []),
            Make("run-script", "Run a C# script", "Plugins", () => _ = RunScriptFromDialogAsync(), []),
            Make("quick-open", "Quick open a video", "File", () => _ = QuickOpenFromDialog(), ["Ctrl+Shift+O"], Anywhere: true),
            Make("insert-template", "Insert a template", "Timeline", InsertTemplate, []),
            Make("save-template", "Save selection as a template", "Timeline", SaveTemplate, []),
            Make("export-captions", "Export captions", "File", ExportCaptionsToDialog, []),
            Make("graph-editor", "Graph editor", "Keyframes", ShowGraphEditor, ["Shift+F3"]),
            Make("previous-keyframe", "Previous keyframe", "Keyframes", () => ViewModel.JumpToKeyframe(-1), ["["], Clip: true),
            Make("next-keyframe", "Next keyframe", "Keyframes", () => ViewModel.JumpToKeyframe(1), ["]"], Clip: true),
            Make("scopes", "Scopes", "View", ShowScopes, ["Ctrl+Shift+W"]),
            Make("voiceover", "Record a voiceover", "Audio", () => _ = ToggleVoiceoverAsync(), ["Ctrl+Shift+R"]),
            Make("adr", "Record ADR over the marked line", "Audio", () => _ = RecordLineAsync(), ["Ctrl+Alt+R"]),
            Make("transcript", "Transcript, text editing and captions from speech", "Audio", ShowTranscript, ["Alt+T"]),
            Make("add-bus", "Add a mixer bus", "Audio", ViewModel.AddBus, []),
            Make("match-loudness", "Level selected clips to -16 LUFS", "Audio", () => _ = Follow(ViewModel.MatchLoudnessAsync()), []),
            Make("sync-audio", "Sync selected clips by sound", "Audio", () => _ = Follow(ViewModel.SyncByAudioAsync()), []),
            Make("text-to-speech", "Text to speech: read titles or typed words aloud", "Audio", ShowTextToSpeech, []),
            Make("remove-silences", "Remove the silences from the selected clips", "Audio", () => _ = Follow(ViewModel.RemoveSilencesAsync()), []),
            Make("detect-beats", "Find the beats in the selected music", "Audio", () => _ = Follow(ViewModel.DetectBeatsAsync()), []),
            Make("clear-beats", "Clear the beats from the selected music", "Audio", ViewModel.ClearBeats, []),
            Make("stabilize", "Stabilize the selected clip", "Effects", () => _ = Follow(ViewModel.StabilizeAsync()), []),
            Make("deflicker", "Deflicker the selected clip", "Effects", () => _ = Follow(ViewModel.DeflickerAsync()), []),
            Make("mask-rectangle", "Add a rectangle mask", "Effects", () => ViewModel.AddMask(ShapeKind.Rectangle), []),
            Make("mask-ellipse", "Add an ellipse mask", "Effects", () => ViewModel.AddMask(ShapeKind.Ellipse), []),
            .. EffectCatalog.BuiltIn.Select(Definition => Make($"effect-{Definition.Kind.ToLowerInvariant()}", $"Add effect: {Definition.Name}", "Effects", () => ViewModel.AddEffect(Definition.Kind), [])),
        ];
    }

    private async Task RunScriptFromDialogAsync()
    {
        OpenFileDialog Dialog = new() { Title = "Run a script", Filter = "C# script|*.csx" };
        if (Dialog.ShowDialog(this) != true)
        {
            return;
        }

        Engine.Pause();
        ViewModel.Status = $"Running {Path.GetFileName(Dialog.FileName)}…";
        StringWriter Output = new();
        bool Worked = await ScriptHost.RunFileAsync(Dialog.FileName, [], Output, ViewModel);
        ViewModel.NotifyTimelineChanged();
        ViewModel.Status = Worked ? $"{Path.GetFileName(Dialog.FileName)} finished" : $"{Path.GetFileName(Dialog.FileName)} failed";
        if (Output.ToString().Trim() is { Length: > 0 } Printed)
        {
            MessageBox.Show(this, Printed, Path.GetFileName(Dialog.FileName), MessageBoxButton.OK, Worked ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
    }

    private void ImportTimelineFromDialog()
    {
        OpenFileDialog Dialog = new() { Title = "Import a timeline", Filter = Interchange.OpenFilter };
        if (Dialog.ShowDialog(this) == true)
        {
            ViewModel.ImportTimeline(Dialog.FileName);
        }
    }

    private void ExportTimelineToDialog()
    {
        SaveFileDialog Dialog = new() { Title = "Export the timeline for another editor", Filter = Interchange.SaveFilter, FileName = ViewModel.Project.OpenSequenceName };
        if (Dialog.ShowDialog(this) == true)
        {
            ViewModel.ExportTimeline(Dialog.FileName);
        }
    }

    private void ImportProjectFromDialog()
    {
        if (ProjectService.ChooseProject() is not { } FilePath)
        {
            return;
        }

        try
        {
            ViewModel.ImportProject(ProjectService.Relink(ProjectService.Deserialize(File.ReadAllText(FilePath))));
        }
        catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            ShowError("Couldn't read that project", Exception);
        }
    }

    private void SaveProjectPreset()
    {
        Directory.CreateDirectory(ProjectPresets.Folder);
        SaveFileDialog Dialog = new() { Title = "Save project settings as a preset", Filter = $"Sequence project|*{Config.ProjectExtension}", InitialDirectory = ProjectPresets.Folder, FileName = ViewModel.Project.ProjectName };
        if (Dialog.ShowDialog(this) == true)
        {
            ProjectPresets.Save(ViewModel.Project, Dialog.FileName);
            ViewModel.Status = $"Saved preset {Path.GetFileNameWithoutExtension(Dialog.FileName)}. It's listed under New project";
        }
    }

    private void ImportCaptionsFromDialog()
    {
        OpenFileDialog Dialog = new() { Title = "Import captions", Filter = "Captions|*.srt;*.vtt;*.ass;*.ssa" };
        if (Dialog.ShowDialog(this) == true)
        {
            ViewModel.ImportCaptions(Dialog.FileName);
        }
    }

    private void ExportCaptionsToDialog()
    {
        SaveFileDialog Dialog = new() { Title = "Export captions", Filter = "SubRip|*.srt|WebVTT|*.vtt|Advanced SubStation|*.ass", FileName = ViewModel.Project.ProjectName };
        if (Dialog.ShowDialog(this) == true)
        {
            ViewModel.ExportCaptions(Dialog.FileName);
        }
    }

    private void InsertTemplate()
    {
        Engine.Pause();
        new TemplateWindow(ViewModel) { Owner = this }.ShowDialog();
    }

    private void SaveTemplate()
    {
        Directory.CreateDirectory(Templates.Folder);
        SaveFileDialog Dialog = new() { Title = "Save as a template", Filter = $"Sequence template|*{Config.TemplateExtension}", InitialDirectory = Templates.Folder, FileName = "My title" };
        if (Dialog.ShowDialog(this) == true)
        {
            ViewModel.SaveTemplate(Dialog.FileName);
        }
    }

    public async Task QuickOpenAsync(string FilePath)
    {
        MediaAsset Asset = MediaImportService.CreateAssets([FilePath]).Single();
        await MediaImportService.ProbeAsync(Asset);
        if (Asset.Kind != MediaKind.Video || Asset.Width == 0)
        {
            ViewModel.Status = $"{Path.GetFileName(FilePath)} isn't a video Sequence can open";
            return;
        }

        new QuickOpenWindow(Asset, this) { Owner = this }.Show();
    }

    private async Task QuickOpenFromDialog()
    {
        OpenFileDialog Dialog = new() { Title = "Quick open a video", Filter = $"Video|{string.Join(';', QuickTrim.Extensions.Select(Extension => $"*{Extension}"))}" };
        if (Dialog.ShowDialog(this) == true)
        {
            await QuickOpenAsync(Dialog.FileName);
        }
    }

    public async Task<bool> StartProjectFromAsync(MediaAsset Asset, double In, double Out)
    {
        if (!await ConfirmLeaveAsync())
        {
            return false;
        }

        ProjectState Project = new()
        {
            ProjectName = Path.GetFileNameWithoutExtension(Asset.FilePath),
            CanvasWidth = Math.Max(16, Asset.Width),
            CanvasHeight = Math.Max(16, Asset.Height),
            FramesPerSecond = Asset.FramesPerSecond > 0 ? Math.Round(Asset.FramesPerSecond, 3) : 30
        };
        string FilePath = ProjectLibrary.UniquePath(ProjectLibrary.DefaultFolder, Project.ProjectName);
        await ProjectService.CreateAsync(Project, FilePath);
        ProjectLibrary.Add(FilePath);
        ViewModel.LoadProject(Project);
        ShowEditor();
        await AddClipToProjectAsync(Asset, In, Out);
        await ProjectService.SaveAsync(ViewModel.Project, false);
        return true;
    }

    public async Task AddClipToProjectAsync(MediaAsset Asset, double In, double Out)
    {
        MediaAsset Fresh = MediaImportService.CreateAssets([Asset.FilePath]).Single();
        await ViewModel.ImportAsync([Fresh]);
        MediaAsset Placed = ViewModel.Project.Assets.FirstOrDefault(Item => Item.FilePath == Asset.FilePath) ?? Fresh;
        ViewModel.AppendRange(Placed, In, Out);
    }

    private Recorder? Voiceover;
    private double VoiceoverStart;
    private (double From, double To)? Line;
    private DispatcherTimer? LineWatch;

    private string RenderedFolder => ProjectService.CurrentPath is { } Saved ? Path.Combine(Path.GetDirectoryName(Saved)!, "Rendered") : Path.Combine(Config.DataFolder, "Rendered");

    private string RecordingsFolder => ProjectService.CurrentPath is { } Saved ? Path.Combine(Path.GetDirectoryName(Saved)!, "Recordings") : Path.Combine(Config.DataFolder, "Recordings");

    public Task BounceAsync(Track Lane) => ViewModel.BounceTrackAsync(Lane, RecordingsFolder);

    public async Task RecordLineAsync()
    {
        if (Line is not null)
        {
            await FinishLineAsync();
            return;
        }

        if (Voiceover is not null)
        {
            return;
        }

        if (!ViewModel.HasRange)
        {
            ViewModel.Status = "Mark the line with I and O first, then record ADR over it";
            return;
        }

        if (Recorder.Devices == 0)
        {
            ViewModel.Status = "There's no microphone or line input to record from";
            return;
        }

        (double From, double To) = (ViewModel.Project.RangeIn!.Value, ViewModel.Project.RangeOut!.Value);
        Engine.Pause();
        ViewModel.Loop = false;
        ViewModel.PlayheadSeconds = Math.Max(0, From - Config.PrerollSeconds);
        try
        {
            Voiceover = Recorder.Start(Path.Combine(RecordingsFolder, $"ADR {DateTime.Now:yyyy-MM-dd HH.mm.ss}.wav"));
        }
        catch (InvalidOperationException Error)
        {
            ViewModel.Status = Error.Message;
            return;
        }

        VoiceoverStart = ViewModel.PlayheadSeconds;
        Line = (From, To);
        ViewModel.IsRecording = true;
        Engine.Play();
        ViewModel.Status = $"Recording ADR. The line starts in {From - VoiceoverStart:0.0} seconds and stops by itself";
        LineWatch = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Normal, async (_, _) =>
        {
            if (Line is { } Recording && (ViewModel.PlayheadSeconds >= Recording.To + 0.3 || !ViewModel.IsPlaying))
            {
                await FinishLineAsync();
            }
        }, Dispatcher);
    }

    private async Task FinishLineAsync()
    {
        LineWatch?.Stop();
        LineWatch = null;
        if (Line is not { } Recording || Voiceover is null)
        {
            return;
        }

        Line = null;
        string Take = Voiceover.Stop();
        Voiceover = null;
        Engine.Pause();
        ViewModel.IsRecording = false;
        ViewModel.PlayheadSeconds = Recording.From;
        await ViewModel.PlaceTakeAsync(Take, VoiceoverStart, Recording.From, Recording.To);
    }

    public async Task ToggleVoiceoverAsync()
    {
        if (Line is not null)
        {
            await FinishLineAsync();
            return;
        }

        if (Voiceover is null)
        {
            if (Recorder.Devices == 0)
            {
                ViewModel.Status = "There's no microphone or line input to record from";
                return;
            }

            string Folder = RecordingsFolder;
            try
            {
                Voiceover = Recorder.Start(Path.Combine(Folder, $"Voiceover {DateTime.Now:yyyy-MM-dd HH.mm.ss}.wav"));
            }
            catch (InvalidOperationException Error)
            {
                ViewModel.Status = Error.Message;
                return;
            }

            VoiceoverStart = ViewModel.PlayheadSeconds;
            ViewModel.IsRecording = true;
            Engine.Play();
            ViewModel.Status = "Recording a voiceover. Press record again to stop.";
            return;
        }

        string Recording = Voiceover.Stop();
        Voiceover = null;
        Engine.Pause();
        ViewModel.IsRecording = false;
        await ViewModel.PlaceRecordingAsync(Recording, VoiceoverStart);
    }

    private ScopesWindow? ScopesPanel;

    public void ShowScopes()
    {
        if (ScopesPanel is null)
        {
            ScopesPanel = new ScopesWindow(Engine) { Owner = this };
            ScopesPanel.Closed += (_, _) => ScopesPanel = null;
            ScopesPanel.Show();
        }
        else
        {
            ScopesPanel.Activate();
        }
    }

    private GraphEditorWindow? GraphEditor;
    private TranscriptWindow? Transcript;

    public void ShowTranscript()
    {
        if (Transcript is null)
        {
            Transcript = new TranscriptWindow(ViewModel) { Owner = this };
            Transcript.Closed += (_, _) => Transcript = null;
            Transcript.Show();
        }
        else
        {
            Transcript.Activate();
        }
    }

    public void ShowTextToSpeech() => new TextToSpeechWindow(ViewModel, RecordingsFolder) { Owner = this }.Show();

    public void ShowGraphEditor()
    {
        if (GraphEditor is null)
        {
            GraphEditor = new GraphEditorWindow(ViewModel) { Owner = this };
            GraphEditor.Closed += (_, _) => GraphEditor = null;
            GraphEditor.Show();
        }
        else
        {
            GraphEditor.Activate();
        }
    }

    private void Deselect()
    {
        if (ViewModel.DynamicTrim)
        {
            ViewModel.ToggleDynamicTrim(false);
        }
        else if (ExportCancellation is not null)
        {
            ExportCancellation.Cancel();
        }
        else
        {
            ViewModel.SelectedClip = null;
        }
    }

    private void ToggleSnapping()
    {
        ViewModel.SnapEnabled = !ViewModel.SnapEnabled;
        ViewModel.Status = ViewModel.SnapEnabled ? "Snapping on" : "Snapping off";
    }


    private void ViewerPreviewMouseDown(object Sender, MouseButtonEventArgs Event)
    {
        if (ViewModel.PickingSubject is not null && !ViewModel.SourceMode)
        {
            Point Picked = Event.GetPosition(ViewerCanvas);
            _ = ViewModel.PickSubjectAtAsync(Picked.X, Picked.Y);
            Event.Handled = true;
            return;
        }

        if (ViewModel.MulticamView && !ViewModel.SourceMode)
        {
            Point At = Event.GetPosition(ViewerCanvas);
            ViewModel.PickAngleAt(At.X, At.Y);
            Event.Handled = true;
        }
    }

    private void ViewerMouseDown(object Sender, MouseButtonEventArgs Event)
    {
        if (ViewModel.SourceMode)
        {
            return;
        }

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

    private void CloseButtonClick(object Sender, RoutedEventArgs Event)
    {
        if (IsEditing)
        {
            HomeClick(Sender, Event);
        }
        else
        {
            Close();
        }
    }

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

        if (IsEditing && !FilePaths.Any(FilePath => Path.GetExtension(FilePath).Equals(Config.ProjectExtension, StringComparison.OrdinalIgnoreCase)))
        {
            await ImportPathsAsync(FilePaths);
        }
        else
        {
            await OpenArgumentsAsync(FilePaths);
        }
    }

    private void ShowError(string Heading, Exception Exception)
    {
        ViewModel.Status = Heading;
        PromptWindow.Ask(this, Heading, Exception.Message, "OK", Cancel: null);
    }

    private async void AutosaveTick(object? Sender, EventArgs Event)
    {
        if (!IsEditing || ViewModel.IsPlaying)
        {
            return;
        }

        try
        {
            if (await ProjectService.SaveRecoveryAsync(ViewModel.Project))
            {
                await ProjectService.SaveHistoryAsync(ViewModel.Project, ViewModel.UndoHistory, ViewModel.RedoHistory);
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
