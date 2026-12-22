using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.PluginSdk;

namespace Sequence.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private static readonly double[] RulerSteps = [0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600];

    private readonly List<string> UndoStack = [];
    private readonly List<string> RedoStack = [];
    private readonly Dictionary<Track, TimelineClip[]> TimelineIndex = [];
    private (double Scale, double Rate, double From, double To) RulerBand;
    private double DurationValue;
    private string? GestureState;
    private bool Applying;
    private ProjectState ProjectValue = new();
    private ICollectionView AssetViewValue;
    private TimelineClip? SelectedClipValue;

    public MainViewModel()
    {
        Animated = new AnimatedValues(this);
        Animated.PropertyChanged += (_, _) => RefreshLookValues();
        AssetViewValue = CreateAssetView();
        RebuildTimelineIndex();
    }

    public ProjectState Project
    {
        get => ProjectValue;
        private set
        {
            ProjectValue = value;
            SelectionSet.Clear();
            Dictionary<Guid, MediaAsset> Assets = value.Assets.ToDictionary(Asset => Asset.Id);
            foreach (TimelineClip Clip in value.EveryClip)
            {
                Clip.Asset = Assets.GetValueOrDefault(Clip.AssetId);
            }

            RebuildTimelineIndex();
            if (!value.Bins.Contains(CurrentBinValue))
            {
                CurrentBinValue = "";
            }

            AssetViewValue = CreateAssetView();
            NotifyBins();
            OnPropertyChanged(nameof(Project));
            OnPropertyChanged(nameof(AssetView));
            OnPropertyChanged(nameof(Timelines));
            OnPropertyChanged(nameof(IsNested));
            NotifyTracksChanged();
            NotifyRangeChanged();
            OnPropertyChanged(nameof(MissingMediaCount));
        }
    }

    public ICollectionView AssetView => AssetViewValue;
    public ObservableCollection<RulerMark> RulerMarks { get; } = [];
    public ObservableCollection<TimelineClip> ActiveTexts { get; } = [];
    public ObservableCollection<IEditorCommand> PluginCommands { get; } = [];
    public ObservableCollection<IProjectExporter> PluginExporters { get; } = [];
    public IReadOnlyList<ExportPreset> ExportPresets => FfmpegExportService.Presets;
    public IReadOnlyList<PlatformPreset> PlatformPresets => Config.PlatformPresets;
    public IReadOnlyList<string> Fonts { get; } = Config.Fonts.Keys.ToList();
    public IReadOnlyList<string> TextColors => Config.TextColors;
    public IReadOnlyList<string> MarkerColors => Config.MarkerColors;
    public IReadOnlyList<TransitionKind> Transitions { get; } = Enum.GetValues<TransitionKind>();
    public IReadOnlyList<CrossfadeCurve> CrossfadeCurves { get; } = Enum.GetValues<CrossfadeCurve>();
    public IReadOnlyList<TextAlignmentMode> TextAlignments { get; } = Enum.GetValues<TextAlignmentMode>();
    public double MaximumFadeSeconds => Config.MaximumFadeSeconds;
    public double MaximumCrossfadeSeconds => Config.MaximumCrossfadeSeconds;
    public double MinimumTextSize => Config.MinimumTextSize;
    public double MaximumTextSize => Config.MaximumTextSize;
    public double MaximumTextOutline => Config.MaximumTextOutline;
    public double MaximumTextPadding => Config.MaximumTextPadding;
    public IEnumerable<Track> AudioTracks => Project.Tracks.Where(Track => Track.Kind == TrackKind.Audio);
    public bool CanUndo => UndoStack.Count > 0;
    public bool CanRedo => RedoStack.Count > 0;

    public string AssetFilter
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                AssetView.Refresh();
            }
        }
    } = "All";

    public string SearchText
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                RefreshBins();
            }
        }
    } = "";

    public MediaAsset? SelectedAsset
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                SourcePlayheadValue = SaidAt(value, SearchText) ?? value?.MarkIn ?? 0;
                OnPropertyChanged(nameof(SourceAsset));
                OnPropertyChanged(nameof(SourceRangeLabel));
                OnPropertyChanged(nameof(ViewerDuration));
                OnPropertyChanged(nameof(ViewerDurationLabel));
                OnPropertyChanged(nameof(ViewerTime));
                OnPropertyChanged(nameof(ViewerTimeLabel));
            }
        }
    }

    public TimelineClip? SelectedClip
    {
        get => SelectedClipValue;
        set => Select(value is null ? [] : [value], value);
    }

    public bool HasSelection => SelectedClip is not null;
    public bool IsVisualSelected => SelectedClip?.IsVisual == true;
    public bool IsAudioSelected => SelectedClip?.Kind == MediaKind.Audio;
    public bool IsTextSelected => SelectedClip?.Kind == MediaKind.Text;
    public bool IsSelectionEditable => SelectedClip is null || CanEdit(SelectedClip);

    public string SelectionKindLabel => SelectedClip?.Kind switch
    {
        MediaKind.Video => "Video clip",
        MediaKind.Image => "Still image",
        MediaKind.Audio => "Audio clip",
        MediaKind.Text => "Text",
        MediaKind.Shape => "Shape",
        MediaKind.Adjustment => "Adjustment layer",
        MediaKind.Null => "Null object",
        _ => "Timeline"
    };

    public bool HasStyleTab => IsTextSelected || IsAudioSelected;

    public string StyleTabLabel => IsAudioSelected ? "Mix" : "Style";

    public string StyleTabHint => IsAudioSelected ? "EQ, cleanup, compressor, limiter and room" : "Outline, fill, spacing, shadow, background and karaoke";

    public string SelectionTabLabel => SelectedClip?.Kind switch
    {
        MediaKind.Video => "Video",
        MediaKind.Image => "Image",
        MediaKind.Audio => "Audio",
        MediaKind.Text => "Text",
        MediaKind.Shape => "Shape",
        _ => "Layer"
    };

    public bool ScrubSound
    {
        get => Engine.EngineSettings.Current.ScrubSound;
        set
        {
            Engine.EngineSettings.Current.ScrubSound = value;
            Engine.EngineSettings.Current.Save();
            OnPropertyChanged();
            Status = value ? "You'll hear the sound while scrubbing" : "Scrubbing is silent";
        }
    }

    public bool Scrubbing
    {
        get;
        set => SetField(ref field, value);
    }

    public double PlayheadSeconds
    {
        get;
        set
        {
            if (SetField(ref field, Math.Max(0, value)))
            {
                OnPropertyChanged(nameof(PlayheadLabel));
                OnPropertyChanged(nameof(PlayheadX));
                OnPropertyChanged(nameof(ViewerTime));
                OnPropertyChanged(nameof(ViewerTimeLabel));
                if (SelectedClip is { Animation.Count: > 0 })
                {
                    Animated.Refresh();
                }

                if (MulticamView)
                {
                    RefreshAngles();
                }
            }
        }
    }

    public string PlayheadLabel => Timecode.Format(PlayheadSeconds, Project.FramesPerSecond);
    public string DurationLabel => Timecode.Format(DurationSeconds, Project.FramesPerSecond);
    public double PlayheadX => PlayheadSeconds * PixelsPerSecond;
    public double TimelineWidth => Math.Max(ViewportWidth, (DurationSeconds + Config.TimelineTailSeconds) * PixelsPerSecond);
    public bool IsTimelineEmpty => !Project.AllClips.Any();
    public double DurationSeconds => DurationValue;
    public double FrameSeconds => 1 / Math.Max(1, Project.FramesPerSecond);
    public bool HasRange => Project.RangeIn is { } Start && Project.RangeOut is { } End && End > Start;
    public double RangeStartX => (Project.RangeIn ?? 0) * PixelsPerSecond;
    public double RangeWidth => Math.Max(0, (Project.RangeOut ?? 0) - (Project.RangeIn ?? 0)) * PixelsPerSecond;
    public string RangeLabel => HasRange ? $"{Timecode.Short(Project.RangeIn!.Value)} – {Timecode.Short(Project.RangeOut!.Value)}" : "No range";
    public int MissingMediaCount => Project.Assets.Count(Asset => Asset.IsMissing);

    public bool IsPlaying
    {
        get;
        set => SetField(ref field, value);
    }

    public double PixelsPerSecond
    {
        get;
        set
        {
            if (SetField(ref field, Math.Clamp(value, Config.MinimumPixelsPerSecond, Config.MaximumPixelsPerSecond)))
            {
                OnPropertyChanged(nameof(PlayheadX));
                OnPropertyChanged(nameof(TimelineWidth));
                OnPropertyChanged(nameof(ZoomLevel));
                UpdateVisible(true);
                OnPropertyChanged(nameof(RangeStartX));
                OnPropertyChanged(nameof(RangeWidth));
            }
        }
    } = Config.DefaultPixelsPerSecond;

    public double ZoomLevel
    {
        get => Math.Log(PixelsPerSecond);
        set => PixelsPerSecond = Math.Exp(value);
    }

    public double MinimumZoomLevel => Math.Log(Config.MinimumPixelsPerSecond);
    public double MaximumZoomLevel => Math.Log(Config.MaximumPixelsPerSecond);

    public double ViewportWidth
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                OnPropertyChanged(nameof(TimelineWidth));
            }
        }
    } = 800;

    public bool SnapEnabled
    {
        get;
        set => SetField(ref field, value);
    } = true;

    public bool ShowMixer
    {
        get;
        set => SetField(ref field, value);
    } = true;

    public string Status
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                CrashReporter.Note(value);
            }
        }
    } = "Ready";

    public double ExportProgress
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                OnPropertyChanged(nameof(IsExporting));
                Estimate(value, System.Diagnostics.Stopwatch.GetTimestamp());
            }
        }
    } = -1;

    public bool IsExporting => ExportProgress >= 0;

    private (double Progress, long Ticks)? ExportSample;
    private double ExportRate;

    public bool ExportPaused
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                ExportSample = ExportSample is { } Last ? (Last.Progress, System.Diagnostics.Stopwatch.GetTimestamp()) : null;
                OnPropertyChanged(nameof(ExportTimeLeft));
            }
        }
    }

    private string TimeLeft = "";

    public string ExportTimeLeft => !IsExporting ? "" : ExportPaused ? "Paused" : TimeLeft;

    internal void Estimate(double Value, long Now)
    {
        if (Value < 0 || ExportSample is not { } Last || Value < Last.Progress)
        {
            ExportSample = Value < 0 ? null : (Value, Now);
            ExportRate = 0;
            TimeLeft = Value < 0 ? "" : "Working out the time left…";
            OnPropertyChanged(nameof(ExportTimeLeft));
            return;
        }

        double Seconds = (Now - Last.Ticks) / (double)System.Diagnostics.Stopwatch.Frequency;
        if (Seconds < 0.25)
        {
            return;
        }

        double Rate = (Value - Last.Progress) / Seconds;
        ExportRate = ExportRate == 0 ? Rate : ExportRate * 0.85 + Rate * 0.15;
        ExportSample = (Value, Now);
        TimeLeft = Value < 0.02 || ExportRate <= 0 ? "Working out the time left…" : $"About {Timecode.Remaining((1 - Value) / ExportRate)} left";
        OnPropertyChanged(nameof(ExportTimeLeft));
    }

    public bool ExportAudioCopy
    {
        get;
        set => SetField(ref field, value);
    }

    public ExportPreset SelectedPreset
    {
        get;
        set => SetField(ref field, value);
    } = FfmpegExportService.Presets[1];

    public TimelineClip? ViewerClip
    {
        get;
        private set
        {
            if (SetField(ref field, value))
            {
                OnPropertyChanged(nameof(IsViewerEmpty));
            }
        }
    }

    public bool IsViewerEmpty => ViewerClip is null && ActiveTexts.Count == 0;

    public Rect ViewerRect
    {
        get;
        private set => SetField(ref field, value);
    }

    public bool IsReframing
    {
        get;
        set => SetField(ref field, value);
    }

    public void LoadProject(ProjectState Loaded)
    {
        Project = Loaded;
        UndoStack.Clear();
        RedoStack.Clear();
        SelectedClip = null;
        SelectedAsset = Project.Assets.FirstOrDefault();
        PlayheadSeconds = 0;
        foreach (MediaAsset Asset in Project.Assets)
        {
            MediaImportService.RestoreCached(Asset);
            _ = MediaImportService.ProbeAsync(Asset);
        }

        NotifyUndoChanged();
        NotifyRangeChanged();
        OnPropertyChanged(nameof(MissingMediaCount));
        Status = $"Opened {Project.ProjectName}";
    }

    public void SetPluginCommands(IEnumerable<IEditorCommand> Commands)
    {
        PluginCommands.Clear();
        foreach (IEditorCommand Command in Commands.OrderBy(Command => Command.Category).ThenBy(Command => Command.DisplayName))
        {
            PluginCommands.Add(Command);
        }
    }

    public void SetPluginExporters(IEnumerable<IProjectExporter> Exporters)
    {
        PluginExporters.Clear();
        foreach (IProjectExporter Exporter in Exporters.OrderBy(Exporter => Exporter.DisplayName))
        {
            PluginExporters.Add(Exporter);
        }
    }

    public async Task ImportAsync(IReadOnlyList<MediaAsset> Assets)
    {
        if (Assets.Count == 0)
        {
            return;
        }

        Checkpoint(() =>
        {
            EnsureBin(CurrentBin);
            foreach (MediaAsset Asset in Assets)
            {
                Asset.Bin = Asset.Bin.Length > 0 ? Asset.Bin : CurrentBin;
                Project.Assets.Add(Asset);
            }
        });
        SelectedAsset = Assets[0];
        Status = Assets.Count == 1 ? $"Importing {Assets[0].Name}…" : $"Importing {Assets.Count} files…";
        await Task.WhenAll(Assets.Select(MediaImportService.ProbeAsync));
        OnPropertyChanged(nameof(MissingMediaCount));
        Status = Assets.Count == 1 ? $"Imported {Assets[0].Name}" : $"Imported {Assets.Count} files";
    }

    public void AppendAsset(MediaAsset Asset)
    {
        Track Target = Asset.Kind == MediaKind.Audio ? AudioTrack(1) : VideoTrack(0);
        List<Track> Lanes = [Target];
        if (Asset.Kind == MediaKind.Video && Asset.HasAudio)
        {
            Lanes.Add(AudioTrack(0));
        }

        double Start = Lanes.SelectMany(Track => Track.Clips).Select(Clip => Clip.End).DefaultIfEmpty(0).Max();
        PlaceAsset(Asset, Target, Start);
    }

    public void AppendRange(MediaAsset Asset, double In, double Out)
    {
        Track Target = VideoTrack(0);
        double Start = Project.Tracks.SelectMany(Track => Track.Clips).Select(Clip => Clip.End).DefaultIfEmpty(0).Max();
        TimelineClip? Placed = null;
        Checkpoint(() => Placed = PlaceClip(Asset, Target, Start, In, Out, true));
        Select([Placed!], Placed);
        Status = $"Added {Asset.Name} from {Timecode.Short(In)} to {Timecode.Short(Out)}";
    }

    public void PlaceAsset(MediaAsset Asset, Track Target, double Start)
    {
        if ((Asset.Kind == MediaKind.Audio) != (Target.Kind == TrackKind.Audio))
        {
            Target = Asset.Kind == MediaKind.Audio ? AudioTrack(0) : VideoTrack(0);
        }

        if (Target.Locked)
        {
            Target = Project.Tracks.FirstOrDefault(Track => Track.Kind == Target.Kind && !Track.Locked) ?? AddTrack(Target.Kind);
        }

        Checkpoint(() =>
        {
            TimelineClip Main = CreateClip(Asset, Asset.Kind, Start);
            Main.Fit = Project.DefaultFit;
            Overwrite(Target, Main);
            if (Asset.Kind == MediaKind.Video && Asset.HasAudio)
            {
                int Lane = VideoTracks.ToList().IndexOf(Target);
                TimelineClip Sound = CreateClip(Asset, MediaKind.Audio, Start);
                Main.LinkId = Sound.LinkId = Guid.NewGuid();
                Overwrite(AudioTrack(Lane), Sound);
            }

            SelectedClip = Main;
        });
        Status = $"Added {Asset.Name} at {Timecode.Short(Start)}";
    }

    public void AddText()
    {
        PlaceGraphic(new TimelineClip
        {
            Kind = MediaKind.Text,
            Name = "Your text",
            OutPoint = Config.DefaultTextSeconds,
            PositionY = Project.IsPortrait ? 0.7 : 0.82
        });
        Status = "Added a text clip at the playhead";
    }

    internal void PlaceGraphic(TimelineClip Clip)
    {
        double Start = PlayheadSeconds;
        double End = Start + Clip.Duration;
        Checkpoint(() =>
        {
            Track? Free = Project.Tracks.FirstOrDefault(Track => Track.Kind == TrackKind.Video && !Track.Locked && !Track.Clips.Any(Other => Other.Start < End && Other.End > Start));
            Free ??= AddTrack(TrackKind.Video);
            Clip.Start = Start;
            Free.Clips.Add(Clip);
            SelectedClip = Clip;
        });
    }

    public Track AddTrack(TrackKind Kind)
    {
        int Count = Project.Tracks.Count(Track => Track.Kind == Kind) + 1;
        Track Created = new() { Kind = Kind, Name = $"{(Kind == TrackKind.Video ? 'V' : 'A')}{Count}" };
        if (Kind == TrackKind.Video)
        {
            Project.Tracks.Insert(0, Created);
        }
        else
        {
            Project.Tracks.Add(Created);
        }

        NotifyTracksChanged();
        return Created;
    }

    public void DeleteTrack(Track Target)
    {
        if (Target.Locked)
        {
            Status = $"Unlock {Target.Name} before deleting it";
            return;
        }

        if (Project.Tracks.Count(Track => Track.Kind == Target.Kind) == 1)
        {
            Status = $"Keep at least one {(Target.Kind == TrackKind.Video ? "video" : "audio")} track";
            return;
        }

        Checkpoint(() =>
        {
            Project.Tracks.Remove(Target);
            if (SelectedClip is not null && Target.Clips.Contains(SelectedClip))
            {
                SelectedClip = null;
            }

            foreach (TimelineClip Orphan in Project.AllClips.Where(Clip => Clip.IsLinked && !Partners(Clip).Any()).ToList())
            {
                Orphan.LinkId = Guid.Empty;
            }

            int Number = 1;
            foreach (Track Track in VideoTracks)
            {
                Track.Name = $"V{Number++}";
            }

            Number = 1;
            foreach (Track Track in AudioTracks)
            {
                Track.Name = $"A{Number++}";
            }

            NotifyTracksChanged();
        });
        Status = Target.Clips.Count == 0 ? $"Deleted track {Target.Name}" : $"Deleted track {Target.Name} and its {Target.Clips.Count} clip{(Target.Clips.Count == 1 ? "" : "s")}";
    }

    public bool Split()
    {
        double Time = PlayheadSeconds;
        List<TimelineClip> Selected = SelectionSet.Where(Clip => Clip.Start < Time && Clip.End > Time).ToList();
        List<TimelineClip> Targets = Selected.Count > 0
            ? Selected
            : Project.Tracks.Select(Track => ClipAt(Track, Time)).OfType<TimelineClip>().ToList();
        if (Selected.Count > 0 && Targets.Any(Clip => !CanEdit(Clip)))
        {
            Status = "Unlock the linked tracks before splitting this clip";
            return false;
        }

        Targets = Targets.Where(CanEdit).Where(Clip => Time - Clip.Start > Config.MinimumClipSeconds && Clip.End - Time > Config.MinimumClipSeconds).ToList();
        if (Targets.Count == 0)
        {
            Status = "Move the playhead over a clip to split it";
            return false;
        }

        Checkpoint(() =>
        {
            Dictionary<Guid, Guid> NewLinks = [];
            List<TimelineClip> Rights = [];
            foreach (TimelineClip Clip in Targets)
            {
                TimelineClip Right = SplitClip(Clip, Time);
                if (Clip.IsLinked)
                {
                    Right.LinkId = NewLinks.TryGetValue(Clip.LinkId, out Guid Link) ? Link : NewLinks[Clip.LinkId] = Guid.NewGuid();
                }

                TrackOf(Clip).Clips.Add(Right);
                Rights.Add(Right);
            }

            if (Selected.Count > 0)
            {
                Select(Rights, Rights.FirstOrDefault(Right => Right.Id != Guid.Empty));
            }
        });
        Status = Targets.Count == 1 ? "Split clip at the playhead" : $"Split {Targets.Count} clips at the playhead";
        return true;
    }

    public bool KeyframesFocused { get; set; }

    public void DeleteSelected(bool Ripple)
    {
        if (KeyframesFocused && SelectedKeyframes.Count > 0)
        {
            DeleteKeyframes();
            return;
        }

        if (SelectionSet.Count == 0)
        {
            return;
        }

        if (SelectionSet.Any(Clip => !CanEdit(Clip)))
        {
            Status = "Unlock the track before deleting this clip";
            return;
        }

        Ripple |= Magnetic;
        List<TimelineClip> Removed = [.. SelectionSet];
        Checkpoint(() =>
        {
            foreach (IGrouping<Track, TimelineClip> Group in Removed.GroupBy(TrackOf).ToList())
            {
                List<(double Start, double End)> Gaps = Group.Select(Clip => (Clip.Start, Clip.End)).OrderBy(Gap => Gap.Start).ToList();
                foreach (TimelineClip Clip in Group)
                {
                    Group.Key.Clips.Remove(Clip);
                }

                if (Ripple)
                {
                    CloseGaps(Group.Key, Gaps);
                }
            }

            Select([], null);
        });
        Status = Removed.Count > 1 ? $"Deleted {Removed.Count} clips{(Ripple ? " and closed the gaps" : "")}" : Ripple ? "Deleted and closed the gap" : "Deleted clip";
    }

    public void Unlink()
    {
        List<TimelineClip> Linked = SelectionSet.Where(Clip => Clip.IsLinked).ToList();
        if (Linked.Count == 0)
        {
            return;
        }

        if (Linked.Any(Clip => !CanEdit(Clip)))
        {
            Status = "Unlock the tracks before unlinking this clip";
            return;
        }

        TimelineClip? Primary = SelectedClip;
        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Linked)
            {
                Clip.LinkId = Guid.Empty;
            }

            SelectedClip = Primary;
        });
        Status = "Unlinked video and audio";
    }

    public void SetFit(FitMode Mode)
    {
        List<TimelineClip> Visuals = SelectionSet.Where(Clip => Clip.IsVisual && CanEdit(Clip)).ToList();
        if (Visuals.Count == 0)
        {
            Status = "Select an unlocked picture clip first";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Visuals)
            {
                Clip.Fit = Mode;
            }
        });
    }

    public void ApplyDefaultTransition() => ApplyTransition(TransitionKind.Dissolve);

    public void ApplyTransition(TransitionKind Kind)
    {
        List<TimelineClip> Visuals = SelectionSet.Where(Clip => Clip.IsVisual && CanEdit(Clip)).ToList();
        if (Visuals.Count == 0)
        {
            Status = "Select an unlocked picture clip first";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Visuals)
            {
                if (Clip.Transition == TransitionKind.None)
                {
                    Clip.TransitionSeconds = Config.DissolveSeconds;
                }

                Clip.Transition = Kind;
            }
        });
        string Name = Kind == TransitionKind.None ? "Removed the transition" : $"Applied {Controls.EnumLabelConverter.Words(Kind).ToLowerInvariant()}";
        Status = Visuals.Count == 1 ? Name : $"{Name} on {Visuals.Count} clips";
    }

    public void ApplyDefaultAudioCrossfade()
    {
        List<TimelineClip> Sounds = SelectionSet.Where(Clip => Clip.Kind == MediaKind.Audio && CanEdit(Clip)).ToList();
        if (Sounds.Count == 0)
        {
            Status = "Select an unlocked audio clip first";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Sounds)
            {
                Clip.CrossfadeSeconds = Math.Min(Config.DissolveSeconds, Clip.Duration);
                Clip.CrossfadeCurve = CrossfadeCurve.EqualPower;
            }
        });
        Status = "Applied an equal-power crossfade";
    }

    public void ApplyFormat(PlatformPreset Preset, FitMode? Mode)
    {
        Checkpoint(() =>
        {
            Project.CanvasWidth = Preset.Width;
            Project.CanvasHeight = Preset.Height;
            Project.VideoBitrateKbps = Preset.VideoBitrateKbps;
            Project.AudioBitrateKbps = Preset.AudioBitrateKbps;
            if (Mode is not null)
            {
                Project.DefaultFit = Mode.Value;
                foreach (TimelineClip Clip in Project.AllClips.Where(Clip => Clip.IsVisual))
                {
                    Clip.Fit = Mode.Value;
                }
            }
        });
        Status = $"Timeline is now {Preset.Name}, {Project.AspectRatio}";
    }

    public double SourceTimeAtPlayhead(TimelineClip Clip)
    {
        return Clip.SourceTimeAt(Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration));
    }

    public void MoveFocal(TimelineClip Clip, double X, double Y)
    {
        X = Math.Clamp(X, 0, 1);
        Y = Math.Clamp(Y, 0, 1);
        if (Clip.Keyframes.Count == 0)
        {
            Clip.FocalX = X;
            Clip.FocalY = Y;
            return;
        }

        double Time = SourceTimeAtPlayhead(Clip);
        int Existing = KeyframeIndexAt(Clip, Time);
        FocalKeyframe Key = new(Time, X, Y);
        if (Existing >= 0)
        {
            Clip.Keyframes[Existing] = Key with { Time = Clip.Keyframes[Existing].Time };
            return;
        }

        int Insert = Clip.Keyframes.TakeWhile(Other => Other.Time < Time).Count();
        Clip.Keyframes.Insert(Insert, Key);
    }

    public void AddKeyframe()
    {
        if (SelectedClip is not { IsVisual: true } Clip)
        {
            return;
        }

        (double X, double Y) = Reframe.FocalAt(Clip, SourceTimeAtPlayhead(Clip));
        Checkpoint(() =>
        {
            if (Clip.Keyframes.Count == 0)
            {
                Clip.Keyframes.Add(new FocalKeyframe(SourceTimeAtPlayhead(Clip), X, Y));
            }
            else
            {
                MoveFocal(Clip, X, Y);
            }
        });
        Status = "Keyframe set. Move the playhead and drag in the viewer to animate the frame.";
    }

    public void RemoveKeyframe()
    {
        if (SelectedClip is not { } Clip)
        {
            return;
        }

        int Index = KeyframeIndexAt(Clip, SourceTimeAtPlayhead(Clip));
        if (Index < 0)
        {
            Status = "No keyframe under the playhead";
            return;
        }

        Checkpoint(() =>
        {
            FocalKeyframe Removed = Clip.Keyframes[Index];
            Clip.Keyframes.RemoveAt(Index);
            if (Clip.Keyframes.Count == 0)
            {
                Clip.FocalX = Removed.X;
                Clip.FocalY = Removed.Y;
            }
        });
    }

    public void ClearKeyframes()
    {
        if (SelectedClip is not { } Clip || Clip.Keyframes.Count == 0)
        {
            return;
        }

        (double X, double Y) = Reframe.FocalAt(Clip, SourceTimeAtPlayhead(Clip));
        Checkpoint(() =>
        {
            Clip.Keyframes.Clear();
            Clip.FocalX = X;
            Clip.FocalY = Y;
        });
    }

    public void JumpToKeyframe(int Direction)
    {
        if (SelectedClip is not { } Clip)
        {
            return;
        }

        double Now = PlayheadSeconds;
        List<double> Times = Clip.Keyframes.Select(Key => Clip.Start + Key.Time - Clip.InPoint).Concat(Clip.Animation.Select(Key => Clip.Start + Key.Time)).Order().ToList();
        double? Target = Direction > 0
            ? Times.Where(Time => Time > Now + 0.001).Cast<double?>().FirstOrDefault()
            : Times.Where(Time => Time < Now - 0.001).Cast<double?>().LastOrDefault();
        if (Target is not null)
        {
            PlayheadSeconds = Target.Value;
        }
        else
        {
            Status = Times.Count == 0 ? $"{Clip.Name} has no keyframes" : Direction > 0 ? "No more keyframes after the playhead" : "No more keyframes before the playhead";
        }
    }

    public void ResetFocal()
    {
        if (SelectedClip is not { } Clip)
        {
            return;
        }

        Checkpoint(() =>
        {
            Clip.Keyframes.Clear();
            Clip.FocalX = 0.5;
            Clip.FocalY = 0.5;
            Clip.Zoom = 1;
        });
    }

    private IEnumerable<double> KeyTimes(IReadOnlyCollection<TimelineClip> Ignore, IReadOnlySet<PropertyKeyframe>? Held)
    {
        foreach (TimelineClip Clip in Project.AllClips.Where(Clip => Clip.Keyframes.Count + Clip.Animation.Count > 0 && !Ignore.Contains(Clip)))
        {
            IEnumerable<IEnumerable<double>> Rows = Clip.Animation
                .Where(Key => Clip != SelectedClip || Held?.Contains(Key) != true)
                .GroupBy(Key => Key.Property, Key => Key.Time)
                .Append(Clip.Keyframes.Select(Key => Key.Time - Clip.InPoint));
            foreach (double[] Times in Rows.Select(Row => Row.Order().ToArray()))
            {
                for (int Index = 0; Index < Times.Length; Index++)
                {
                    // Stabilize keys every frame, which would pull harder than the cuts around them.
                    bool EveryFrame = Enumerable.Range(Index - 2, 3).Any(First => First >= 0 && First + 2 < Times.Length && Times[First + 2] - Times[First] < FrameSeconds * 2.5);
                    if (!EveryFrame && Times[Index] >= 0 && Times[Index] <= Clip.Duration)
                    {
                        yield return Clip.Start + Times[Index];
                    }
                }
            }
        }
    }

    public double Snap(double Seconds, IReadOnlyCollection<TimelineClip> Ignore, Track? Lane = null, bool Playhead = true, IReadOnlySet<PropertyKeyframe>? Held = null)
    {
        if (!SnapEnabled)
        {
            return Seconds;
        }

        double Pull = Config.NeighbourSnapPixels / Config.SnapPixels;
        HashSet<TimelineClip> Near = Lane is null ? [] : [.. Lane.Clips];
        IEnumerable<(double Time, double Weight)> Targets = Project.AllClips
            .Where(Clip => !Ignore.Contains(Clip))
            .SelectMany(Clip => Near.Contains(Clip) ? new[] { (Clip.Start, Pull), (Clip.End, Pull) } : new[] { (Clip.Start, 1.0), (Clip.End, 1.0) })
            .Concat(Project.Markers.Select(Marker => (Marker.Time, 1.0)))
            .Concat(BeatTimes(Ignore).Select(Time => (Time, 1.0)))
            .Concat(KeyTimes(Ignore, Held).Select(Time => (Time, 1.0)))
            .Concat(new[] { Project.RangeIn, Project.RangeOut }.OfType<double>().Select(Time => (Time, 1.0)))
            .Append((0, Pull))
            .Append((Playhead ? PlayheadSeconds : 0, 1.0));
        double Best = Seconds;
        double BestDistance = Config.SnapPixels / PixelsPerSecond;
        foreach ((double Time, double Weight) in Targets)
        {
            double Distance = Math.Abs(Time - Seconds) / Weight;
            if (Distance < BestDistance)
            {
                (Best, BestDistance) = (Time, Distance);
            }
        }

        return Best;
    }

    internal double Stop(TimelineClip Clip, double Edge, bool Head)
    {
        if (!SnapEnabled)
        {
            return Edge;
        }

        double Reach = Config.NeighbourSnapPixels / PixelsPerSecond;
        List<TimelineClip> Others = TrackOf(Clip).Clips.Where(Other => Other != Clip).ToList();
        return Head
            ? Others.Where(Other => Other.End <= Clip.End - Config.EditPointTolerance && Other.End > Edge && Other.End - Edge <= Reach).Select(Other => (double?)Other.End).Max() ?? Edge
            : Others.Where(Other => Other.Start >= Clip.Start + Config.EditPointTolerance && Other.Start < Edge && Edge - Other.Start <= Reach).Select(Other => (double?)Other.Start).Min() ?? Edge;
    }

    internal double Abut(IReadOnlyCollection<TimelineClip> Moving)
    {
        double Reach = Config.NeighbourSnapPixels / PixelsPerSecond;
        foreach (TimelineClip Clip in Moving)
        {
            foreach (TimelineClip Other in TrackOf(Clip).Clips.Where(Other => !Moving.Contains(Other)))
            {
                double Overlap = Math.Min(Clip.End, Other.End) - Math.Max(Clip.Start, Other.Start);
                if (Overlap > Config.EditPointTolerance && Overlap <= Math.Min(Reach, Clip.Duration / 2))
                {
                    return Clip.Start + Clip.Duration / 2 < Other.Start + Other.Duration / 2 ? Other.Start - Clip.End : Other.End - Clip.Start;
                }
            }
        }

        return 0;
    }

    public void ResolveOverlaps(TimelineClip Clip)
    {
        if (!CanEdit(Clip))
        {
            return;
        }

        Overwrite(TrackOf(Clip), Clip);
    }

    public void MoveToTrack(TimelineClip Clip, Track Target)
    {
        Track Owner = TrackOf(Clip);
        if (Owner == Target || Owner.Kind != Target.Kind || Owner.Locked || Target.Locked)
        {
            return;
        }

        Owner.Clips.Remove(Clip);
        Target.Clips.Add(Clip);
    }

    public IEnumerable<TimelineClip> Partners(TimelineClip Clip)
    {
        return Clip.IsLinked ? Project.AllClips.Where(Other => Other != Clip && Other.LinkId == Clip.LinkId).ToList() : [];
    }

    public Track TrackOf(TimelineClip Clip) => Project.Tracks.First(Track => Track.Clips.Contains(Clip));

    public TimelineClip? ClipAt(Track Track, double Seconds)
    {
        if (!TimelineIndex.TryGetValue(Track, out TimelineClip[]? Clips) || Clips.Length == 0)
        {
            return null;
        }

        int Low = 0;
        int High = Clips.Length - 1;
        while (Low <= High)
        {
            int Middle = Low + (High - Low) / 2;
            if (Clips[Middle].Start <= Seconds)
            {
                Low = Middle + 1;
            }
            else
            {
                High = Middle - 1;
            }
        }

        TimelineClip? Result = High >= 0 ? Clips[High] : null;
        return Result is not null && Seconds < Result.End ? Result : null;
    }

    public TimelineClip? NextClipAfter(Track Track, double Seconds)
    {
        return TimelineIndex.TryGetValue(Track, out TimelineClip[]? Clips) ? Clips.FirstOrDefault(Clip => Clip.Start > Seconds) : null;
    }

    private static bool Matches(TimelineClip Clip, string Query) =>
        Clip.Name.Contains(Query, StringComparison.CurrentCultureIgnoreCase) || Clip.Kind == MediaKind.Text && Clip.Text.Contains(Query, StringComparison.CurrentCultureIgnoreCase);

    public bool FindNext(string Query)
    {
        Query = Query.Trim();
        if (Query.Length == 0)
        {
            return false;
        }

        var Hits = Project.AllClips
            .Where(Clip => Matches(Clip, Query))
            .Select(Clip => (Time: Clip.Start, Clip: (TimelineClip?)Clip, Label: Clip.Kind == MediaKind.Text ? $"text “{Clip.Text.ReplaceLineEndings(" ")}”" : Clip.Name))
            .Concat(Project.Markers
                .Where(Marker => Marker.Name.Contains(Query, StringComparison.CurrentCultureIgnoreCase))
                .Select(Marker => (Time: Marker.Time, Clip: (TimelineClip?)null, Label: $"marker {Marker.Name}")))
            .DistinctBy(Hit => (Hit.Time, Hit.Label))
            .OrderBy(Hit => Hit.Time)
            .ToList();
        if (Hits.Count == 0)
        {
            if (Project.Sequences.FirstOrDefault(Other => Other.Tracks.SelectMany(Track => Track.Clips).Any(Clip => Matches(Clip, Query))) is { } Elsewhere)
            {
                OpenSequence(Elsewhere.Id);
                return FindNext(Query);
            }

            Status = $"Nothing on any timeline matches “{Query}”";
            return false;
        }

        int Index = Hits.FindIndex(Hit => Hit.Time > PlayheadSeconds + FrameSeconds / 2);
        Index = Index < 0 ? 0 : Index;
        PlayheadSeconds = Hits[Index].Time;
        if (Hits[Index].Clip is { } Found)
        {
            SelectedClip = Found;
        }

        Status = $"{Index + 1} of {Hits.Count}: {Hits[Index].Label} at {Timecode.Short(Hits[Index].Time)}";
        return true;
    }

    public bool CanEdit(TimelineClip Clip) => !TrackOf(Clip).Locked;

    public void NotifyTrackLockChanged()
    {
        OnPropertyChanged(nameof(IsSelectionEditable));
    }

    public void DuplicateSelected()
    {
        if (SelectionSet.Count == 0)
        {
            return;
        }

        List<TimelineClip> Originals = [.. SelectionSet];
        if (Originals.Any(Clip => !CanEdit(Clip)))
        {
            Status = "Unlock the tracks before duplicating this clip";
            return;
        }

        double OriginalStart = Originals.Min(Clip => Clip.Start);
        double Span = Originals.Max(Clip => Clip.End) - OriginalStart;
        double Destination = Originals.Max(Clip => Clip.End);
        while (true)
        {
            List<TimelineClip> Overlaps = Originals
                .Select(TrackOf)
                .Distinct()
                .SelectMany(Track => Track.Clips)
                .Where(Clip => !Originals.Contains(Clip) && Clip.Start < Destination + Span && Clip.End > Destination)
                .ToList();
            if (Overlaps.Count == 0)
            {
                break;
            }

            Destination = Overlaps.Max(Clip => Clip.End);
        }

        double Shift = Destination - OriginalStart;
        TimelineClip? Primary = SelectedClip;
        Checkpoint(() =>
        {
            Dictionary<Guid, Guid> Links = [];
            List<TimelineClip> Copies = [];
            TimelineClip? PrimaryCopy = null;
            foreach (TimelineClip Original in Originals)
            {
                TimelineClip Copy = Original.Clone();
                Copy.Start += Shift;
                Copy.LinkId = Original.IsLinked ? Links.TryGetValue(Original.LinkId, out Guid Link) ? Link : Links[Original.LinkId] = Guid.NewGuid() : Guid.Empty;
                Overwrite(TrackOf(Original), Copy);
                Copies.Add(Copy);
                PrimaryCopy = Original == Primary ? Copy : PrimaryCopy;
            }

            Select(Copies, PrimaryCopy);
        });
        Status = Originals.Count > 1 ? $"Duplicated {Originals.Count} clips" : "Duplicated clip";
    }

    public void AddMarker()
    {
        TimelineMarker? Existing = MarkerAtPlayhead();
        if (Existing is not null)
        {
            Status = $"Marker: {Existing.Name}";
            return;
        }

        int Number = Project.Markers.Count + 1;
        TimelineMarker Marker = new()
        {
            Time = PlayheadSeconds,
            Name = $"Marker {Number}",
            Color = Config.MarkerColors[(Number - 1) % Config.MarkerColors.Count]
        };
        Checkpoint(() => Project.Markers.Add(Marker));
        Status = $"Added {Marker.Name} at {Timecode.Short(Marker.Time)}";
    }

    public void DeleteMarker()
    {
        TimelineMarker? Marker = MarkerAtPlayhead();
        if (Marker is null)
        {
            Status = "Move the playhead onto a marker to remove it";
            return;
        }

        Checkpoint(() => Project.Markers.Remove(Marker));
        Status = $"Removed {Marker.Name}";
    }

    public void JumpToMarker(int Direction)
    {
        IEnumerable<double> Times = Project.Markers.Select(Marker => Marker.Time).Order();
        double? Target = Direction > 0
            ? Times.Where(Time => Time > PlayheadSeconds + FrameSeconds / 2).Cast<double?>().FirstOrDefault()
            : Times.Where(Time => Time < PlayheadSeconds - FrameSeconds / 2).Cast<double?>().LastOrDefault();
        if (Target is not null)
        {
            PlayheadSeconds = Target.Value;
        }
        else
        {
            Status = Project.Markers.Count == 0 ? "No markers yet. Add marker puts one at the playhead." : Direction > 0 ? "No more markers after the playhead" : "No more markers before the playhead";
        }
    }

    public void SetRangeIn()
    {
        Checkpoint(() =>
        {
            Project.RangeIn = PlayheadSeconds;
            if (Project.RangeOut is { } Out && Out <= PlayheadSeconds)
            {
                Project.RangeOut = null;
            }
        });
        NotifyRangeChanged();
        Status = $"Range starts at {PlayheadLabel}";
    }

    public void SetRangeOut()
    {
        Checkpoint(() =>
        {
            Project.RangeOut = PlayheadSeconds;
            if (Project.RangeIn is { } Start && Start >= PlayheadSeconds)
            {
                Project.RangeIn = null;
            }
        });
        NotifyRangeChanged();
        Status = $"Range ends at {PlayheadLabel}";
    }

    public void ClearRange()
    {
        if (Project.RangeIn is null && Project.RangeOut is null)
        {
            return;
        }

        Checkpoint(() =>
        {
            Project.RangeIn = null;
            Project.RangeOut = null;
        });
        NotifyRangeChanged();
        Status = "Cleared the timeline range";
    }

    public async Task RelinkSelectedAssetAsync(string FilePath)
    {
        if (SelectedAsset is not { } Asset)
        {
            return;
        }

        Checkpoint(() =>
        {
            Asset.FilePath = FilePath;
            Asset.Name = Path.GetFileName(FilePath);
            foreach (TimelineClip Clip in Project.EveryClip.Where(Clip => Clip.AssetId == Asset.Id))
            {
                Clip.FilePath = FilePath;
                Clip.Name = Asset.Name;
            }
        });
        await MediaImportService.ProbeAsync(Asset);
        OnPropertyChanged(nameof(MissingMediaCount));
        Status = $"Relinked {Asset.Name}";
    }

    public void RemoveUnusedMedia()
    {
        HashSet<Guid> Used = Project.EveryClip.Select(Clip => Clip.AssetId).ToHashSet();
        List<MediaAsset> Unused = Project.Assets.Where(Asset => !Used.Contains(Asset.Id)).ToList();
        if (Unused.Count == 0)
        {
            Status = "Every media item is used on the timeline";
            return;
        }

        Checkpoint(() =>
        {
            foreach (MediaAsset Asset in Unused)
            {
                Project.Assets.Remove(Asset);
            }

            SelectedAsset = Project.Assets.FirstOrDefault();
        });
        AssetView.Refresh();
        OnPropertyChanged(nameof(MissingMediaCount));
        Status = $"Removed {Unused.Count} unused media item{(Unused.Count == 1 ? "" : "s")}";
    }

    public void ZoomToFit()
    {
        PixelsPerSecond = ViewportWidth * 0.95 / Math.Max(1, DurationSeconds);
    }

    public void UpdateRuler(double Offset, double Width)
    {
        (ViewOffset, ViewWidth) = (Offset, Width);
        UpdateVisible(false);
        double Step = RulerSteps.FirstOrDefault(Candidate => Candidate * PixelsPerSecond >= 110, RulerSteps[^1]);
        double Start = Offset / PixelsPerSecond;
        double End = (Offset + Width) / PixelsPerSecond;
        if (RulerBand.Scale == PixelsPerSecond && RulerBand.Rate == Project.FramesPerSecond && Start >= RulerBand.From && End <= RulerBand.To)
        {
            return;
        }

        double Minor = Step / 5;
        double First = Math.Max(0, Math.Floor((2 * Start - End) / Minor) * Minor);
        double Last = 2 * End - Start;
        RulerBand = (PixelsPerSecond, Project.FramesPerSecond, First, Last);
        RulerMarks.Clear();
        for (double Time = First; Time <= Last + Minor; Time += Minor)
        {
            bool Major = Math.Abs(Time / Step - Math.Round(Time / Step)) < 0.001;
            RulerMarks.Add(new RulerMark(Time * PixelsPerSecond, Major, Major ? Timecode.Format(Time, Project.FramesPerSecond) : ""));
        }
    }

    public void UpdateViewer()
    {
        double Time = PlayheadSeconds;
        TimelineClip? Visual = null;
        List<TimelineClip> Texts = [];
        foreach (Track Track in VideoTracks.Where(Track => !Track.Mute))
        {
            if (ClipAt(Track, Time) is not { } Clip)
            {
                continue;
            }

            if (Clip.Kind == MediaKind.Text)
            {
                Texts.Add(Clip);
            }
            else
            {
                Visual = Clip;
            }
        }

        ViewerClip = Visual;
        if (Visual is not null)
        {
            Rect Layout = Reframe.Layout(Visual, Project.CanvasWidth, Project.CanvasHeight, SourceTimeAtPlayhead(Visual));
            double TransitionProgress = Math.Clamp((Time - Visual.Start) / Visual.TransitionSeconds, 0, 1);
            if (Visual.Transition == TransitionKind.SlideLeft)
            {
                Layout.X += (1 - TransitionProgress) * Project.CanvasWidth;
            }
            else if (Visual.Transition == TransitionKind.SlideRight)
            {
                Layout.X -= (1 - TransitionProgress) * (Layout.X + Layout.Width);
            }

            ViewerRect = Layout;
        }

        if (!IsPlaying && !ActiveTexts.SequenceEqual(Texts))
        {
            ActiveTexts.Clear();
            foreach (TimelineClip Text in Texts)
            {
                ActiveTexts.Add(Text);
            }

            OnPropertyChanged(nameof(IsViewerEmpty));
        }
    }

    public void Checkpoint(Action Edit)
    {
        BeginGesture();
        Edit();
        EndGesture();
    }

    public void BeginGesture()
    {
        GestureState ??= ProjectService.Snapshot(Project);
    }

    public void EndGesture()
    {
        if (GestureState is null || Applying)
        {
            return;
        }

        string Before = GestureState;
        GestureState = null;
        if (Before == ProjectService.Snapshot(Project))
        {
            return;
        }

        NotifyTimelineChanged();
        UndoStack.Add(Before);
        if (UndoStack.Count > Config.UndoLimit)
        {
            UndoStack.RemoveAt(0);
        }

        RedoStack.Clear();
        NotifyUndoChanged();
    }

    public void Undo() => Travel(UndoStack, RedoStack, "Undid last edit");

    public void Redo() => Travel(RedoStack, UndoStack, "Redid edit");

    public int TimelineVersion { get; private set; }

    public void NotifyTimelineChanged()
    {
        TimelineVersion++;
        OnPropertyChanged(nameof(TimelineVersion));
        RebuildTimelineIndex();
        OnPropertyChanged(nameof(TimelineWidth));
        OnPropertyChanged(nameof(DurationLabel));
        OnPropertyChanged(nameof(IsTimelineEmpty));
        OnPropertyChanged(nameof(RangeStartX));
        OnPropertyChanged(nameof(RangeWidth));
    }

    private double ViewOffset;
    private double ViewWidth = 2000;
    private (double From, double To) VisibleBand = (1, 0);

    public double VisibleFrom { get; private set; }

    public double VisibleTo { get; private set; } = 60;

    public void UpdateVisible(bool Force)
    {
        double Start = ViewOffset / PixelsPerSecond;
        double End = (ViewOffset + Math.Max(ViewWidth, 200)) / PixelsPerSecond;
        if (!Force && Start >= VisibleBand.From && End <= VisibleBand.To)
        {
            return;
        }

        double Margin = (End - Start) * 0.15;
        VisibleBand = (Math.Max(0, Start - Margin), End + Margin);
        if (VisibleFrom != VisibleBand.From || VisibleTo != VisibleBand.To)
        {
            (VisibleFrom, VisibleTo) = VisibleBand;
            OnPropertyChanged(nameof(VisibleFrom));
            OnPropertyChanged(nameof(VisibleTo));
        }
    }

    private void RebuildTimelineIndex()
    {
        TimelineIndex.Clear();
        DurationValue = 0;
        foreach (Track Track in Project.Tracks)
        {
            TrackOrder Order = Track.Order();
            TimelineIndex[Track] = Order.Clips;
            if (Order.Reach.Length > 0)
            {
                DurationValue = Math.Max(DurationValue, Order.Reach[^1]);
            }
        }
        OnPropertyChanged(nameof(DurationSeconds));
        UpdateVisible(true);
        OnPropertyChanged(nameof(ViewerDuration));
        OnPropertyChanged(nameof(ViewerDurationLabel));
    }

    private void Travel(List<string> From, List<string> To, string Message)
    {
        EndGesture();
        if (From.Count == 0)
        {
            return;
        }

        To.Add(ProjectService.Snapshot(Project));
        string State = From[^1];
        From.RemoveAt(From.Count - 1);

        Restore(State);
        NotifyUndoChanged();
        Status = Message;
    }

    internal void ApplyEdit(Action Edit)
    {
        string Before = ProjectService.Snapshot(Project);
        BeginGesture();
        Applying = true;
        try
        {
            Edit();
        }
        catch
        {
            GestureState = null;
            Restore(Before);
            throw;
        }
        finally
        {
            Applying = false;
        }

        EndGesture();
    }

    internal TimelineClip PlaceClip(MediaAsset Asset, Track Target, double Start, double InPoint, double OutPoint, bool WithLinkedAudio, Track? SoundTarget = null, double Speed = 1)
    {
        TimelineClip Main = CreateClip(Asset, Asset.Kind, Start);
        Main.InPoint = InPoint;
        Main.OutPoint = OutPoint;
        Main.Speed = Speed;
        Main.Fit = Project.DefaultFit;
        Overwrite(Target, Main);
        if (WithLinkedAudio && Asset.Kind == MediaKind.Video && Asset.HasAudio && Target.Kind == TrackKind.Video)
        {
            TimelineClip Sound = CreateClip(Asset, MediaKind.Audio, Start);
            Sound.InPoint = InPoint;
            Sound.OutPoint = OutPoint;
            Sound.Speed = Speed;
            Main.LinkId = Sound.LinkId = Guid.NewGuid();
            Overwrite(SoundTarget ?? AudioTrack(VideoTracks.ToList().IndexOf(Target)), Sound);
        }

        return Main;
    }

    internal static void PlaceOn(Track Target, TimelineClip Clip) => Overwrite(Target, Clip);

    private void Restore(string State)
    {
        Guid? Selected = SelectedClip?.Id;
        Dictionary<Guid, MediaAsset> Previous = Project.Assets.ToDictionary(Asset => Asset.Id);
        ProjectState Restored = Prepared.Remove(State, out Task<ProjectState>? Ready) ? Ready.GetAwaiter().GetResult() : ProjectService.Deserialize(State);
        if (RestoreInPlace(Restored))
        {
            SelectedClip = Project.AllClips.FirstOrDefault(Clip => Clip.Id == Selected);
            return;
        }

        foreach (MediaAsset Asset in Restored.Assets)
        {
            if (Previous.TryGetValue(Asset.Id, out MediaAsset? Known))
            {
                Asset.Peaks = Known.Peaks;
                Asset.ThumbnailPath = Known.ThumbnailPath;
            }
        }

        Project = Restored;
        SelectedClip = Restored.AllClips.FirstOrDefault(Clip => Clip.Id == Selected);
    }

    private bool RestoreInPlace(ProjectState Restored)
    {
        ProjectState Live = Project;
        if (Restored.Tracks.Count != Live.Tracks.Count
            || Restored.Tracks.Where((Track, Index) => Track.Kind != Live.Tracks[Index].Kind).Any()
            || !Restored.Assets.Select(Asset => Asset.Id).SequenceEqual(Live.Assets.Select(Asset => Asset.Id)))
        {
            return false;
        }

        Dictionary<Guid, MediaAsset> Assets = Live.Assets.ToDictionary(Asset => Asset.Id);
        foreach (MediaAsset Asset in Restored.Assets)
        {
            Assets[Asset.Id].Beats = Asset.Beats;
        }

        foreach (TimelineClip Clip in Restored.EveryClip)
        {
            Clip.Asset = Assets.GetValueOrDefault(Clip.AssetId);
        }

        SelectionSet.Clear();
        CopyInto(Restored, Live, nameof(ProjectState.Assets), nameof(ProjectState.Tracks));
        for (int Index = 0; Index < Live.Tracks.Count; Index++)
        {
            CopyInto(Restored.Tracks[Index], Live.Tracks[Index]);
        }

        RebuildTimelineIndex();
        NotifyTimelineChanged();
        NotifyTracksChanged();
        NotifyRangeChanged();
        OnPropertyChanged(nameof(Timelines));
        OnPropertyChanged(nameof(IsNested));
        return true;
    }

    private static void CopyInto(object From, object To, params string[] Skipped)
    {
        foreach (System.Reflection.PropertyInfo Property in From.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!Property.CanRead || !Property.CanWrite || Property.GetIndexParameters().Length > 0 || Skipped.Contains(Property.Name)
                || Property.IsDefined(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), true))
            {
                continue;
            }

            object? Value = Property.GetValue(From);
            if (Property.PropertyType.IsGenericType && Property.PropertyType.GetGenericTypeDefinition() == typeof(ObservableCollection<>)
                && Property.GetValue(To) is System.Collections.IList Target && Value is System.Collections.IList Items)
            {
                Target.Clear();
                foreach (object? Item in Items)
                {
                    Target.Add(Item);
                }
            }
            else
            {
                Property.SetValue(To, Value);
            }
        }
    }

    private IEnumerable<Track> VideoTracks => Project.Tracks.Where(Track => Track.Kind == TrackKind.Video).Reverse();

    private Track VideoTrack(int Lane) => VideoTracks.ElementAtOrDefault(Lane) ?? AddTrack(TrackKind.Video);

    private Track AudioTrack(int Lane) => AudioTracks.ElementAtOrDefault(Lane) ?? AddTrack(TrackKind.Audio);

    private static TimelineClip CreateClip(MediaAsset Asset, MediaKind Kind, double Start)
    {
        return new TimelineClip
        {
            AssetId = Asset.Id,
            Asset = Asset,
            Name = Asset.Name,
            FilePath = Asset.FilePath,
            Kind = Kind,
            Start = Start,
            InPoint = Asset.IsSubclip ? Asset.MarkIn ?? 0 : 0,
            OutPoint = Asset.IsSubclip ? Asset.MarkOut ?? Asset.Duration : Asset.Duration
        };
    }

    private static void Overwrite(Track Track, TimelineClip Clip)
    {
        foreach (TimelineClip Other in Track.Clips.Where(Other => Other != Clip && Other.Start < Clip.End && Other.End > Clip.Start).ToList())
        {
            if (Other.Start >= Clip.Start && Other.End <= Clip.End)
            {
                Track.Clips.Remove(Other);
            }
            else if (Other.Start < Clip.Start && Other.End > Clip.End)
            {
                TimelineClip Right = SplitClip(Other, Clip.End);
                Right.LinkId = Guid.Empty;
                Other.TrimTail(Other.End - Clip.Start);
                Track.Clips.Add(Right);
            }
            else if (Other.Start < Clip.Start)
            {
                Other.TrimTail(Other.End - Clip.Start);
            }
            else
            {
                double Cut = Clip.End - Other.Start;
                Other.TrimHead(Cut);
                Other.Start = Clip.End;
            }
        }

        if (!Track.Clips.Contains(Clip))
        {
            Track.Clips.Add(Clip);
        }
    }

    private int KeyframeIndexAt(TimelineClip Clip, double Time)
    {
        double Tolerance = FrameSeconds * 0.75;
        for (int Index = 0; Index < Clip.Keyframes.Count; Index++)
        {
            if (Math.Abs(Clip.Keyframes[Index].Time - Time) <= Tolerance)
            {
                return Index;
            }
        }

        return -1;
    }

    private ICollectionView CreateAssetView()
    {
        ICollectionView View = CollectionViewSource.GetDefaultView(Project.Assets);
        using (View.DeferRefresh())
        {
            View.Filter = Item => Item is MediaAsset Asset && Shows(Asset);
            if (View.SortDescriptions.Count > 0 || MediaSortValue.Length > 0)
            {
                View.SortDescriptions.Clear();
                if (MediaSortValue.Length > 0)
                {
                    View.SortDescriptions.Add(new SortDescription(MediaSortValue, MediaDescendingValue ? ListSortDirection.Descending : ListSortDirection.Ascending));
                }
            }
        }

        return View;
    }

    private void NotifyTracksChanged()
    {
        foreach (IEnumerable<Track> Lanes in new[] { VideoTracks, AudioTracks })
        {
            if (!Lanes.Any(Track => Track.Target) && Lanes.FirstOrDefault() is { } First)
            {
                First.Target = true;
            }
        }

        OnPropertyChanged(nameof(HasMulticam));
        RefreshStills();
        OnPropertyChanged(nameof(AudioTracks));
        OnPropertyChanged(nameof(PlayheadLabel));
        NotifyTimelineChanged();
    }

    private TimelineMarker? MarkerAtPlayhead()
    {
        double Tolerance = FrameSeconds * 0.75;
        return Project.Markers.OrderBy(Marker => Math.Abs(Marker.Time - PlayheadSeconds)).FirstOrDefault(Marker => Math.Abs(Marker.Time - PlayheadSeconds) <= Tolerance);
    }

    private void NotifyRangeChanged()
    {
        OnPropertyChanged(nameof(HasRange));
        OnPropertyChanged(nameof(RangeStartX));
        OnPropertyChanged(nameof(RangeWidth));
        OnPropertyChanged(nameof(RangeLabel));
    }

    private void NotifyUndoChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        string? UndoTop = UndoStack.LastOrDefault();
        string? RedoTop = RedoStack.LastOrDefault();
        foreach (string Stale in Prepared.Keys.Where(Key => !ReferenceEquals(Key, UndoTop) && !ReferenceEquals(Key, RedoTop)).ToList())
        {
            Prepared.Remove(Stale);
        }

        foreach (string? Top in new[] { UndoTop, RedoTop })
        {
            if (Top is not null && !Prepared.ContainsKey(Top))
            {
                Prepared[Top] = Task.Run(() => ProjectService.Deserialize(Top));
            }
        }
    }

    private readonly Dictionary<string, Task<ProjectState>> Prepared = new(ReferenceEqualityComparer.Instance);
}

public sealed record RulerMark(double X, bool IsMajor, string Label);
