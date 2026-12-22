using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.ViewModels;
using Sequence.PluginSdk;

namespace Sequence.App.Services;

internal sealed class PluginProjectAccess(MainViewModel Editor, MainWindow? Window = null) : IProjectAccess
{
    private static readonly IReadOnlyDictionary<string, PropertyInfo> Properties = new[]
    {
        "Volume", "FadeInSeconds", "FadeOutSeconds", "CrossfadeSeconds", "TransitionSeconds", "Zoom", "FocalX", "FocalY",
        "PositionX", "PositionY", "FontSize", "TextOpacity", "LowEq", "MidEq", "HighEq", "Room"
    }.ToDictionary(Name => Name, Name => typeof(TimelineClip).GetProperty(Name)!, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyDictionary<string, PropertyInfo> ClipSettings = Settable(typeof(TimelineClip).GetProperties()
        .Select(Property => Property.Name)
        .Except(["FilePath", "Kind", "Original", "Start", "InPoint", "OutPoint", "IsSelected"]), typeof(TimelineClip));

    private static readonly IReadOnlyDictionary<string, PropertyInfo> TrackSettings = Settable(["Name", "VolumeDb", "Pan", "Mute", "Solo", "Locked", "Duck", "DuckDb", "IsCaptions"], typeof(Track));

    private static readonly IReadOnlyDictionary<string, PropertyInfo> ProjectSettings =
        Settable(["CanvasWidth", "CanvasHeight", "FramesPerSecond", "MasterVolumeDb", "LoudnessTarget", "DefaultFit", "VideoBitrateKbps", "AudioBitrateKbps"], typeof(ProjectState));

    private static readonly TimelineClip DefaultClip = new();
    private static readonly Track DefaultTrack = new();
    private static readonly Regex HexColor = new("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$", RegexOptions.Compiled);

    private readonly Dispatcher Ui = Dispatcher.CurrentDispatcher;

    private MainViewModel Editor { get; } = Editor;

    public ProjectSnapshot Read() => OnUi(Snapshot);

    public IReadOnlyList<EffectInfo> Effects => OnUi(() => EffectCatalog.All.Select(Effect => new EffectInfo(Effect.Kind, Effect.Name, Effect.Description, Effect.IsAudio,
        Effect.Parameters.Select(Item => new PluginSdk.EffectParameter(Item.Name, Item.Label, Item.Minimum, Item.Maximum, Item.Default)).ToList())).ToList());

    public IReadOnlyList<CommandInfo> Commands => OnUi(() => Main.Commands.Commands
        .Where(Command => !Config.CommandsWithWindows.Contains(Command.Id))
        .Select(Command => new CommandInfo(Command.Id, Command.Name, Command.Category)).ToList());

    public IReadOnlyList<string> RecentProjects => ProjectLibrary.Recent();

    private MainWindow Main => Window ?? throw new InvalidOperationException("The editor window isn't open.");

    private T OnUi<T>(Func<T> Work) => Ui.CheckAccess() ? Work() : Ui.Invoke(Work);

    private Task<T> OnUiAsync<T>(Func<Task<T>> Work) => Ui.InvokeAsync(Work).Task.Unwrap();

    private void NeedProject()
    {
        if (Window is { IsEditing: false })
        {
            throw new InvalidOperationException("No project is open.");
        }
    }

    public string RunCommand(string CommandId) => OnUi(() =>
    {
        NeedProject();
        EditorCommand Command = Main.Commands.Find(CommandId) ?? throw new ArgumentException($"There's no command called {CommandId}.");
        if (Config.CommandsWithWindows.Contains(CommandId))
        {
            throw new ArgumentException($"{Command.Name} opens a window for the user, so it can't be run from here.");
        }

        Editor.Status = "";
        Command.Run();
        return Editor.Status.Length > 0 ? Editor.Status : "Done";
    });

    public void Select(IReadOnlyList<string> ClipIds) => OnUi(() =>
    {
        NeedProject();
        Editor.Select(ClipIds.Select(ClipWith).ToList(), null);
        return true;
    });

    public async Task<byte[]> PictureAsync(string? AssetId, IReadOnlyList<double> Times, CancellationToken Cancellation)
    {
        ProjectState Scene = OnUi(() =>
        {
            NeedProject();
            return AssetId is null ? Copy() : MediaScene(AssetWith(AssetId));
        });
        if (Scene.Duration <= 0 || Times.Count is 0 or > Config.SheetFrames)
        {
            throw new ArgumentException(Scene.Duration <= 0 ? "There's nothing to look at." : $"Ask for 1 to {Config.SheetFrames} frames at a time.");
        }

        double Last = Math.Max(0, Scene.Duration - 1 / Scene.FramesPerSecond);
        return await Footage.SheetAsync(Scene, Times.Select(Time => Math.Clamp(Time, 0, Last)).ToList(), Cancellation);
    }

    private ProjectState Copy() => ProjectService.Relink(ProjectService.Deserialize(ProjectService.Serialize(Editor.Project)));

    private ProjectState MediaScene(MediaAsset Asset)
    {
        if (Asset.Kind == MediaKind.Audio)
        {
            throw new ArgumentException($"{Asset.Name} is sound only.");
        }

        ProjectState Scene = Editor.SourceProject(Asset);
        if (Asset is { Width: > 0, Height: > 0 })
        {
            double Scale = Math.Min(1, Config.SheetPixels / (double)Math.Max(Asset.Width, Asset.Height));
            (Scene.CanvasWidth, Scene.CanvasHeight) = ((int)(Asset.Width * Scale), (int)(Asset.Height * Scale));
        }

        return Scene;
    }

    private static (double From, double To) Within(double From, double To, double Duration, string Name)
    {
        (From, To) = (Math.Max(0, From), Math.Min(To, Duration));
        return To > From ? (From, To) : throw new ArgumentException($"{Name} is only {Duration:0.###} seconds long.");
    }

    public Task<IReadOnlyList<Moment>> MomentsAsync(string AssetId, double From, double To, int Count, CancellationToken Cancellation)
    {
        MediaAsset Asset = OnUi(() => AssetWith(AssetId));
        (From, To) = Within(From, To, Asset.Duration, Asset.Name);
        return Footage.MomentsAsync(Asset, From, To, Count, Cancellation);
    }

    public async Task<IReadOnlyList<double>> BeatsAsync(string AssetId, double From, double To, CancellationToken Cancellation)
    {
        MediaAsset Asset = OnUi(() => AssetWith(AssetId));
        (From, To) = Within(From, To, Asset.Duration, Asset.Name);
        return await MainViewModel.ReadSound<List<double>?>(Asset, Source => AudioAnalysis.Beats(Source, From, To), null).WaitAsync(Cancellation)
            ?? throw new ArgumentException($"{Asset.Name} has no sound to listen to.");
    }

    public Task<SoundReport> ListenAsync(double From, double To, int Steps, CancellationToken Cancellation)
    {
        ProjectState Scene = OnUi(() =>
        {
            NeedProject();
            return Copy();
        });
        (From, To) = Within(From, To, Scene.Duration, "The timeline");
        return AudioMixer.ListenAsync(Scene, From, To, Steps, Cancellation);
    }

    public Task<WorkState> WaitAsync(double Seconds, CancellationToken Cancellation) => OnUiAsync(() => Main.WaitAsync(Seconds, Cancellation));

    public Task<IReadOnlyList<SpokenLine>> TranscribeAsync(IReadOnlyList<string> ClipIds, bool AddCaptions, CancellationToken Cancellation) => OnUiAsync<IReadOnlyList<SpokenLine>>(async () =>
    {
        Select(ClipIds);
        List<TimelineClip> Clips = Editor.SpeechClips();
        await Editor.TranscribeAsync(Config.SpeechModels[0], "auto", new Progress<SpeechStep>(Step => Editor.Status = Step.Text), Cancellation);
        List<Cue> Lines = Transcriber.Lines(Editor.TimelineWords(Clips));
        if (AddCaptions)
        {
            Editor.CaptionLines(Lines);
        }

        return Lines.Select(Line => new SpokenLine(Line.Start, Line.End, Line.Text)).ToList();
    });

    public Task<IReadOnlyList<AssetSnapshot>> ImportAsync(IReadOnlyList<string> FilePaths) => OnUiAsync<IReadOnlyList<AssetSnapshot>>(async () =>
    {
        NeedProject();
        if (FilePaths.FirstOrDefault(FilePath => !File.Exists(FilePath)) is { } Missing)
        {
            throw new ArgumentException($"There's no file at {Missing}.");
        }

        return (await Main.ImportPathsAsync(FilePaths)).Select(Describe).ToList();
    });

    public Task<string> SaveAsync() => OnUiAsync(() =>
    {
        NeedProject();
        return Main.SaveWithoutAskingAsync();
    });

    public Task OpenAsync(string FilePath) => OnUiAsync(async () =>
    {
        if (!File.Exists(FilePath) || !Path.GetExtension(FilePath).Equals(Config.ProjectExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"There's no Sequence project at {FilePath}.");
        }

        Refuse(Main.OpenProblem(FilePath));
        await Main.OpenProjectAsync(FilePath);
        return true;
    });

    public Task<string> CreateAsync(string Name, int Width, int Height, double FramesPerSecond) => OnUiAsync(async () =>
    {
        Refuse(Main.OpenProblem(null));
        CheckFormat(Width, Height, FramesPerSecond);
        string FilePath = ProjectLibrary.UniquePath(ProjectLibrary.DefaultFolder, Name);
        await Main.StartProjectAsync(new ProjectState
        {
            ProjectName = Name,
            CanvasWidth = Width,
            CanvasHeight = Height,
            FramesPerSecond = FramesPerSecond,
            DefaultFit = Height > Width ? FitMode.Fill : FitMode.Fit
        }, FilePath);
        return FilePath;
    });

    public string Export(string? FilePath, string? Preset, bool RangeOnly) => OnUi(() =>
    {
        NeedProject();
        if (Editor.IsTimelineEmpty || RangeOnly && !Editor.HasRange)
        {
            throw new InvalidOperationException(Editor.IsTimelineEmpty ? "The timeline is empty." : "No range is marked.");
        }

        FilePath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), $"{Path.GetFileNameWithoutExtension(ProjectLibrary.UniquePath("", Editor.Project.ProjectName))}.mp4");
        string Extension = Path.GetExtension(FilePath).ToLowerInvariant();
        if (!Path.IsPathFullyQualified(FilePath) || !Directory.Exists(Path.GetDirectoryName(FilePath)) || Extension is not (".mp4" or ".mov" or ".webm" or ".mkv") && !FfmpegExportService.AudioExtensions.Contains(Extension))
        {
            throw new ArgumentException("Give a full path in a folder that exists, ending in .mp4, .mov, .webm, .mkv, .mp3, .wav, .flac or .ogg.");
        }

        string Free = FilePath;
        for (int Number = 2; File.Exists(Free); Number++)
        {
            Free = Path.Combine(Path.GetDirectoryName(FilePath)!, $"{Path.GetFileNameWithoutExtension(FilePath)} {Number}{Extension}");
        }

        ExportPreset Chosen = Preset is null ? Editor.SelectedPreset
            : FfmpegExportService.Presets.FirstOrDefault(Item => Item.Name.Equals(Preset, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Presets are {string.Join(", ", FfmpegExportService.Presets.Select(Item => Item.Name))}.");
        Main.QueueExport(RangeOnly ? ProjectService.CropToRange(Editor.Project, Editor.Project.RangeIn!.Value, Editor.Project.RangeOut!.Value) : Editor.Project, Free, Chosen);
        return Free;
    });

    private static void Refuse(string? Problem)
    {
        if (Problem is not null)
        {
            throw new InvalidOperationException(Problem);
        }
    }

    private static void CheckFormat(double Width, double Height, double FramesPerSecond)
    {
        if (Width is not (>= 16 and <= 8192) || Height is not (>= 16 and <= 8192) || FramesPerSecond is not (>= 1 and <= 240))
        {
            throw new ArgumentException("Frame sizes run from 16 to 8192 pixels and frame rates from 1 to 240.");
        }
    }

    private static IReadOnlyDictionary<string, PropertyInfo> Settable(IEnumerable<string> Names, Type Owner) => Names
        .Select(Name => Owner.GetProperty(Name)!)
        .Where(Property => Property.SetMethod?.IsPublic == true
            && (Property.PropertyType.IsEnum || Property.PropertyType == typeof(double) || Property.PropertyType == typeof(int) || Property.PropertyType == typeof(bool) || Property.PropertyType == typeof(string)))
        .ToDictionary(Property => Property.Name, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> Changed(object Item, object Default, IReadOnlyDictionary<string, PropertyInfo> Settings) => Settings.Values
        .Select(Property => (Property.Name, Value: Property.GetValue(Item), Usual: Property.GetValue(Default)))
        .Where(Setting => !Equals(Setting.Value, Setting.Usual))
        .ToDictionary(Setting => Setting.Name, Setting => Convert.ToString(Setting.Value, CultureInfo.InvariantCulture) ?? "");

    private static void Assign(object Item, IReadOnlyDictionary<string, PropertyInfo> Settings, string Name, string Value)
    {
        if (!Settings.TryGetValue(Name, out PropertyInfo? Setting))
        {
            throw new ArgumentException($"There's no setting called {Name}. Use one of: {string.Join(", ", Settings.Keys)}.");
        }

        Type Type = Setting.PropertyType;
        object? Parsed = null;
        string Wanted = "a number";
        if (Type == typeof(string))
        {
            bool IsColor = Setting.Name.Contains("Color", StringComparison.Ordinal);
            Parsed = !IsColor || HexColor.IsMatch(Value) ? Value : null;
            Wanted = "a colour like #FFE14D";
        }
        else if (Type == typeof(bool))
        {
            Parsed = bool.TryParse(Value, out bool On) ? On : null;
            Wanted = "true or false";
        }
        else if (Type.IsEnum)
        {
            Parsed = Enum.GetNames(Type).FirstOrDefault(Choice => Choice.Equals(Value, StringComparison.OrdinalIgnoreCase)) is { } Known ? Enum.Parse(Type, Known) : null;
            Wanted = $"one of {string.Join(", ", Enum.GetNames(Type))}";
        }
        else if (double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double Number) && double.IsFinite(Number))
        {
            Parsed = Type == typeof(int) ? (object)(int)Number : Number;
        }

        Setting.SetValue(Item, Parsed ?? throw new ArgumentException($"{Setting.Name} has to be {Wanted}, not {Value}."));
    }

    private MediaAsset AssetWith(string AssetId) => Editor.Project.Assets.FirstOrDefault(Item => Item.Id.ToString() == AssetId)
        ?? throw new ArgumentException($"There's no media with id {AssetId} in this project.");

    private TimelineClip ClipWith(string ClipId) => Editor.Project.AllClips.FirstOrDefault(Clip => Clip.Id.ToString() == ClipId)
        ?? throw new ArgumentException($"There's no clip with id {ClipId}.");

    public void Edit(string Description, Action<IProjectEditor> Changes)
    {
        if (!Ui.CheckAccess())
        {
            Ui.Invoke(() => Edit(Description, Changes));
            return;
        }

        NeedProject();
        Editor.ApplyEdit(() => Changes(new Session(this)));
        Editor.Status = Description;
    }

    private ProjectSnapshot Snapshot()
    {
        ProjectState Project = Editor.Project;
        return new ProjectSnapshot(
            Project.ProjectName,
            Project.CanvasWidth,
            Project.CanvasHeight,
            Project.FramesPerSecond,
            Project.Duration,
            Editor.PlayheadSeconds,
            Project.RangeIn,
            Project.RangeOut,
            Project.Tracks.Select((Track, Index) => new TrackSnapshot(Index, Track.Name, Track.Kind.ToString(), Track.Locked, Track.Mute,
                Track.Clips.OrderBy(Clip => Clip.Start).Select(Describe).ToList()) { Settings = Changed(Track, DefaultTrack, TrackSettings) }).ToList(),
            Project.Markers.OrderBy(Marker => Marker.Time).Select(Marker => new MarkerSnapshot(Marker.Id.ToString(), Marker.Time, Marker.Name)).ToList(),
            Project.Assets.Select(Describe).ToList())
        {
            Status = Window is { IsEditing: false } ? "No project is open" : Editor.Status,
            SelectedClipIds = Editor.Selection.Select(Clip => Clip.Id.ToString()).ToList()
        };
    }

    private static AssetSnapshot Describe(MediaAsset Asset) => new(Asset.Id.ToString(), Asset.Name, Asset.FilePath, Asset.Kind.ToString(), Asset.Duration, Asset.HasAudio);

    private static ClipSnapshot Describe(TimelineClip Clip) => new(
        Clip.Id.ToString(),
        Clip.Name,
        Clip.Kind.ToString(),
        Clip.AssetId.ToString(),
        Clip.FilePath,
        Clip.Start,
        Clip.InPoint,
        Clip.OutPoint,
        Clip.Text,
        Clip.IsLinked ? Clip.LinkId.ToString() : "",
        Properties.ToDictionary(Pair => Pair.Key, Pair => (double)Pair.Value.GetValue(Clip)!),
        Clip.Keyframes.Select(Key => new KeyframeSnapshot(Key.Time, Key.X, Key.Y)).ToList())
    {
        Duration = Clip.Duration,
        Settings = Changed(Clip, DefaultClip, ClipSettings),
        Animation = Clip.Animation.OrderBy(Key => Key.Property).ThenBy(Key => Key.Time).Select(Key => new PropertyKeySnapshot(Key.Property, Key.Time, Key.Value, Key.Easing.ToString())).ToList(),
        Effects = Clip.Effects.Select(Effect => new EffectSnapshot(Effect.Id.ToString("N"), Effect.Kind.StartsWith("plugin:", StringComparison.Ordinal) ? Effect.Kind[7..] : Effect.Kind, Effect.Enabled,
            Effect.Definition?.Parameters.ToDictionary(Parameter => Parameter.Name, Parameter => Effect.Value(Parameter.Name)) ?? new Dictionary<string, double>())).ToList()
    };

    private sealed class Session(PluginProjectAccess Owner) : IProjectEditor
    {
        private MainViewModel Editor => Owner.Editor;
        private ProjectState Project => Editor.Project;

        public ProjectSnapshot Current => Owner.Snapshot();

        public int AddTrack(string Kind)
        {
            Track Created = Editor.AddTrack(Enum.Parse<TrackKind>(Kind, true));
            return Project.Tracks.IndexOf(Created);
        }

        public string AddClip(ClipRequest Request)
        {
            Track Target = Unlocked(TrackAt(Request.TrackIndex));
            MediaAsset Asset = Owner.AssetWith(Request.AssetId);
            if ((Asset.Kind == MediaKind.Audio) != (Target.Kind == TrackKind.Audio))
            {
                throw new ArgumentException($"{Asset.Name} can't go on {Target.Name}.");
            }

            CheckTiming(Request.Start, Request.InPoint, Request.OutPoint, Asset);
            int Lane = Project.Tracks.Where(Track => Track.Kind == TrackKind.Video).Reverse().ToList().IndexOf(Target);
            if (Request.WithLinkedAudio && Asset.HasAudio && Lane >= 0 && Editor.AudioTracks.ElementAtOrDefault(Lane) is { } SoundTrack)
            {
                Unlocked(SoundTrack);
            }

            return Editor.PlaceClip(Asset, Target, Request.Start, Request.InPoint, Request.OutPoint, Request.WithLinkedAudio).Id.ToString();
        }

        public string AddText(int TrackIndex, double Start, double Duration, string Text)
        {
            Track Target = Unlocked(TrackAt(TrackIndex));
            if (Target.Kind != TrackKind.Video)
            {
                throw new ArgumentException("Text goes on a video track.");
            }

            CheckTiming(Start, 0, Duration, null);
            TimelineClip Clip = new() { Kind = MediaKind.Text, Name = "Text", Text = Text, Start = Start, OutPoint = Duration };
            MainViewModel.PlaceOn(Target, Clip);
            return Clip.Id.ToString();
        }

        public void RemoveClip(string ClipId)
        {
            TimelineClip Clip = ClipWith(ClipId);
            Project.Tracks.First(Track => Track.Clips.Contains(Clip)).Clips.Remove(Clip);
        }

        public void MoveClip(string ClipId, double Start)
        {
            TimelineClip Clip = ClipWith(ClipId);
            CheckTiming(Start, Clip.InPoint, Clip.OutPoint, null);
            Clip.Start = Start;
            MainViewModel.PlaceOn(Project.Tracks.First(Track => Track.Clips.Contains(Clip)), Clip);
        }

        public void TrimClip(string ClipId, double InPoint, double OutPoint)
        {
            TimelineClip Clip = ClipWith(ClipId);
            CheckTiming(Clip.Start, InPoint, OutPoint, Clip.Kind is MediaKind.Video or MediaKind.Audio ? Clip.Asset : null);
            Clip.InPoint = InPoint;
            Clip.OutPoint = OutPoint;
            MainViewModel.PlaceOn(Editor.TrackOf(Clip), Clip);
        }

        public void SetClipProperty(string ClipId, string Property, double Value)
        {
            if (!Properties.TryGetValue(Property, out PropertyInfo? Info))
            {
                throw new ArgumentException($"Clips have no editable property called {Property}. Use one of: {string.Join(", ", Properties.Keys)}.");
            }

            if (!double.IsFinite(Value))
            {
                throw new ArgumentException($"{Property} needs a finite number.");
            }

            Info.SetValue(ClipWith(ClipId), Value);
        }

        public void SetClipText(string ClipId, string Text)
        {
            TimelineClip Clip = ClipWith(ClipId);
            if (Clip.Kind != MediaKind.Text)
            {
                throw new ArgumentException($"{Clip.Name} isn't a text clip.");
            }

            Clip.Text = Text;
        }

        public void AddFocusKeyframe(string ClipId, double SourceTime, double X, double Y)
        {
            TimelineClip Clip = ClipWith(ClipId);
            if (X is < 0 or > 1 || Y is < 0 or > 1)
            {
                throw new ArgumentException("Focus points run from 0 to 1 across the frame.");
            }

            int Index = Clip.Keyframes.TakeWhile(Key => Key.Time < SourceTime).Count();
            Clip.Keyframes.Insert(Index, new FocalKeyframe(SourceTime, X, Y));
        }

        public string AddMarker(double Time, string Name)
        {
            CheckTiming(Time, 0, 0, null);
            TimelineMarker Marker = new() { Time = Time, Name = Name, Color = Config.MarkerColors[Project.Markers.Count % Config.MarkerColors.Count] };
            Project.Markers.Add(Marker);
            return Marker.Id.ToString();
        }

        public void RemoveMarker(string MarkerId)
        {
            Project.Markers.Remove(Project.Markers.FirstOrDefault(Marker => Marker.Id.ToString() == MarkerId)
                ?? throw new ArgumentException($"There's no marker with id {MarkerId}."));
        }

        public void SetRange(double? In, double? Out)
        {
            if (In is { } Start && Out is { } End && End <= Start)
            {
                throw new ArgumentException("The range has to end after it starts.");
            }

            Project.RangeIn = In;
            Project.RangeOut = Out;
        }

        public void SetPlayhead(double Seconds) => Editor.PlayheadSeconds = Math.Max(0, Seconds);

        public void AddKeyframe(string ClipId, string Property, double Time, double Value, string Easing = "Smooth")
        {
            TimelineClip Clip = ClipWith(ClipId);
            if (!TimelineClip.IsScoped(Property) && typeof(TimelineClip).GetProperty(Property)?.PropertyType != typeof(double))
            {
                throw new ArgumentException($"{Property} isn't a setting that can be animated.");
            }

            if (!Enum.TryParse(Easing, true, out KeyEasing Shape))
            {
                throw new ArgumentException($"Easing can be {string.Join(", ", Enum.GetNames<KeyEasing>())}, not {Easing}.");
            }

            CheckTiming(Time, 0, 0, null);
            foreach (PropertyKeyframe Clash in Clip.Animation.Where(Key => Key.Property == Property && Math.Abs(Key.Time - Time) < 1e-6).ToList())
            {
                Clip.Animation.Remove(Clash);
            }

            Clip.Animation.Add(new PropertyKeyframe(Property, Time, Value, Shape));
        }

        public void ClearKeyframes(string ClipId, string Property)
        {
            TimelineClip Clip = ClipWith(ClipId);
            foreach (PropertyKeyframe Key in Clip.Animation.Where(Key => Key.Property == Property).ToList())
            {
                Clip.Animation.Remove(Key);
            }
        }

        public string AddEffect(string ClipId, string EffectId)
        {
            TimelineClip Clip = ClipWith(ClipId);
            string Kind = EffectCatalog.Find(EffectId) is not null ? EffectId : EffectCatalog.Find($"plugin:{EffectId}") is not null ? $"plugin:{EffectId}"
                : throw new ArgumentException($"There's no effect called {EffectId}.");
            ClipEffect Effect = new() { Kind = Kind };
            Clip.Effects.Add(Effect);
            Clip.NotifyLook();
            return Effect.Id.ToString("N");
        }

        public void SetEffectValue(string ClipId, string EffectInstanceId, string Parameter, double Value)
        {
            TimelineClip Clip = ClipWith(ClipId);
            ClipEffect Effect = Clip.Effects.FirstOrDefault(Item => Item.Id.ToString("N") == EffectInstanceId) ?? throw new ArgumentException($"There's no effect {EffectInstanceId} on {Clip.Name}.");
            if (Effect.Definition?.Parameter(Parameter) is null)
            {
                throw new ArgumentException($"{Effect.Definition?.Name ?? Effect.Kind} has no setting called {Parameter}.");
            }

            Clip.Set(Effect.Key(Parameter), Value);
        }

        public void RemoveEffect(string ClipId, string EffectInstanceId)
        {
            TimelineClip Clip = ClipWith(ClipId);
            Clip.Effects.Remove(Clip.Effects.FirstOrDefault(Item => Item.Id.ToString("N") == EffectInstanceId) ?? throw new ArgumentException($"There's no effect {EffectInstanceId} on {Clip.Name}."));
            Clip.NotifyLook();
        }

        public void RemoveTrack(int TrackIndex)
        {
            Track Target = TrackAt(TrackIndex);
            Editor.DeleteTrack(Target);
            if (Project.Tracks.Contains(Target))
            {
                throw new InvalidOperationException(Editor.Status);
            }
        }

        public string SplitClip(string ClipId, double Time)
        {
            TimelineClip Clip = ClipWith(ClipId);
            if (!(Time - Clip.Start > Config.MinimumClipSeconds && Clip.End - Time > Config.MinimumClipSeconds))
            {
                throw new ArgumentException($"{Clip.Name} runs from {Clip.Start:0.###} to {Clip.End:0.###}, so it can't be split at {Time:0.###}.");
            }

            Guid Link = Guid.NewGuid();
            TimelineClip[] Pieces = [Clip, .. Editor.Partners(Clip).Where(Piece => Piece.Start < Time && Piece.End > Time).Select(Unlocked)];
            List<TimelineClip> Rights = Pieces.Select(Piece =>
            {
                TimelineClip Right = MainViewModel.SplitClip(Piece, Time);
                Right.LinkId = Piece.IsLinked ? Link : Guid.Empty;
                Editor.TrackOf(Piece).Clips.Add(Right);
                return Right;
            }).ToList();
            return Rights[0].Id.ToString();
        }

        public void SetClipSetting(string ClipId, string Name, string Value)
        {
            TimelineClip Clip = ClipWith(ClipId);
            bool Retimes = Name.Equals(nameof(TimelineClip.Speed), StringComparison.OrdinalIgnoreCase) || Name.Equals(nameof(TimelineClip.Reverse), StringComparison.OrdinalIgnoreCase);
            foreach (TimelineClip Item in Retimes ? [Clip, .. Editor.Partners(Clip).Select(Unlocked)] : new[] { Clip })
            {
                Assign(Item, ClipSettings, Name, Value);
                if (Retimes)
                {
                    MainViewModel.PlaceOn(Editor.TrackOf(Item), Item);
                }
            }
        }

        public void SetTrackSetting(int TrackIndex, string Name, string Value) => Assign(TrackAt(TrackIndex), TrackSettings, Name, Value);

        public void SetProjectSetting(string Name, string Value)
        {
            Assign(Project, ProjectSettings, Name, Value);
            CheckFormat(Project.CanvasWidth, Project.CanvasHeight, Project.FramesPerSecond);
        }

        private Track TrackAt(int Index) => Index >= 0 && Index < Project.Tracks.Count
            ? Project.Tracks[Index]
            : throw new ArgumentException($"There's no track {Index}. This project has {Project.Tracks.Count}.");

        private TimelineClip ClipWith(string ClipId) => Unlocked(Owner.ClipWith(ClipId));

        private TimelineClip Unlocked(TimelineClip Clip)
        {
            Unlocked(Editor.TrackOf(Clip));
            return Clip;
        }

        private static Track Unlocked(Track Track) => !Track.Locked ? Track : throw new InvalidOperationException($"{Track.Name} is locked, so nothing on it can change.");

        private static void CheckTiming(double Start, double InPoint, double OutPoint, MediaAsset? Asset)
        {
            if (!double.IsFinite(Start) || !double.IsFinite(InPoint) || !double.IsFinite(OutPoint) || Start < 0 || InPoint < 0 || OutPoint < InPoint)
            {
                throw new ArgumentException("Times have to be finite, not negative, and end after they start.");
            }

            if (Asset is { Duration: > 0 } && OutPoint > Asset.Duration + Config.EditPointTolerance)
            {
                throw new ArgumentException($"{Asset.Name} is only {Asset.Duration:0.###} seconds long.");
            }
        }
    }
}
