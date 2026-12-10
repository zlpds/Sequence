using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.PluginSdk;

namespace Sequence.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private static readonly double[] RulerSteps = [0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600];

    private readonly List<string> UndoStack = [];
    private readonly List<string> RedoStack = [];
    private readonly Dictionary<Track, TimelineClip[]> TimelineIndex = [];
    private double[] VideoEditPoints = [];
    private (double Scale, double Rate, double From, double To) RulerBand;
    private double DurationValue;
    private string? GestureState;
    private ProjectState ProjectValue = new();
    private ICollectionView AssetViewValue;
    private string AssetFilterValue = "All";
    private string SearchTextValue = "";
    private MediaAsset? SelectedAssetValue;
    private TimelineClip? SelectedClipValue;
    private double PlayheadValue;
    private bool IsPlayingValue;
    private double PixelsPerSecondValue = Config.DefaultPixelsPerSecond;
    private double ViewportWidthValue = 800;
    private bool SnapEnabledValue = true;
    private bool ShowMixerValue = true;
    private string StatusValue = "Ready";
    private double ExportProgressValue = -1;
    private ExportPreset SelectedPresetValue = FfmpegExportService.Presets[1];
    private bool ExportAudioCopyValue;
    private TimelineClip? ViewerClipValue;
    private Rect ViewerRectValue;
    private Rect ViewerBackdropValue;
    private bool IsReframingValue;

    public MainViewModel()
    {
        AssetViewValue = CreateAssetView();
        RebuildTimelineIndex();
    }

    public ProjectState Project
    {
        get => ProjectValue;
        private set
        {
            ProjectValue = value;
            Dictionary<Guid, MediaAsset> Assets = value.Assets.ToDictionary(Asset => Asset.Id);
            foreach (TimelineClip Clip in value.AllClips)
            {
                Clip.Asset = Assets.GetValueOrDefault(Clip.AssetId);
            }

            RebuildTimelineIndex();
            AssetViewValue = CreateAssetView();
            OnPropertyChanged(nameof(Project));
            OnPropertyChanged(nameof(AssetView));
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
        get => AssetFilterValue;
        set
        {
            if (SetField(ref AssetFilterValue, value))
            {
                AssetView.Refresh();
            }
        }
    }

    public string SearchText
    {
        get => SearchTextValue;
        set
        {
            if (SetField(ref SearchTextValue, value))
            {
                AssetView.Refresh();
            }
        }
    }

    public MediaAsset? SelectedAsset
    {
        get => SelectedAssetValue;
        set => SetField(ref SelectedAssetValue, value);
    }

    public TimelineClip? SelectedClip
    {
        get => SelectedClipValue;
        set
        {
            foreach (TimelineClip Clip in Project.AllClips)
            {
                Clip.IsSelected = value is not null && (Clip == value || (value.IsLinked && Clip.LinkId == value.LinkId));
            }

            if (SetField(ref SelectedClipValue, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(IsVisualSelected));
                OnPropertyChanged(nameof(IsAudioSelected));
                OnPropertyChanged(nameof(IsTextSelected));
                OnPropertyChanged(nameof(SelectionKindLabel));
                OnPropertyChanged(nameof(IsSelectionEditable));
            }
        }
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
        _ => "Timeline"
    };

    public double PlayheadSeconds
    {
        get => PlayheadValue;
        set
        {
            if (SetField(ref PlayheadValue, Math.Max(0, value)))
            {
                OnPropertyChanged(nameof(PlayheadLabel));
                OnPropertyChanged(nameof(PlayheadX));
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
        get => IsPlayingValue;
        set => SetField(ref IsPlayingValue, value);
    }

    public double PixelsPerSecond
    {
        get => PixelsPerSecondValue;
        set
        {
            if (SetField(ref PixelsPerSecondValue, Math.Clamp(value, Config.MinimumPixelsPerSecond, Config.MaximumPixelsPerSecond)))
            {
                OnPropertyChanged(nameof(PlayheadX));
                OnPropertyChanged(nameof(TimelineWidth));
                OnPropertyChanged(nameof(ZoomLevel));
                OnPropertyChanged(nameof(RangeStartX));
                OnPropertyChanged(nameof(RangeWidth));
            }
        }
    }

    public double ZoomLevel
    {
        get => Math.Log(PixelsPerSecond);
        set => PixelsPerSecond = Math.Exp(value);
    }

    public double MinimumZoomLevel => Math.Log(Config.MinimumPixelsPerSecond);
    public double MaximumZoomLevel => Math.Log(Config.MaximumPixelsPerSecond);

    public double ViewportWidth
    {
        get => ViewportWidthValue;
        set
        {
            if (SetField(ref ViewportWidthValue, value))
            {
                OnPropertyChanged(nameof(TimelineWidth));
            }
        }
    }

    public bool SnapEnabled
    {
        get => SnapEnabledValue;
        set => SetField(ref SnapEnabledValue, value);
    }

    public bool ShowMixer
    {
        get => ShowMixerValue;
        set => SetField(ref ShowMixerValue, value);
    }

    public string Status
    {
        get => StatusValue;
        set => SetField(ref StatusValue, value);
    }

    public double ExportProgress
    {
        get => ExportProgressValue;
        set
        {
            if (SetField(ref ExportProgressValue, value))
            {
                OnPropertyChanged(nameof(IsExporting));
            }
        }
    }

    public bool IsExporting => ExportProgress >= 0;

    public bool ExportAudioCopy
    {
        get => ExportAudioCopyValue;
        set => SetField(ref ExportAudioCopyValue, value);
    }

    public ExportPreset SelectedPreset
    {
        get => SelectedPresetValue;
        set => SetField(ref SelectedPresetValue, value);
    }

    public TimelineClip? ViewerClip
    {
        get => ViewerClipValue;
        private set
        {
            if (SetField(ref ViewerClipValue, value))
            {
                OnPropertyChanged(nameof(ViewerImage));
                OnPropertyChanged(nameof(ViewerShowsBlur));
                OnPropertyChanged(nameof(IsViewerEmpty));
            }
        }
    }

    public string? ViewerImage => ViewerClip?.Kind == MediaKind.Image ? ViewerClip.FilePath : null;
    public bool ViewerShowsBlur => ViewerClip?.Fit == FitMode.Blur;
    public bool IsViewerEmpty => ViewerClip is null && ActiveTexts.Count == 0;

    public Rect ViewerRect
    {
        get => ViewerRectValue;
        private set => SetField(ref ViewerRectValue, value);
    }

    public Rect ViewerBackdrop
    {
        get => ViewerBackdropValue;
        private set => SetField(ref ViewerBackdropValue, value);
    }

    public bool IsReframing
    {
        get => IsReframingValue;
        set => SetField(ref IsReframingValue, value);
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
            foreach (MediaAsset Asset in Assets)
            {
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
        double Start = PlayheadSeconds;
        double End = Start + Config.DefaultTextSeconds;
        Checkpoint(() =>
        {
            Track? Free = Project.Tracks.FirstOrDefault(Track => Track.Kind == TrackKind.Video && !Track.Locked && !Track.Clips.Any(Clip => Clip.Start < End && Clip.End > Start));
            Free ??= AddTrack(TrackKind.Video);
            TimelineClip Clip = new()
            {
                Kind = MediaKind.Text,
                Name = "Your text",
                Start = Start,
                OutPoint = Config.DefaultTextSeconds,
                PositionY = Project.IsPortrait ? 0.7 : 0.82
            };
            Free.Clips.Add(Clip);
            SelectedClip = Clip;
        });
        Status = "Added a text clip at the playhead";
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
        List<TimelineClip> Targets = SelectedClip is not null && SelectedClip.Start < Time && SelectedClip.End > Time
            ? [SelectedClip, .. Partners(SelectedClip)]
            : Project.Tracks.Select(Track => ClipAt(Track, Time)).OfType<TimelineClip>().ToList();
        if (SelectedClip is not null && Targets.Any(Clip => !CanEdit(Clip)))
        {
            Status = "Unlock the linked tracks before splitting this clip";
            return false;
        }

        Targets = Targets.Where(CanEdit).ToList();
        Targets = Targets.Where(Clip => Time - Clip.Start > Config.MinimumClipSeconds && Clip.End - Time > Config.MinimumClipSeconds).ToList();
        if (Targets.Count == 0)
        {
            Status = "Move the playhead over a clip to split it";
            return false;
        }

        Checkpoint(() =>
        {
            Dictionary<Guid, Guid> NewLinks = [];
            TimelineClip? Selected = null;
            foreach (TimelineClip Clip in Targets)
            {
                TimelineClip Right = Clip.Clone();
                Right.InPoint = Clip.InPoint + (Time - Clip.Start);
                Right.Start = Time;
                Right.Transition = TransitionKind.None;
                Right.FadeInSeconds = 0;
                Clip.OutPoint = Right.InPoint;
                Clip.FadeOutSeconds = 0;
                if (Clip.IsLinked)
                {
                    Right.LinkId = NewLinks.TryGetValue(Clip.LinkId, out Guid Link) ? Link : NewLinks[Clip.LinkId] = Guid.NewGuid();
                }

                TrackOf(Clip).Clips.Add(Right);
                Selected ??= Clip == SelectedClip ? Right : null;
            }

            SelectedClip = Selected ?? SelectedClip;
        });
        Status = Targets.Count == 1 ? "Split clip at the playhead" : $"Split {Targets.Count} clips at the playhead";
        return true;
    }

    public void DeleteSelected(bool Ripple)
    {
        if (SelectedClip is null)
        {
            return;
        }

        if (!CanEdit(SelectedClip) || Partners(SelectedClip).Any(Clip => !CanEdit(Clip)))
        {
            Status = "Unlock the track before deleting this clip";
            return;
        }

        List<TimelineClip> Removed = [SelectedClip, .. Partners(SelectedClip)];
        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Removed)
            {
                Track Owner = TrackOf(Clip);
                Owner.Clips.Remove(Clip);
                if (!Ripple)
                {
                    continue;
                }

                foreach (TimelineClip Later in Owner.Clips.Where(Other => Other.Start >= Clip.End - 0.001))
                {
                    Later.Start -= Clip.Duration;
                }
            }

            SelectedClip = null;
        });
        Status = Ripple ? "Deleted and closed the gap" : "Deleted clip";
    }

    public void Unlink()
    {
        if (SelectedClip is not { IsLinked: true } Clip)
        {
            return;
        }

        if (!CanEdit(Clip) || Partners(Clip).Any(Partner => !CanEdit(Partner)))
        {
            Status = "Unlock the tracks before unlinking this clip";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Partner in Partners(Clip).Append(Clip).ToList())
            {
                Partner.LinkId = Guid.Empty;
            }

            SelectedClip = Clip;
        });
        Status = "Unlinked video and audio";
    }

    public void SetFit(FitMode Mode)
    {
        if (SelectedClip is not { IsVisual: true } Clip)
        {
            return;
        }

        if (!CanEdit(Clip))
        {
            Status = "Unlock the track before changing this clip";
            return;
        }

        Checkpoint(() => Clip.Fit = Mode);
    }

    public void ApplyDefaultTransition()
    {
        if (SelectedClip is not { IsVisual: true } Clip || !CanEdit(Clip))
        {
            Status = "Select an unlocked picture clip first";
            return;
        }

        Checkpoint(() =>
        {
            Clip.Transition = TransitionKind.Dissolve;
            Clip.TransitionSeconds = Config.DissolveSeconds;
        });
        Status = "Applied a dissolve";
    }

    public void ApplyDefaultAudioCrossfade()
    {
        if (SelectedClip is not { Kind: MediaKind.Audio } Clip || !CanEdit(Clip))
        {
            Status = "Select an unlocked audio clip first";
            return;
        }

        Checkpoint(() =>
        {
            Clip.CrossfadeSeconds = Math.Min(Config.DissolveSeconds, Clip.Duration);
            Clip.CrossfadeCurve = CrossfadeCurve.EqualPower;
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
        return Clip.InPoint + Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration);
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

        double Now = SourceTimeAtPlayhead(Clip);
        IEnumerable<double> Times = Clip.Keyframes.Select(Key => Key.Time);
        double? Target = Direction > 0
            ? Times.Where(Time => Time > Now + 0.001).Cast<double?>().FirstOrDefault()
            : Times.Where(Time => Time < Now - 0.001).Cast<double?>().LastOrDefault();
        if (Target is not null)
        {
            PlayheadSeconds = Clip.Start + Target.Value - Clip.InPoint;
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

    public double Snap(double Seconds, IReadOnlyCollection<TimelineClip> Ignore)
    {
        if (!SnapEnabled)
        {
            return Seconds;
        }

        double Threshold = Config.SnapPixels / PixelsPerSecond;
        IEnumerable<double> Targets = Project.AllClips
            .Where(Clip => !Ignore.Contains(Clip))
            .SelectMany(Clip => new[] { Clip.Start, Clip.End })
            .Concat(Project.Markers.Select(Marker => Marker.Time))
            .Concat(new[] { Project.RangeIn, Project.RangeOut }.OfType<double>())
            .Append(0)
            .Append(PlayheadSeconds);
        double Best = Seconds;
        double BestDistance = Threshold;
        foreach (double Target in Targets)
        {
            double Distance = Math.Abs(Target - Seconds);
            if (Distance < BestDistance)
            {
                (Best, BestDistance) = (Target, Distance);
            }
        }

        return Best;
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

    public bool FindNext(string Query)
    {
        Query = Query.Trim();
        if (Query.Length == 0)
        {
            return false;
        }

        var Hits = Project.AllClips
            .Where(Clip => Clip.Name.Contains(Query, StringComparison.CurrentCultureIgnoreCase) || Clip.Kind == MediaKind.Text && Clip.Text.Contains(Query, StringComparison.CurrentCultureIgnoreCase))
            .Select(Clip => (Time: Clip.Start, Clip: (TimelineClip?)Clip, Label: Clip.Kind == MediaKind.Text ? $"text “{Clip.Text.ReplaceLineEndings(" ")}”" : Clip.Name))
            .Concat(Project.Markers
                .Where(Marker => Marker.Name.Contains(Query, StringComparison.CurrentCultureIgnoreCase))
                .Select(Marker => (Time: Marker.Time, Clip: (TimelineClip?)null, Label: $"marker {Marker.Name}")))
            .DistinctBy(Hit => (Hit.Time, Hit.Label))
            .OrderBy(Hit => Hit.Time)
            .ToList();
        if (Hits.Count == 0)
        {
            Status = $"Nothing on the timeline matches “{Query}”";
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
        if (SelectedClip is not { } Selected)
        {
            return;
        }

        List<TimelineClip> Originals = [Selected, .. Partners(Selected)];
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
        Checkpoint(() =>
        {
            Guid Link = Originals.Count > 1 ? Guid.NewGuid() : Guid.Empty;
            TimelineClip? CopyOfSelected = null;
            foreach (TimelineClip Original in Originals)
            {
                TimelineClip Copy = Original.Clone();
                Copy.Start += Shift;
                Copy.LinkId = Link;
                Overwrite(TrackOf(Original), Copy);
                if (Original == Selected)
                {
                    CopyOfSelected = Copy;
                }
            }

            SelectedClip = CopyOfSelected;
        });
        Status = Originals.Count > 1 ? "Duplicated linked clips" : "Duplicated clip";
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
            foreach (TimelineClip Clip in Project.AllClips.Where(Clip => Clip.AssetId == Asset.Id))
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
        HashSet<Guid> Used = Project.AllClips.Select(Clip => Clip.AssetId).ToHashSet();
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
                Clip.PreviewOpacity = PreviewOpacity(Clip, Time);
                Texts.Add(Clip);
            }
            else
            {
                Clip.PreviewOpacity = PreviewOpacity(Clip, Time);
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
            ViewerBackdrop = Reframe.Backdrop(Visual, Project.CanvasWidth, Project.CanvasHeight);
            OnPropertyChanged(nameof(ViewerShowsBlur));
        }

        if (!ActiveTexts.SequenceEqual(Texts))
        {
            ActiveTexts.Clear();
            foreach (TimelineClip Text in Texts)
            {
                ActiveTexts.Add(Text);
            }

            OnPropertyChanged(nameof(IsViewerEmpty));
        }
    }

    public TimelineClip? NextVisualClip()
    {
        int Index = Array.BinarySearch(VideoEditPoints, PlayheadSeconds + Config.EditPointTolerance);
        for (Index = Index < 0 ? ~Index : Index + 1; Index < VideoEditPoints.Length; Index++)
        {
            double Edit = VideoEditPoints[Index] + Config.EditPointTolerance;
            TimelineClip? Next = VideoTracks.Where(Track => !Track.Mute)
                .Select(Track => ClipAt(Track, Edit))
                .LastOrDefault(Clip => Clip is not null && Clip.Kind != MediaKind.Text);
            if (Next is not null)
            {
                return Next;
            }
        }

        return null;
    }

    private static double PreviewOpacity(TimelineClip Clip, double Time)
    {
        double TransitionFade = Clip.Transition switch
        {
            TransitionKind.Fade or TransitionKind.Dissolve => Clip.TransitionSeconds,
            _ => 0
        };
        return Clip.FadeLevelAt(Time - Clip.Start, TransitionFade);
    }

    public void Checkpoint(Action Edit)
    {
        BeginGesture();
        Edit();
        EndGesture();
    }

    public void BeginGesture()
    {
        GestureState ??= ProjectService.Serialize(Project);
    }

    public void EndGesture()
    {
        if (GestureState is null)
        {
            return;
        }

        string Before = GestureState;
        GestureState = null;
        NotifyTimelineChanged();
        if (Before == ProjectService.Serialize(Project))
        {
            return;
        }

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

    public void NotifyTimelineChanged()
    {
        RebuildTimelineIndex();
        OnPropertyChanged(nameof(TimelineWidth));
        OnPropertyChanged(nameof(DurationLabel));
        OnPropertyChanged(nameof(IsTimelineEmpty));
        OnPropertyChanged(nameof(RangeStartX));
        OnPropertyChanged(nameof(RangeWidth));
    }

    private void RebuildTimelineIndex()
    {
        TimelineIndex.Clear();
        foreach (Track Track in Project.Tracks)
        {
            TimelineIndex[Track] = Track.Clips.OrderBy(Clip => Clip.Start).ToArray();
        }

        VideoEditPoints = Project.Tracks
            .Where(Track => Track.Kind == TrackKind.Video)
            .SelectMany(Track => TimelineIndex[Track])
            .SelectMany(Clip => new[] { Clip.Start, Clip.End })
            .Distinct()
            .Order()
            .ToArray();
        DurationValue = TimelineIndex.Values.SelectMany(Clips => Clips).Select(Clip => Clip.End).DefaultIfEmpty(0).Max();
        OnPropertyChanged(nameof(DurationSeconds));
    }

    private void Travel(List<string> From, List<string> To, string Message)
    {
        EndGesture();
        if (From.Count == 0)
        {
            return;
        }

        To.Add(ProjectService.Serialize(Project));
        string State = From[^1];
        From.RemoveAt(From.Count - 1);

        Restore(State);
        NotifyUndoChanged();
        Status = Message;
    }

    internal void ApplyEdit(Action Edit)
    {
        string Before = ProjectService.Serialize(Project);
        BeginGesture();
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

        EndGesture();
    }

    internal TimelineClip PlaceClip(MediaAsset Asset, Track Target, double Start, double InPoint, double OutPoint, bool WithLinkedAudio)
    {
        TimelineClip Main = CreateClip(Asset, Asset.Kind, Start);
        Main.InPoint = InPoint;
        Main.OutPoint = OutPoint;
        Main.Fit = Project.DefaultFit;
        Overwrite(Target, Main);
        if (WithLinkedAudio && Asset.Kind == MediaKind.Video && Asset.HasAudio && Target.Kind == TrackKind.Video)
        {
            TimelineClip Sound = CreateClip(Asset, MediaKind.Audio, Start);
            Sound.InPoint = InPoint;
            Sound.OutPoint = OutPoint;
            Main.LinkId = Sound.LinkId = Guid.NewGuid();
            Overwrite(AudioTrack(VideoTracks.ToList().IndexOf(Target)), Sound);
        }

        return Main;
    }

    internal static void PlaceOn(Track Target, TimelineClip Clip) => Overwrite(Target, Clip);

    private void Restore(string State)
    {
        Guid? Selected = SelectedClip?.Id;
        Dictionary<Guid, MediaAsset> Previous = Project.Assets.ToDictionary(Asset => Asset.Id);
        ProjectState Restored = ProjectService.Deserialize(State);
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
            OutPoint = Asset.Duration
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
                TimelineClip Right = Other.Clone();
                Right.LinkId = Guid.Empty;
                Right.InPoint = Other.InPoint + (Clip.End - Other.Start);
                Right.Start = Clip.End;
                Other.OutPoint = Other.InPoint + (Clip.Start - Other.Start);
                Track.Clips.Add(Right);
            }
            else if (Other.Start < Clip.Start)
            {
                Other.OutPoint = Other.InPoint + (Clip.Start - Other.Start);
            }
            else
            {
                double Cut = Clip.End - Other.Start;
                Other.InPoint += Cut;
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
        View.Filter = Item => Item is MediaAsset Asset
            && (AssetFilter == "All" || Asset.Kind.ToString() == AssetFilter)
            && (SearchText.Length == 0 || Asset.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase));
        return View;
    }

    private void NotifyTracksChanged()
    {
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
    }
}

public sealed record RulerMark(double X, bool IsMajor, string Label);
