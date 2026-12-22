using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.ViewModels;

public sealed partial class MainViewModel
{
    public static readonly IReadOnlyList<string> AnimatableProperties =
    [
        "Opacity", "Zoom", "Rotation", "OffsetX", "OffsetY", "Volume", "Pan", "PositionX", "PositionY", "TextOpacity", "FontSize",
        "LowEq", "MidEq", "HighEq", "HighPassHz", "LowPassHz", "Speed"
    ];

    private static readonly HashSet<string> SharedProperties =
    [
        .. AnimatableProperties, "Fit", "Transition", "TransitionSeconds", "FadeInSeconds", "FadeOutSeconds", "CrossfadeSeconds", "CrossfadeCurve",
        "NoiseGate", "NoiseGateThresholdDb", "Compressor", "CompressorThresholdDb", "CompressorRatio", "CompressorAttackMs", "CompressorReleaseMs",
        "CompressorMakeupDb", "Limiter", "LimiterCeilingDb", "FontFamily", "TextColor", "TextBold", "TextItalic", "TextAlignment", "TextBackground",
        "TextBackgroundColor", "TextBackgroundOpacity", "TextPadding", "TextOutline", "Outline", "Reverse", "FrameBlend", "PreservePitch", "OpticalFlow",
        "VoiceIsolation", "VoiceModel", "DialogueLeveler", "TextColor2", "TextGradient", "TextGradientAngle", "TextKerning", "TextLineSpacing", "TextTracking",
        "TextOutlineColor", "TextStroke2", "TextStroke2Color", "TextShadow", "TextShadowAngle", "TextShadowBlur", "TextShadowColor", "TextShadowDistance",
        "TextShadowOpacity", "TextReveal", "TextExit", "TextRevealUnit", "TextRevealSeconds", "TextKaraoke", "TextHighlightColor"
    ];

    private readonly HashSet<TimelineClip> SelectionSet = [];
    private readonly List<PropertyKeyframe> CopiedKeyframes = [];
    private TimelineClip? Watched;
    private bool Syncing;
    private double SourcePlayheadValue;

    public IReadOnlyCollection<TimelineClip> Selection => SelectionSet;
    public int SelectionCount => SelectionSet.Count;
    public bool HasManySelected => SelectionSet.Select(Clip => Clip.IsLinked ? Clip.LinkId : Clip.Id).Distinct().Count() > 1;
    public bool IsTimedSelected => SelectedClip?.Kind is MediaKind.Video or MediaKind.Audio;
    public string SelectionHint => HasManySelected ? $"{SelectionSet.Count} clips selected · changes apply to all of them" : "";

    public ObservableCollection<PropertyKeyframe> SelectedKeyframes { get; } = [];

    public bool Magnetic
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                Status = value ? "Magnetic timeline on: deleting, trimming and moving close gaps" : "Magnetic timeline off";
            }
        }
    }

    public bool SourceMode
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                OnPropertyChanged(nameof(ViewerTime));
                OnPropertyChanged(nameof(ViewerDuration));
                OnPropertyChanged(nameof(ViewerTimeLabel));
                OnPropertyChanged(nameof(ViewerDurationLabel));
                OnPropertyChanged(nameof(SourceRangeLabel));
            }
        }
    }

    public MediaAsset? SourceAsset => SelectedAsset;

    public double SourcePlayhead
    {
        get => SourcePlayheadValue;
        set
        {
            if (SetField(ref SourcePlayheadValue, Math.Clamp(value, 0, SourceLength)))
            {
                OnPropertyChanged(nameof(ViewerTime));
                OnPropertyChanged(nameof(ViewerTimeLabel));
            }
        }
    }

    public double ViewerTime
    {
        get => SourceMode ? SourcePlayhead : PlayheadSeconds;
        set
        {
            if (SourceMode)
            {
                SourcePlayhead = value;
            }
            else
            {
                PlayheadSeconds = value;
            }
        }
    }

    public double ViewerDuration => SourceMode ? SourceLength : DurationSeconds;
    public string ViewerTimeLabel => Timecode.Format(ViewerTime, Project.FramesPerSecond);
    public string ViewerDurationLabel => Timecode.Format(ViewerDuration, Project.FramesPerSecond);

    public string SourceRangeLabel => SourceAsset is { } Asset
        ? $"{Asset.Name}  ·  {Timecode.Short(Asset.MarkIn ?? 0)} – {Timecode.Short(Asset.MarkOut ?? SourceLength)}"
        : "Pick a clip in the media pool";

    private double SourceLength => LengthOf(SourceAsset);

    private static double LengthOf(MediaAsset? Asset) => Asset is { Kind: MediaKind.Image } ? Config.DefaultImageSeconds : Asset?.Duration ?? 0;

    public ProjectState SourceProject() => SourceProject(SourceAsset);

    internal ProjectState SourceProject(MediaAsset? Source)
    {
        double SourceLength = LengthOf(Source);
        ProjectState Preview = new() { CanvasWidth = Project.CanvasWidth, CanvasHeight = Project.CanvasHeight, FramesPerSecond = Project.FramesPerSecond };
        if (Source is { } Asset)
        {
            Preview.Assets.Add(Asset);
            Track Target = Asset.Kind == MediaKind.Audio ? Preview.Tracks[1] : Preview.Tracks[0];
            Target.Clips.Add(new TimelineClip { Asset = Asset, AssetId = Asset.Id, FilePath = Asset.FilePath, Name = Asset.Name, Kind = Asset.Kind, OutPoint = SourceLength, Fit = FitMode.Fit });
            if (Asset is { Kind: MediaKind.Video, HasAudio: true })
            {
                Preview.Tracks[1].Clips.Add(new TimelineClip { Asset = Asset, AssetId = Asset.Id, FilePath = Asset.FilePath, Name = Asset.Name, Kind = MediaKind.Audio, OutPoint = SourceLength });
            }
        }

        return Preview;
    }

    public void Select(IEnumerable<TimelineClip> Clips, TimelineClip? Primary, bool WithPartners = true)
    {
        SelectionSet.Clear();
        foreach (TimelineClip Clip in Clips)
        {
            SelectionSet.Add(Clip);
            if (WithPartners)
            {
                SelectionSet.UnionWith(Partners(Clip));
            }
        }

        Primary ??= SelectionSet.FirstOrDefault(Clip => Clip.IsVisual) ?? SelectionSet.FirstOrDefault();
        foreach (TimelineClip Clip in Project.AllClips)
        {
            Clip.IsSelected = SelectionSet.Contains(Clip);
        }

        if (SetField(ref SelectedClipValue, Primary, nameof(SelectedClip)))
        {
            Watch(Primary);
            SelectedKeyframes.Clear();
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(IsVisualSelected));
            OnPropertyChanged(nameof(IsAudioSelected));
            OnPropertyChanged(nameof(IsTextSelected));
            OnPropertyChanged(nameof(SelectionKindLabel));
            OnPropertyChanged(nameof(SelectionTabLabel));
            OnPropertyChanged(nameof(HasStyleTab));
            OnPropertyChanged(nameof(StyleTabLabel));
            OnPropertyChanged(nameof(StyleTabHint));
            OnPropertyChanged(nameof(IsSelectionEditable));
            OnPropertyChanged(nameof(SelectedAnimation));
            OnPropertyChanged(nameof(IsTimedSelected));
            OnPropertyChanged(nameof(IsMulticamSelected));
            OnPropertyChanged(nameof(AngleNames));
            OnPropertyChanged(nameof(SoundAngleNames));
            OnPropertyChanged(nameof(SelectedAngle));
            OnPropertyChanged(nameof(SelectedSoundAngle));
            RefreshVoice();
        }

        OnPropertyChanged(nameof(SelectionCount));
        OnPropertyChanged(nameof(HasManySelected));
        OnPropertyChanged(nameof(SelectionHint));
    }

    public void ToggleSelected(TimelineClip Clip)
    {
        List<TimelineClip> Group = [Clip, .. Partners(Clip)];
        bool Remove = SelectionSet.Contains(Clip);
        List<TimelineClip> Next = Remove ? SelectionSet.Except(Group).ToList() : [.. SelectionSet, .. Group];
        Select(Next, Remove ? Next.FirstOrDefault() : Clip, false);
    }

    public void AddToSelection(IEnumerable<TimelineClip> Clips) => Select([.. SelectionSet, .. Clips], SelectedClip ?? Clips.FirstOrDefault());

    public void SelectAll() => Select(Project.AllClips.Where(CanEdit), null);

    public void SelectTrack(Track Lane)
    {
        List<TimelineClip> Clips = [.. Lane.Clips.OrderBy(Clip => Clip.Start)];
        Select(Clips, Clips.FirstOrDefault(), false);
        Status = Clips.Count == 0 ? $"{Lane.Name} is empty" : $"Selected all {Clips.Count} clips on {Lane.Name}. Changes in the inspector or from the effects library apply to all of them.";
    }

    public void SelectSelectedTrack()
    {
        if (SelectedClip is { } Clip)
        {
            SelectTrack(TrackOf(Clip));
        }
    }

    internal static TimelineClip SplitClip(TimelineClip Clip, double Time)
    {
        TimelineClip Right = Clip.Clone();
        double Local = Time - Clip.Start;
        Right.TrimHead(Local);
        Right.Start = Time;
        Right.Transition = TransitionKind.None;
        Right.FadeInSeconds = 0;
        Clip.TrimTail(Clip.End - Time);
        Clip.FadeOutSeconds = 0;
        return Right;
    }

    private static void CloseGaps(Track Track, List<(double Start, double End)> Gaps)
    {
        foreach (TimelineClip Clip in Track.Clips)
        {
            Clip.Start -= Gaps.Where(Gap => Gap.End <= Clip.Start + Config.EditPointTolerance).Sum(Gap => Gap.End - Gap.Start);
        }
    }

    private IEnumerable<Track> Editable => Project.Tracks.Where(Track => !Track.Locked);

    private static void ShiftAfter(IEnumerable<Track> Tracks, double At, double Delta, IReadOnlyCollection<TimelineClip>? Except = null)
    {
        foreach (TimelineClip Clip in Tracks.SelectMany(Track => Track.Clips).Where(Clip => Clip.Start >= At - Config.EditPointTolerance && Except?.Contains(Clip) != true).ToList())
        {
            Clip.Start += Delta;
        }
    }

    private void InsertSpace(IEnumerable<Track> Tracks, double At, double Length)
    {
        foreach (Track Track in Tracks)
        {
            foreach (TimelineClip Clip in Track.Clips.Where(Clip => Clip.Start < At - Config.EditPointTolerance && Clip.End > At + Config.EditPointTolerance).ToList())
            {
                TimelineClip Right = SplitClip(Clip, At);
                Right.LinkId = Guid.Empty;
                Track.Clips.Add(Right);
            }

            ShiftAfter([Track], At, Length);
        }
    }

    private readonly List<(TrackKind Kind, int Lane, TimelineClip Clip)> Clipboard = [];

    public void CopySelection()
    {
        if (SelectionSet.Count == 0)
        {
            return;
        }

        double First = SelectionSet.Min(Clip => Clip.Start);
        Clipboard.Clear();
        foreach (TimelineClip Clip in SelectionSet)
        {
            Track Track = TrackOf(Clip);
            int Lane = Track.Kind == TrackKind.Video ? VideoTracks.ToList().IndexOf(Track) : AudioTracks.ToList().IndexOf(Track);
            TimelineClip Copy = Clip.Clone();
            Copy.Start -= First;
            Copy.LinkId = Clip.LinkId;
            Clipboard.Add((Track.Kind, Lane, Copy));
        }

        Status = $"Copied {SelectionSet.Count} clip{(SelectionSet.Count == 1 ? "" : "s")}";
    }

    public void CutSelection()
    {
        CopySelection();
        DeleteSelected(false);
        Status = $"Cut {Clipboard.Count} clip{(Clipboard.Count == 1 ? "" : "s")}";
    }

    public void PasteClips(bool Insert)
    {
        if (Clipboard.Count == 0)
        {
            Status = "Copy some clips first";
            return;
        }

        double At = PlayheadSeconds;
        double Span = Clipboard.Max(Item => Item.Clip.End);
        List<TimelineClip> Pasted = [];
        Checkpoint(() =>
        {
            if (Insert)
            {
                InsertSpace(Editable, At, Span);
            }

            Dictionary<Guid, Guid> Links = [];
            foreach ((TrackKind Kind, int Lane, TimelineClip Clip) in Clipboard)
            {
                Track Target = Kind == TrackKind.Video ? VideoTrack(Math.Max(0, Lane)) : AudioTrack(Math.Max(0, Lane));
                if (Target.Locked)
                {
                    continue;
                }

                TimelineClip Copy = Clip.Clone();
                Copy.Start = At + Clip.Start;
                Copy.LinkId = Clip.IsLinked ? Links.TryGetValue(Clip.LinkId, out Guid Link) ? Link : Links[Clip.LinkId] = Guid.NewGuid() : Guid.Empty;
                Copy.Asset = Project.Assets.FirstOrDefault(Asset => Asset.Id == Copy.AssetId);
                Overwrite(Target, Copy);
                Pasted.Add(Copy);
            }

            Select(Pasted, null);
        });
        PlayheadSeconds = At + Span;
        Status = Pasted.Count == Clipboard.Count ? $"Pasted {Pasted.Count} clip{(Pasted.Count == 1 ? "" : "s")}" : "Pasted, but skipped clips aimed at locked tracks";
    }

    public List<MediaAsset> MissingMedia => Project.Assets.Where(Asset => Asset.IsMissing).ToList();

    public int ApplyRelinks(IReadOnlyDictionary<MediaAsset, string> Found, int Missing)
    {
        if (Found.Count > 0)
        {
            Checkpoint(() =>
            {
                foreach ((MediaAsset Asset, string FilePath) in Found)
                {
                    Asset.FilePath = FilePath;
                    foreach (TimelineClip Clip in Project.EveryClip.Where(Clip => Clip.AssetId == Asset.Id))
                    {
                        Clip.FilePath = FilePath;
                    }
                }
            });
            foreach (MediaAsset Asset in Found.Keys)
            {
                _ = MediaImportService.ProbeAsync(Asset);
            }
        }

        OnPropertyChanged(nameof(MissingMediaCount));
        AssetView.Refresh();
        Status = Missing == 0 ? "Nothing is missing"
            : Found.Count == Missing ? $"Found all {Found.Count} missing file{(Found.Count == 1 ? "" : "s")}"
            : $"Found {Found.Count} of {Missing} missing files. The rest aren't in that folder";
        return Found.Count;
    }

    public IReadOnlyList<string> UndoHistory => UndoStack;
    public IReadOnlyList<string> RedoHistory => RedoStack;

    public void ResumeHistory(IEnumerable<string> Undo, IEnumerable<string> Redo)
    {
        UndoStack.Clear();
        UndoStack.AddRange(Undo.TakeLast(Config.UndoLimit));
        RedoStack.Clear();
        RedoStack.AddRange(Redo);
        NotifyUndoChanged();
    }

    public void RestoreVersion(ProjectState Version, string Description)
    {
        Checkpoint(() => Project = ProjectService.Relink(Version));
        Select([], null);
        NotifyTimelineChanged();
        Status = $"Went back to {Description}. Undo brings your latest work back";
    }

    public IReadOnlyList<TimelineEntry> Timelines =>
        [new(Project.OpenSequenceId, Project.OpenSequenceName, true), .. Project.Sequences.Select(Sequence => new TimelineEntry(Sequence.Id, Sequence.Name, false))];

    public bool IsNested => Project.OpenSequenceId != Guid.Empty;

    public void OpenSequence(Guid Id)
    {
        if (Id == Project.OpenSequenceId || Project.Sequences.FirstOrDefault(Sequence => Sequence.Id == Id) is not { } Target)
        {
            return;
        }

        EndGesture();
        Project.Sequences.Remove(Target);
        Project.Sequences.Insert(Project.OpenSequenceId == Guid.Empty ? 0 : Project.Sequences.Count, new SequenceState { Id = Project.OpenSequenceId, Name = Project.OpenSequenceName, Tracks = Project.Tracks });
        Project.OpenSequenceId = Target.Id;
        Project.OpenSequenceName = Target.Name;
        Project.Tracks = Target.Tracks;
        Select([], null);
        NotifyTracksChanged();
        NotifyTimelineChanged();
        PlayheadSeconds = Math.Min(PlayheadSeconds, DurationSeconds);
        OnPropertyChanged(nameof(Timelines));
        OnPropertyChanged(nameof(IsNested));
        Status = $"Editing {Target.Name}";
    }

    public void NewTimeline()
    {
        SequenceState Created = new() { Name = $"Timeline {Project.Sequences.Count + 2}" };
        Checkpoint(() => Project.Sequences.Add(Created));
        OpenSequence(Created.Id);
    }

    public void ImportProject(ProjectState Other)
    {
        Dictionary<string, MediaAsset> Known = Project.Assets.Where(Asset => Asset.FilePath.Length > 0)
            .GroupBy(Asset => Asset.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(Group => Group.Key, Group => Group.First(), StringComparer.OrdinalIgnoreCase);
        List<MediaAsset> Added = [];
        Dictionary<Guid, MediaAsset> Mapped = [];
        foreach (MediaAsset Asset in Other.Assets)
        {
            if (Asset.FilePath.Length > 0 && Known.TryGetValue(Asset.FilePath, out MediaAsset? Existing))
            {
                Mapped[Asset.Id] = Existing;
                continue;
            }

            Added.Add(Asset);
            Mapped[Asset.Id] = Asset;
        }

        List<SequenceState> Timelines = [new SequenceState { Id = Other.OpenSequenceId == Guid.Empty ? Guid.NewGuid() : Other.OpenSequenceId, Name = Other.ProjectName, Tracks = Other.Tracks }, .. Other.Sequences];
        foreach (Track Lane in Timelines.SelectMany(Timeline => Timeline.Tracks))
        {
            Lane.OutputBus = Guid.Empty;
            Lane.Sends.Clear();
            foreach (TimelineClip Clip in Lane.Clips)
            {
                Clip.Asset = Mapped.GetValueOrDefault(Clip.AssetId);
                Clip.AssetId = Clip.Asset?.Id ?? Clip.AssetId;
            }
        }

        Timelines.RemoveAll(Timeline => Timeline.Tracks.All(Lane => Lane.Clips.Count == 0));
        Checkpoint(() =>
        {
            foreach (MediaAsset Asset in Added)
            {
                Project.Assets.Add(Asset);
            }

            foreach (SequenceState Timeline in Timelines)
            {
                Project.Sequences.Add(Timeline);
            }
        });
        foreach (MediaAsset Asset in Added)
        {
            MediaImportService.RestoreCached(Asset);
            _ = MediaImportService.ProbeAsync(Asset);
        }

        OnPropertyChanged(nameof(Timelines));
        OnPropertyChanged(nameof(MissingMediaCount));
        Status = $"Brought in {Added.Count} file{(Added.Count == 1 ? "" : "s")} and {Timelines.Count} timeline{(Timelines.Count == 1 ? "" : "s")} from {Other.ProjectName}";
    }

    public void RenameTimeline(string Name)
    {
        if (Name.Trim().Length == 0)
        {
            return;
        }

        Checkpoint(() =>
        {
            Project.OpenSequenceName = Name.Trim();
            foreach (TimelineClip Clip in Project.EveryClip.Where(Clip => Clip.Kind == MediaKind.Sequence && Clip.SequenceId == Project.OpenSequenceId))
            {
                Clip.Name = Name.Trim();
            }
        });
        OnPropertyChanged(nameof(Timelines));
    }

    public void NestSelection()
    {
        List<TimelineClip> Clips = SelectionSet.Where(CanEdit).ToList();
        if (Clips.Count == 0)
        {
            Status = "Select the clips to put in a compound clip";
            return;
        }

        double From = Clips.Min(Clip => Clip.Start);
        double To = Clips.Max(Clip => Clip.End);
        SequenceState Nested = new() { Name = $"Compound {Project.EveryClip.Count(Clip => Clip.Kind == MediaKind.Sequence) + 1}", Tracks = [] };
        TimelineClip Compound = new() { Kind = MediaKind.Sequence, Name = Nested.Name, SequenceId = Nested.Id, Start = From, InPoint = 0, OutPoint = To - From };
        Checkpoint(() =>
        {
            foreach (Track Track in Project.Tracks.Where(Track => Clips.Any(Clip => TrackOf(Clip) == Track)).ToList())
            {
                Track Copy = new() { Name = Track.Name, Kind = Track.Kind, VolumeDb = Track.VolumeDb, Pan = Track.Pan };
                foreach (TimelineClip Clip in Track.Clips.Where(Clips.Contains).ToList())
                {
                    Track.Clips.Remove(Clip);
                    Clip.Start -= From;
                    Copy.Clips.Add(Clip);
                }

                Nested.Tracks.Add(Copy);
            }

            if (!Nested.Tracks.Any(Track => Track.Kind == TrackKind.Video))
            {
                Nested.Tracks.Insert(0, new Track { Name = "V1", Kind = TrackKind.Video });
            }

            Project.Sequences.Add(Nested);
            Track Target = Project.Tracks.Where(Track => Track.Kind == TrackKind.Video && !Track.Locked).LastOrDefault() ?? AddTrack(TrackKind.Video);
            Overwrite(Target, Compound);
            Select([Compound], Compound);
        });
        OnPropertyChanged(nameof(Timelines));
        Status = $"Made {Nested.Name}. Double-click it to open it";
    }

    public void BreakApart()
    {
        if (SelectedClip is not { Kind: MediaKind.Sequence } Compound || !CanEdit(Compound) || Project.TracksOf(Compound.SequenceId) is not { } Inner)
        {
            Status = "Select a compound clip to break apart";
            return;
        }

        List<Track> Sources = [.. Inner];
        if (IsMulticam(Compound))
        {
            int Heard = Compound.AudioAngle >= 0 ? Compound.AudioAngle : Compound.Angle;
            Sources = [.. AngleTracks(Inner).Skip(Compound.Angle).Take(1), .. SoundAngles(Inner).Skip(Heard).Take(1)];
        }

        Checkpoint(() =>
        {
            TrackOf(Compound).Clips.Remove(Compound);
            List<TimelineClip> Placed = [];
            foreach (Track Source in Sources)
            {
                Track Target = Source.Kind == TrackKind.Video
                    ? Project.Tracks.Where(Track => Track.Kind == TrackKind.Video).Reverse().ElementAtOrDefault(Sources.Where(Track => Track.Kind == TrackKind.Video).Reverse().ToList().IndexOf(Source)) ?? AddTrack(TrackKind.Video)
                    : Project.Tracks.Where(Track => Track.Kind == TrackKind.Audio).ElementAtOrDefault(Sources.Where(Track => Track.Kind == TrackKind.Audio).ToList().IndexOf(Source)) ?? AddTrack(TrackKind.Audio);
                foreach (TimelineClip Clip in Source.Clips.Where(Clip => Clip.End > Compound.InPoint && Clip.Start < Compound.OutPoint))
                {
                    TimelineClip Piece = Clip.Clone();
                    Piece.LinkId = Clip.LinkId;
                    if (Piece.Start < Compound.InPoint)
                    {
                        Piece.TrimHead(Compound.InPoint - Piece.Start);
                        Piece.Start = Compound.InPoint;
                    }

                    if (Piece.End > Compound.OutPoint)
                    {
                        Piece.TrimTail(Piece.End - Compound.OutPoint);
                    }

                    Piece.Start = Compound.Start + Piece.Start - Compound.InPoint;
                    Overwrite(Target, Piece);
                    Placed.Add(Piece);
                }
            }

            if (!Project.EveryClip.Any(Clip => Clip.Kind == MediaKind.Sequence && Clip.SequenceId == Compound.SequenceId))
            {
                foreach (SequenceState Unused in Project.Sequences.Where(Sequence => Sequence.Id == Compound.SequenceId).ToList())
                {
                    Project.Sequences.Remove(Unused);
                }

                Project.Multicams.Remove(Compound.SequenceId);
            }

            Select(Placed, null);
        });
        OnPropertyChanged(nameof(Timelines));
        Status = "Broke the compound clip apart";
    }

    public void OpenSelectedCompound()
    {
        if (SelectedClip is { Kind: MediaKind.Sequence } Compound)
        {
            OpenSequence(Compound.SequenceId);
        }
    }

    public void AddAdjustmentLayer()
    {
        Checkpoint(() =>
        {
            Track Top = Project.Tracks.FirstOrDefault(Track => Track.Kind == TrackKind.Video && !Track.Locked && ClipAt(Track, PlayheadSeconds) is null
                && !Track.Clips.Any(Clip => Clip.Start < PlayheadSeconds + Config.AdjustmentSeconds && Clip.End > PlayheadSeconds)) ?? AddTrack(TrackKind.Video);
            TimelineClip Layer = new() { Kind = MediaKind.Adjustment, Name = "Adjustment", Start = PlayheadSeconds, OutPoint = Config.AdjustmentSeconds };
            Overwrite(Top, Layer);
            Select([Layer], Layer);
        });
        Status = "Added an adjustment layer. Its scale, position, rotation and opacity apply to everything below it";
    }

    public void GroupWithNext(Track Track)
    {
        int Index = Project.Tracks.IndexOf(Track);
        Track? Next = Project.Tracks.Skip(Index + 1).FirstOrDefault();
        if (Next is null)
        {
            Status = "There's no track below to group with";
            return;
        }

        string Name = Track.Group.Length > 0 ? Track.Group : Next.Group.Length > 0 ? Next.Group : $"Group {Project.Tracks.Select(Item => Item.Group).Where(Group => Group.Length > 0).Distinct().Count() + 1}";
        Checkpoint(() => (Track.Group, Next.Group) = (Name, Name));
        Status = $"{Track.Name} and {Next.Name} are in {Name}. Muting or locking one does all of them";
    }

    public void Ungroup(Track Track) => Checkpoint(() => Track.Group = "");

    public void SyncGroup(Track Source)
    {
        if (Source.Group.Length == 0)
        {
            return;
        }

        foreach (Track Member in Project.Tracks.Where(Track => Track != Source && Track.Group == Source.Group))
        {
            Member.Mute = Source.Mute;
            Member.Locked = Source.Locked;
            if (Member.Kind == Source.Kind)
            {
                Member.Solo = Source.Solo;
            }
        }
    }

    public void RippleMove(IReadOnlyList<(TimelineClip Clip, double OriginalStart)> Moved)
    {
        HashSet<TimelineClip> Set = [.. Moved.Select(Item => Item.Clip)];
        foreach (IGrouping<Track, (TimelineClip Clip, double OriginalStart)> Group in Moved.GroupBy(Item => TrackOf(Item.Clip)).ToList())
        {
            Track Track = Group.Key;
            List<(double Start, double Length)> Gaps = Group.Select(Item => (Item.OriginalStart, Item.Clip.Duration)).ToList();
            double Closed(double Time) => Time - Gaps.Sum(Gap => Math.Clamp(Time - Gap.Start, 0, Gap.Length));
            List<TimelineClip> Block = Group.Select(Item => Item.Clip).OrderBy(Clip => Clip.Start).ToList();
            double Target = Math.Max(0, Closed(Block[0].Start));
            foreach (TimelineClip Other in Track.Clips.Where(Other => !Set.Contains(Other)))
            {
                Other.Start = Closed(Other.Start);
            }

            foreach (TimelineClip Other in Track.Clips.Where(Other => !Set.Contains(Other) && Other.Start < Target - Config.EditPointTolerance && Other.End > Target + Config.EditPointTolerance).ToList())
            {
                TimelineClip Right = SplitClip(Other, Target);
                Right.LinkId = Guid.Empty;
                Track.Clips.Add(Right);
            }

            double Span = Block.Sum(Clip => Clip.Duration);
            foreach (TimelineClip Other in Track.Clips.Where(Other => !Set.Contains(Other) && Other.Start >= Target - Config.EditPointTolerance).ToList())
            {
                Other.Start += Span;
            }

            foreach (TimelineClip Clip in Block)
            {
                Clip.Start = Target;
                Target += Clip.Duration;
            }
        }

        NotifyTimelineChanged();
    }

    public void RemoveRange(double From, double To, bool Close)
    {
        if (To - From < Config.MinimumClipSeconds)
        {
            return;
        }

        Dictionary<Guid, Guid> Links = [];
        foreach (Track Track in Editable.ToList())
        {
            foreach (TimelineClip Clip in Track.Clips.Where(Clip => Clip.Start < To && Clip.End > From).ToList())
            {
                if (Clip.Start >= From && Clip.End <= To)
                {
                    Track.Clips.Remove(Clip);
                }
                else if (Clip.Start < From && Clip.End > To)
                {
                    TimelineClip Right = SplitClip(Clip, To);
                    Right.LinkId = Clip.IsLinked ? Links.TryGetValue(Clip.LinkId, out Guid Shared) ? Shared : Links[Clip.LinkId] = Guid.NewGuid() : Guid.Empty;
                    Clip.TrimTail(Clip.End - From);
                    Track.Clips.Add(Right);
                }
                else if (Clip.Start < From)
                {
                    Clip.TrimTail(Clip.End - From);
                }
                else
                {
                    Clip.TrimHead(To - Clip.Start);
                    Clip.Start = To;
                }
            }

            if (Close)
            {
                ShiftAfter([Track], To, From - To);
            }
        }
    }

    public void Lift(bool Close)
    {
        if (HasRange)
        {
            double From = Project.RangeIn!.Value;
            double To = Project.RangeOut!.Value;
            Checkpoint(() =>
            {
                RemoveRange(From, To, Close);
                Select([], null);
            });
            PlayheadSeconds = From;
            Status = Close ? "Extracted the marked range and closed the gap" : "Lifted the marked range";
            return;
        }

        if (SelectionSet.Count == 0)
        {
            Status = "Mark a range with I and O, or select clips, to lift or extract";
            return;
        }

        DeleteSelected(Close);
    }

    public Track TargetVideo => VideoTracks.FirstOrDefault(Track => Track.Target) ?? VideoTrack(0);

    public Track TargetAudio => AudioTracks.FirstOrDefault(Track => Track.Target) ?? AudioTrack(0);

    public void SetTarget(Track Chosen)
    {
        Checkpoint(() =>
        {
            foreach (Track Track in Project.Tracks.Where(Track => Track.Kind == Chosen.Kind))
            {
                Track.Target = Track == Chosen;
            }
        });
        Status = $"Source edits go to {Chosen.Name} now";
    }

    public void PlaceFromSource(SourceEdit Edit)
    {
        if (SourceAsset is not { } Asset || Asset.IsMissing)
        {
            Status = "Pick a clip in the media pool to edit it into the timeline";
            return;
        }

        bool Still = Asset.Kind == MediaKind.Image;
        double SourceIn = Still ? 0 : Asset.MarkIn ?? 0;
        double SourceOut = Still ? Config.DefaultImageSeconds : Asset.MarkOut ?? Asset.Duration;
        Track Target = Asset.Kind == MediaKind.Audio ? TargetAudio : TargetVideo;
        Track SoundTarget = TargetAudio;
        if (Target.Locked)
        {
            Status = $"Unlock {Target.Name} to edit into it";
            return;
        }

        double At = Project.RangeIn ?? PlayheadSeconds;
        double Speed = 1;
        TimelineClip? Under = ClipAt(Target, PlayheadSeconds);
        if (Edit is SourceEdit.Replace or SourceEdit.RippleOverwrite)
        {
            if (Under is null || !CanEdit(Under))
            {
                Status = $"Put the playhead over a clip on {Target.Name} to replace it";
                return;
            }

            At = Under.Start;
            if (Edit == SourceEdit.Replace)
            {
                SourceIn = Still || Asset.MarkIn is not null ? SourceIn : Math.Max(0, SourcePlayhead - (PlayheadSeconds - Under.Start));
                SourceOut = Still ? Under.Duration : Math.Min(Asset.Duration, SourceIn + Under.Duration);
            }
        }
        else if (Project.RangeIn is { } RangeIn && Project.RangeOut is { } RangeOut && !Still)
        {
            if (Edit == SourceEdit.FitToFill)
            {
                Speed = Math.Clamp((SourceOut - SourceIn) / (RangeOut - RangeIn), Config.MinimumSpeed, Config.MaximumSpeed);
            }
            else if (Asset.MarkOut is null)
            {
                SourceOut = Math.Min(Asset.Duration, SourceIn + RangeOut - RangeIn);
            }
        }
        else if (Edit == SourceEdit.FitToFill)
        {
            Status = "Mark a range on the timeline with I and O to fit the source into it";
            return;
        }

        double Length = (SourceOut - SourceIn) / Speed;
        if (Length < Config.MinimumClipSeconds)
        {
            Status = "The source in and out are too close together";
            return;
        }

        if (Edit == SourceEdit.Append)
        {
            At = new[] { Target, SoundTarget }.SelectMany(Track => Track.Clips).Select(Clip => Clip.End).DefaultIfEmpty(0).Max();
        }

        Checkpoint(() =>
        {
            if (Edit == SourceEdit.PlaceOnTop)
            {
                bool Free(Track Track) => !Track.Locked && !Track.Clips.Any(Clip => Clip.Start < At + Length && Clip.End > At);
                Target = Asset.Kind == MediaKind.Audio
                    ? AudioTracks.FirstOrDefault(Free) ?? AddTrack(TrackKind.Audio)
                    : VideoTracks.SkipWhile(Track => Track != Target).FirstOrDefault(Free) ?? AddTrack(TrackKind.Video);
                SoundTarget = AudioTracks.FirstOrDefault(Track => Track != Target && Free(Track)) ?? AddTrack(TrackKind.Audio);
            }

            TimelineClip? Replaced = null;
            if (Under is not null && Edit is SourceEdit.Replace or SourceEdit.RippleOverwrite)
            {
                Replaced = Under;
                List<TimelineClip> Gone = [Under, .. Partners(Under)];
                SoundTarget = Gone.Where(Clip => Clip.Kind == MediaKind.Audio).Select(TrackOf).FirstOrDefault() ?? SoundTarget;
                foreach (TimelineClip Clip in Gone)
                {
                    TrackOf(Clip).Clips.Remove(Clip);
                }

                if (Edit == SourceEdit.RippleOverwrite)
                {
                    ShiftAfter(Editable, Under.End, Length - Under.Duration);
                }
            }
            else if (Edit == SourceEdit.Insert)
            {
                InsertSpace(Editable, At, Length);
            }

            TimelineClip Placed = PlaceClip(Asset, Target, At, SourceIn, SourceOut, true, SoundTarget, Speed);
            if (Replaced is not null)
            {
                CopyAttributes(Replaced, Placed, [PasteGroup.Transform, PasteGroup.Effects, PasteGroup.Masks, PasteGroup.Compositing]);
            }

            Select([Placed], Placed);
        });
        PlayheadSeconds = At + Length;
        Status = Edit switch
        {
            SourceEdit.Insert => $"Inserted {Asset.Name} and pushed the rest along",
            SourceEdit.Replace => $"Replaced the shot with {Asset.Name}",
            SourceEdit.RippleOverwrite => $"Replaced the shot with {Asset.Name} and moved the rest to fit",
            SourceEdit.FitToFill => $"Fitted {Asset.Name} into the range at {Speed:0.##}× speed",
            SourceEdit.PlaceOnTop => $"Placed {Asset.Name} on {Target.Name}",
            SourceEdit.Append => $"Added {Asset.Name} to the end of {Target.Name}",
            _ => $"Overwrote {Timecode.Short(Length)} with {Asset.Name}"
        };
    }

    public void MatchFrame()
    {
        double Time = PlayheadSeconds;
        TimelineClip? Clip = SelectedClip is { Asset: not null } Picked && Picked.Start <= Time && Picked.End > Time ? Picked
            : Project.Tracks.Where(Track => !Track.Mute).Select(Track => ClipAt(Track, Time)).FirstOrDefault(Found => Found?.Asset is not null);
        if (Clip?.Asset is not { } Asset)
        {
            Status = "Put the playhead over a clip to find its source frame";
            return;
        }

        CurrentBin = Asset.Bin;
        SelectedAsset = Asset;
        Asset.MarkIn = Math.Min(Clip.InPoint, Clip.OutPoint);
        Asset.MarkOut = Math.Max(Clip.InPoint, Clip.OutPoint);
        SourcePlayhead = Clip.SourceTimeAt(Time - Clip.Start);
        OnPropertyChanged(nameof(SourceRangeLabel));
        Status = $"Matched {Clip.Name} at {Timecode.Short(SourcePlayhead)} in the source";
    }

    private static readonly Dictionary<PasteGroup, string[]> PasteProperties = new()
    {
        [PasteGroup.Transform] = ["Zoom", "Rotation", "OffsetX", "OffsetY", "Opacity", "AnchorX", "AnchorY", "Fit", "FocalX", "FocalY"],
        [PasteGroup.Compositing] = ["Blend", "Matte", "MotionBlur", "Shutter"],
        [PasteGroup.Speed] = ["Speed", "Reverse", "FrameBlend", "OpticalFlow", "PreservePitch"],
        [PasteGroup.Fades] = ["FadeInSeconds", "FadeOutSeconds", "FadeInCurve", "FadeOutCurve"],
        [PasteGroup.Sound] =
        [
            "Volume", "Pan", "LowEq", "MidEq", "HighEq", "HighPassHz", "LowPassHz", "NoiseGate", "NoiseGateThresholdDb", "Compressor", "CompressorThresholdDb",
            "CompressorRatio", "CompressorAttackMs", "CompressorReleaseMs", "CompressorMakeupDb", "Limiter", "LimiterCeilingDb", "Room", "VoiceIsolation", "VoiceModel", "DialogueLeveler"
        ],
        [PasteGroup.Text] = typeof(TimelineClip).GetProperties().Select(Property => Property.Name)
            .Where(Name => Name.StartsWith("Text", StringComparison.Ordinal) && Name != "Text" || Name is "FontFamily" or "FontSize" or "Outline").ToArray()
    };

    public bool CanPasteAttributes => Clipboard.Count > 0;

    public void PasteAttributes(IReadOnlyCollection<PasteGroup> Groups)
    {
        List<TimelineClip> Targets = SelectionSet.Where(CanEdit).ToList();
        if (Clipboard.Count == 0 || Targets.Count == 0 || Groups.Count == 0)
        {
            Status = Clipboard.Count == 0 ? "Copy a clip first, then select the clips to paste its attributes onto" : "Select the clips to paste onto";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Target in Targets)
            {
                TimelineClip From = Clipboard.Select(Item => Item.Clip).FirstOrDefault(Clip => Clip.Kind == Target.Kind) ?? Clipboard[0].Clip;
                CopyAttributes(From, Target, Groups);
                if (Groups.Contains(PasteGroup.Speed))
                {
                    Overwrite(TrackOf(Target), Target);
                }
            }
        });
        Status = $"Pasted {string.Join(", ", Groups.Select(Group => Controls.EnumLabelConverter.Words(Group).ToLowerInvariant()))} onto {Targets.Count} clip{(Targets.Count == 1 ? "" : "s")}";
    }

    internal static void CopyAttributes(TimelineClip From, TimelineClip To, IReadOnlyCollection<PasteGroup> Groups)
    {
        foreach (string Name in Groups.SelectMany(Group => PasteProperties.GetValueOrDefault(Group, [])))
        {
            PropertyInfo Property = typeof(TimelineClip).GetProperty(Name)!;
            Property.SetValue(To, Property.GetValue(From));
        }

        if (Groups.Contains(PasteGroup.Effects))
        {
            To.Effects = new ObservableCollection<ClipEffect>(From.Effects.Select(Effect => Effect.Copy()));
        }

        if (Groups.Contains(PasteGroup.Masks))
        {
            To.Masks = new ObservableCollection<ClipMask>(From.Masks.Select(Mask => Mask.Copy()));
        }

        if (Groups.Contains(PasteGroup.Keyframes))
        {
            To.Animation = new ObservableCollection<PropertyKeyframe>(From.Animation.Where(Key => Key.Time <= To.Duration));
            To.Expressions = new Dictionary<string, string>(From.Expressions);
        }
    }

    public void SelectFrom(bool Forward, bool ThisTrack)
    {
        double Time = PlayheadSeconds;
        Track? Only = ThisTrack ? SelectedClip is { } Clip ? TrackOf(Clip) : TargetVideo : null;
        List<TimelineClip> Found = Editable.Where(Track => Only is null || Track == Only).SelectMany(Track => Track.Clips)
            .Where(Clip => Forward ? Clip.End > Time + Config.EditPointTolerance : Clip.Start < Time - Config.EditPointTolerance).ToList();
        Select(Found, null, !ThisTrack);
        Status = Found.Count == 0 ? $"Nothing {(Forward ? "after" : "before")} the playhead" : $"Selected {Found.Count} clip{(Found.Count == 1 ? "" : "s")} {(Forward ? "from" : "up to")} the playhead";
    }

    public void SwapInto(TimelineClip Anchor, IReadOnlyList<(TimelineClip Clip, double OriginalStart)> Moved)
    {
        HashSet<TimelineClip> Moving = [.. Moved.Select(Item => Item.Clip)];
        double Nearest = TrackOf(Anchor).Clips.Where(Clip => !Moving.Contains(Clip)).SelectMany(Clip => new[] { Clip.Start, Clip.End }).Append(0).MinBy(Cut => Math.Abs(Cut - Anchor.Start));
        double Shift = Nearest - Anchor.Start;
        foreach (TimelineClip Clip in Moving)
        {
            Clip.Start += Shift;
        }

        RippleMove(Moved);
        Status = "Swapped the clip into its new place";
    }

    private (TimelineClip Left, TimelineClip Right, double Cut, bool Ripple)? Trimming;

    public bool DynamicTrim => Trimming is not null;

    public string DynamicTrimLabel => Trimming is { Ripple: true } ? "Ripple trim" : "Roll trim";

    public void ToggleDynamicTrim(bool Ripple)
    {
        if (Trimming is not null)
        {
            Trimming = null;
            OnPropertyChanged(nameof(DynamicTrim));
            Status = "Left dynamic trim";
            return;
        }

        double Time = PlayheadSeconds;
        Track? Track = SelectedClip is { } Clip ? TrackOf(Clip) : TargetVideo;
        TimelineClip[] Clips = [.. Track.Clips.OrderBy(Clip => Clip.Start)];
        (TimelineClip Left, TimelineClip Right)? Nearest = Clips.Zip(Clips.Skip(1))
            .Where(Pair => Math.Abs(Pair.First.End - Pair.Second.Start) < Config.EditPointTolerance * 10 && CanEdit(Pair.First))
            .OrderBy(Pair => Math.Abs(Pair.First.End - Time))
            .Select(Pair => ((TimelineClip, TimelineClip)?)(Pair.First, Pair.Second))
            .FirstOrDefault();
        if (Nearest is not { } Edit)
        {
            Status = "There's no cut on this track to trim";
            return;
        }

        Trimming = (Edit.Left, Edit.Right, Edit.Left.End, Ripple);
        PlayheadSeconds = Edit.Left.End;
        OnPropertyChanged(nameof(DynamicTrim));
        OnPropertyChanged(nameof(DynamicTrimLabel));
        Status = $"{DynamicTrimLabel}: J and L play, K or space sets the cut where you stop";
    }

    public void ApplyDynamicTrim()
    {
        if (Trimming is not { } Edit || Math.Abs(PlayheadSeconds - Edit.Cut) < Config.EditPointTolerance)
        {
            return;
        }

        double Delta = PlayheadSeconds - Edit.Cut;
        Checkpoint(() =>
        {
            if (Edit.Ripple)
            {
                double End = Edit.Left.End;
                double Highest = Edit.Left.SourceLimit == double.MaxValue || Edit.Left.IsFrozen || Edit.Left.Reverse ? double.MaxValue : (Edit.Left.SourceLimit - Edit.Left.OutPoint) / Edit.Left.Speed;
                Delta = Math.Clamp(Delta, Math.Min(Config.MinimumClipSeconds - Edit.Left.Duration, Highest), Highest);
                foreach (TimelineClip Clip in Partners(Edit.Left).Prepend(Edit.Left))
                {
                    Clip.TrimTail(-Delta);
                }

                ShiftAfter(Editable, End, Delta, [Edit.Left, .. Partners(Edit.Left)]);
            }
            else
            {
                Delta = Roll(Edit.Left, Edit.Right, Delta);
                foreach (TimelineClip Left in Partners(Edit.Left))
                {
                    if (Partners(Edit.Right).FirstOrDefault(Right => TrackOf(Right) == TrackOf(Left) && Math.Abs(Right.Start - Left.End) < Config.EditPointTolerance * 10) is { } Right)
                    {
                        Roll(Left, Right, Delta);
                    }
                }
            }
        });
        Trimming = Edit with { Cut = Edit.Left.End };
        PlayheadSeconds = Edit.Left.End;
        Status = $"{DynamicTrimLabel}: moved the cut {Timecode.Short(Math.Abs(Delta))} {(Delta > 0 ? "later" : "earlier")}";
    }

    public bool Loop
    {
        get;
        set
        {
            if (SetField(ref field, value))
            {
                Status = value ? HasRange ? "Looping the marked range" : "Looping the whole timeline" : "Loop off";
            }
        }
    }

    public (double From, double To) LoopSpan => HasRange && !SourceMode ? (Project.RangeIn!.Value, Project.RangeOut!.Value) : (0, ViewerDuration);

    public void MarkSource(bool In)
    {
        if (SourceAsset is not { } Asset)
        {
            return;
        }

        if (In)
        {
            Asset.MarkIn = SourcePlayhead;
            if (Asset.MarkOut <= SourcePlayhead)
            {
                Asset.MarkOut = null;
            }
        }
        else
        {
            Asset.MarkOut = SourcePlayhead;
            if (Asset.MarkIn >= SourcePlayhead)
            {
                Asset.MarkIn = null;
            }
        }

        OnPropertyChanged(nameof(SourceRangeLabel));
    }

    public void RippleTrimToPlayhead(bool Head)
    {
        double Time = PlayheadSeconds;
        List<TimelineClip> Under = Editable.Select(Track => ClipAt(Track, Time)).OfType<TimelineClip>()
            .Where(Clip => Time - Clip.Start > Config.EditPointTolerance && Clip.End - Time > Config.EditPointTolerance).ToList();
        if (Under.Count == 0)
        {
            Status = "Put the playhead inside a clip to trim it";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Under)
            {
                Track Track = TrackOf(Clip);
                if (Head)
                {
                    double Removed = Time - Clip.Start;
                    double Start = Clip.Start;
                    Clip.TrimHead(Removed);
                    ShiftAfter([Track], Time, -Removed, [Clip]);
                    Clip.Start = Start;
                }
                else
                {
                    double End = Clip.End;
                    Clip.TrimTail(End - Time);
                    ShiftAfter([Track], End, Time - End);
                }
            }
        });
        if (Head)
        {
            PlayheadSeconds = Under.Min(Clip => Clip.Start);
        }

        Status = Head ? "Trimmed the start to the playhead and closed the gap" : "Trimmed the end to the playhead and closed the gap";
    }

    public void ExtendEditToPlayhead()
    {
        double Time = PlayheadSeconds;
        Track? Track = SelectedClip is { } Clip ? TrackOf(Clip) : VideoTracks.FirstOrDefault(Lane => Lane.Clips.Count > 0);
        if (Track is null || Track.Locked)
        {
            return;
        }

        TimelineClip[] Clips = [.. Track.Clips.OrderBy(Clip => Clip.Start)];
        (TimelineClip Left, TimelineClip Right)? Nearest = Clips.Zip(Clips.Skip(1))
            .Where(Pair => Math.Abs(Pair.First.End - Pair.Second.Start) < Config.EditPointTolerance * 10)
            .OrderBy(Pair => Math.Abs(Pair.First.End - Time))
            .Select(Pair => ((TimelineClip, TimelineClip)?)(Pair.First, Pair.Second))
            .FirstOrDefault();
        if (Nearest is not { } Cut)
        {
            Status = "There's no cut on this track to move";
            return;
        }

        Checkpoint(() => Roll(Cut.Left, Cut.Right, Time - Cut.Left.End));
        Status = "Rolled the cut to the playhead";
    }

    public double Roll(TimelineClip Left, TimelineClip Right, double Delta)
    {
        double Lowest = -(Left.Duration - Config.MinimumClipSeconds);
        double Highest = Right.Duration - Config.MinimumClipSeconds;
        if (Left.SourceLimit != double.MaxValue && !Left.Reverse && !Left.IsFrozen)
        {
            Highest = Math.Min(Highest, (Left.SourceLimit - Left.OutPoint) / Left.Speed);
        }

        if (Right.SourceLimit != double.MaxValue && !Right.Reverse && !Right.IsFrozen)
        {
            Lowest = Math.Max(Lowest, -Right.InPoint / Right.Speed);
        }

        Delta = Math.Clamp(Delta, Lowest, Math.Max(Lowest, Highest));
        Left.TrimTail(-Delta);
        Right.TrimHead(Delta);
        Right.Start += Delta;
        return Delta;
    }

    public void Nudge(int Frames)
    {
        List<TimelineClip> Moving = SelectionSet.Where(CanEdit).ToList();
        if (Moving.Count == 0)
        {
            return;
        }

        double Delta = Math.Max(Frames * FrameSeconds, -Moving.Min(Clip => Clip.Start));
        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Moving)
            {
                Clip.Start += Delta;
            }

            foreach (TimelineClip Clip in Moving)
            {
                Overwrite(TrackOf(Clip), Clip);
            }
        });
    }

    public void Slip(int Frames)
    {
        List<TimelineClip> Clips = SelectionSet.Where(Clip => CanEdit(Clip) && Clip.SourceLimit != double.MaxValue && !Clip.IsFrozen).ToList();
        if (Clips.Count == 0)
        {
            Status = "Select a video or audio clip to slip";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Clips)
            {
                SlipBy(Clip, Frames * FrameSeconds * Clip.Speed);
            }
        });
    }

    public static void SlipBy(TimelineClip Clip, double SourceDelta)
    {
        double Span = Clip.OutPoint - Clip.InPoint;
        double In = Math.Clamp(Clip.InPoint + SourceDelta, 0, Math.Max(0, Clip.SourceLimit - Span));
        if (In > Clip.InPoint)
        {
            Clip.OutPoint = In + Span;
            Clip.InPoint = In;
        }
        else
        {
            Clip.InPoint = In;
            Clip.OutPoint = In + Span;
        }
    }

    public void Slide(int Frames)
    {
        List<TimelineClip> Clips = SelectionSet.Where(CanEdit).ToList();
        if (Clips.Count == 0)
        {
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Clips)
            {
                SlideBy(Clip, Frames * FrameSeconds);
            }
        });
    }

    public double SlideBy(TimelineClip Clip, double Delta)
    {
        Track Track = TrackOf(Clip);
        TimelineClip? Before = Track.Clips.Where(Other => Other != Clip && Math.Abs(Other.End - Clip.Start) < 0.001).FirstOrDefault();
        TimelineClip? After = Track.Clips.Where(Other => Other != Clip && Math.Abs(Other.Start - Clip.End) < 0.001).FirstOrDefault();
        double Lowest = -Clip.Start;
        double Highest = double.MaxValue;
        if (Before is not null)
        {
            Lowest = Math.Max(Lowest, -(Before.Duration - Config.MinimumClipSeconds));
            if (Before.SourceLimit != double.MaxValue && !Before.Reverse && !Before.IsFrozen)
            {
                Highest = Math.Min(Highest, (Before.SourceLimit - Before.OutPoint) / Before.Speed);
            }
        }

        if (After is not null)
        {
            Highest = Math.Min(Highest, After.Duration - Config.MinimumClipSeconds);
            if (After.SourceLimit != double.MaxValue && !After.Reverse && !After.IsFrozen)
            {
                Lowest = Math.Max(Lowest, -After.InPoint / After.Speed);
            }
        }

        Delta = Math.Clamp(Delta, Lowest, Math.Max(Lowest, Highest));
        Before?.TrimTail(-Delta);
        Clip.Start += Delta;
        if (After is not null)
        {
            After.TrimHead(Delta);
            After.Start += Delta;
        }

        return Delta;
    }

    public void TrimSelection(bool Head, int Frames)
    {
        List<TimelineClip> Clips = SelectionSet.Where(CanEdit).ToList();
        if (Clips.Count == 0)
        {
            return;
        }

        double Delta = Frames * FrameSeconds;
        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Clips)
            {
                double End = Clip.End;
                double Room = Math.Max(0, Clip.Duration - Config.MinimumClipSeconds);
                double Allowed = Math.Clamp(Delta, -Room, Room);
                if (Head)
                {
                    Clip.TrimHead(-Allowed);
                    Clip.Start -= Allowed;
                }
                else
                {
                    Clip.TrimTail(-Allowed);
                    if (Magnetic)
                    {
                        ShiftAfter([TrackOf(Clip)], End, Clip.End - End, [Clip]);
                    }
                }
            }
        });
    }

    public void SetSpeed(double Speed)
    {
        List<TimelineClip> Clips = SelectionSet.Where(Clip => CanEdit(Clip) && Clip.Kind is MediaKind.Video or MediaKind.Audio).ToList();
        if (Clips.Count == 0)
        {
            Status = "Select a video or audio clip to change its speed";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Clips)
            {
                double End = Clip.End;
                Clip.Speed = Speed;
                if (Magnetic)
                {
                    ShiftAfter([TrackOf(Clip)], End, Clip.End - End, [Clip]);
                }
                else
                {
                    Overwrite(TrackOf(Clip), Clip);
                }
            }
        });
        Status = $"Speed {Speed.ToString("0.##", CultureInfo.InvariantCulture)}×";
    }

    public void ToggleReverse()
    {
        List<TimelineClip> Clips = SelectionSet.Where(Clip => CanEdit(Clip) && Clip.Kind is MediaKind.Video or MediaKind.Audio).ToList();
        if (Clips.Count == 0)
        {
            return;
        }

        bool Reverse = !Clips.All(Clip => Clip.Reverse);
        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Clips)
            {
                Clip.Reverse = Reverse;
            }
        });
        Status = Reverse ? "Playing backwards" : "Playing forwards";
    }

    public void AddFreezeFrame()
    {
        double Time = PlayheadSeconds;
        TimelineClip? Clip = SelectedClip is { Kind: MediaKind.Video } Picked && Picked.Start <= Time && Picked.End > Time ? Picked
            : VideoTracks.Select(Track => ClipAt(Track, Time)).FirstOrDefault(Candidate => Candidate is { Kind: MediaKind.Video });
        if (Clip is null || !CanEdit(Clip))
        {
            Status = "Put the playhead over a video clip to freeze it";
            return;
        }

        Checkpoint(() =>
        {
            double Source = Clip.SourceTimeAt(Time - Clip.Start);
            InsertSpace(Editable, Time, Config.FreezeSeconds);
            TimelineClip Hold = Clip.Clone();
            Hold.LinkId = Guid.Empty;
            Hold.Animation.Clear();
            Hold.Transition = TransitionKind.None;
            (Hold.FadeInSeconds, Hold.FadeOutSeconds) = (0, 0);
            (Hold.InPoint, Hold.OutPoint, Hold.Speed, Hold.Reverse) = (Source, Source + FrameSeconds, 1, false);
            Hold.HoldSeconds = Config.FreezeSeconds;
            Hold.Start = Time;
            Hold.Name = $"{Clip.Name} (freeze)";
            TrackOf(Clip).Clips.Add(Hold);
            Select([Hold], Hold);
        });
        Status = $"Added a {Config.FreezeSeconds:0} second freeze frame";
    }

    public IEnumerable<PropertyKeyframe> SelectedAnimation => SelectedClip is { } Clip ? Clip.Animation.OrderBy(Key => Key.Property).ThenBy(Key => Key.Time).ToList() : [];

    public bool IsAnimated(string Property) => SelectedClip?.Animation.Any(Key => Key.Property == Property) == true;

    public KeyMark KeyMarkOf(string Property)
    {
        if (SelectedClip is not { } Clip || Clip.KeysFor(Property) is not { Length: > 0 } Keys)
        {
            return KeyMark.None;
        }

        double Local = Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        return Keys.Any(Key => Math.Abs(Key.Time - Local) < FrameSeconds / 2) ? KeyMark.OnKey : KeyMark.Animated;
    }

    public void ToggleKeyframe(string Property)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return;
        }

        double Local = Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        PropertyKeyframe? Existing = Clip.Animation.FirstOrDefault(Key => Key.Property == Property && Math.Abs(Key.Time - Local) < FrameSeconds / 2);
        Checkpoint(() =>
        {
            if (Existing is not null)
            {
                Clip.Animation.Remove(Existing);
            }
            else
            {
                Clip.Animation.Add(new PropertyKeyframe(Property, Local, Read(Clip, Property)));
            }
        });
        OnPropertyChanged(nameof(SelectedAnimation));
        Status = Existing is null ? $"Added a {Label(Property)} keyframe" : $"Removed the {Label(Property)} keyframe";
    }

    public void ClearAnimation(string Property)
    {
        if (SelectedClip is not { } Clip)
        {
            return;
        }

        Checkpoint(() =>
        {
            foreach (PropertyKeyframe Key in Clip.Animation.Where(Key => Key.Property == Property).ToList())
            {
                Clip.Animation.Remove(Key);
            }
        });
        OnPropertyChanged(nameof(SelectedAnimation));
    }

    public void CopyKeyframes()
    {
        List<PropertyKeyframe> Keys = SelectedKeyframes.Count > 0 ? [.. SelectedKeyframes] : [.. SelectedClip?.Animation ?? []];
        CopiedKeyframes.Clear();
        if (Keys.Count == 0)
        {
            return;
        }

        double First = Keys.Min(Key => Key.Time);
        CopiedKeyframes.AddRange(Keys.Select(Key => Key with { Time = Key.Time - First }));
        Status = $"Copied {Keys.Count} keyframe{(Keys.Count == 1 ? "" : "s")}";
    }

    public void PasteKeyframes(string? OntoProperty = null)
    {
        if (CopiedKeyframes.Count == 0 || SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return;
        }

        double Local = Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        Checkpoint(() =>
        {
            foreach (PropertyKeyframe Key in CopiedKeyframes)
            {
                PropertyKeyframe Pasted = Key with { Time = Key.Time + Local, Property = OntoProperty ?? Key.Property };
                foreach (PropertyKeyframe Clash in Clip.Animation.Where(Other => Other.Property == Pasted.Property && Math.Abs(Other.Time - Pasted.Time) < 1e-4).ToList())
                {
                    Clip.Animation.Remove(Clash);
                }

                Clip.Animation.Add(Pasted);
            }
        });
        OnPropertyChanged(nameof(SelectedAnimation));
        Status = $"Pasted {CopiedKeyframes.Count} keyframe{(CopiedKeyframes.Count == 1 ? "" : "s")}";
    }

    public void TransformKeyframes(double Scale, double Offset, bool Reverse)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return;
        }

        List<PropertyKeyframe> Keys = SelectedKeyframes.Count > 0 ? [.. SelectedKeyframes] : [.. Clip.Animation];
        if (Keys.Count == 0)
        {
            return;
        }

        double First = Keys.Min(Key => Key.Time);
        double Last = Keys.Max(Key => Key.Time);
        List<PropertyKeyframe> Changed = [];
        Checkpoint(() =>
        {
            foreach (PropertyKeyframe Key in Keys)
            {
                double Time = Reverse ? First + Last - Key.Time : First + (Key.Time - First) * Scale;
                PropertyKeyframe Moved = Key with { Time = Math.Max(0, Time + Offset) };
                Clip.Animation.Remove(Key);
                Clip.Animation.Add(Moved);
                Changed.Add(Moved);
            }
        });
        SelectedKeyframes.Clear();
        foreach (PropertyKeyframe Key in Changed)
        {
            SelectedKeyframes.Add(Key);
        }

        OnPropertyChanged(nameof(SelectedAnimation));
    }

    public void DeleteKeyframes()
    {
        if (SelectedClip is not { } Clip || SelectedKeyframes.Count == 0)
        {
            return;
        }

        List<PropertyKeyframe> Keys = [.. SelectedKeyframes];
        Checkpoint(() =>
        {
            foreach (PropertyKeyframe Key in Keys)
            {
                Clip.Animation.Remove(Key);
            }
        });
        SelectedKeyframes.Clear();
        OnPropertyChanged(nameof(SelectedAnimation));
    }

    public bool ApplyExpression(string Property, string Text)
    {
        Text = Text.Trim();
        if (Text.Length < 2 || "+-*/".IndexOf(Text[0]) < 0 || !double.TryParse(Text[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out double Operand))
        {
            return false;
        }

        List<TimelineClip> Clips = SelectionSet.Count > 0 ? [.. SelectionSet.Where(CanEdit)] : [];
        if (!TimelineClip.IsScoped(Property) && typeof(TimelineClip).GetProperty(Property)?.PropertyType != typeof(double) || Clips.Count == 0)
        {
            return false;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Clips.Where(Clip => Applies(Clip, Property)))
            {
                double Value = Clip.Get(Property);
                Write(Clip, Property, Text[0] switch
                {
                    '+' => Value + Operand,
                    '-' => Value - Operand,
                    '*' => Value * Operand,
                    _ => Operand == 0 ? Value : Value / Operand
                });
            }
        });
        return true;
    }

    public void ResetProperty(string Property)
    {
        PropertyInfo? Info = typeof(TimelineClip).GetProperty(Property);
        if (Info is null && !TimelineClip.IsScoped(Property) || SelectionSet.Count == 0)
        {
            return;
        }

        object? Default = Info?.GetValue(new TimelineClip { Kind = SelectedClip?.Kind ?? MediaKind.Video });
        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in SelectionSet.Where(Clip => CanEdit(Clip) && Applies(Clip, Property)))
            {
                Syncing = true;
                if (Info is null)
                {
                    Clip.Set(Property, ScopedDefault(Clip, Property));
                }
                else
                {
                    Info.SetValue(Clip, Default);
                }

                Syncing = false;
                foreach (PropertyKeyframe Key in Clip.Animation.Where(Key => Key.Property == Property).ToList())
                {
                    Clip.Animation.Remove(Key);
                }
            }
        });
        OnPropertyChanged(nameof(SelectedAnimation));
        Status = $"Reset {Label(Property)}";
    }

    public AnimatedValues Animated { get; }

    internal double AnimatedGet(string Property)
    {
        if (SelectedClip is not { } Clip)
        {
            return 0;
        }

        return Clip.ValueAt(Property, Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration), Clip.Get(Property));
    }

    internal void AnimatedSet(string Property, double Value)
    {
        if (SelectedClip is not { } Primary)
        {
            return;
        }

        foreach (TimelineClip Clip in SelectionSet.Where(Clip => (Clip == Primary || Applies(Clip, Property)) && CanEdit(Clip)).ToList())
        {
            Write(Clip, Property, Value);
        }

        PropagateScoped(Property);
        Animated.Refresh();
    }

    public static string Label(string Property) => Property switch
    {
        _ when TimelineClip.IsScoped(Property) => Property.Split(':')[^1].ToLowerInvariant(),
        "OffsetX" => "horizontal position",
        "OffsetY" => "vertical position",
        "PositionX" => "horizontal position",
        "PositionY" => "vertical position",
        "TextOpacity" => "text opacity",
        "FontSize" => "text size",
        "LowEq" => "low EQ",
        "MidEq" => "mid EQ",
        "HighEq" => "high EQ",
        "HighPassHz" => "high-pass",
        "LowPassHz" => "low-pass",
        "Zoom" => "scale",
        _ => Property.ToLowerInvariant()
    };

    private void Watch(TimelineClip? Clip)
    {
        if (Watched is not null)
        {
            Watched.PropertyChanged -= PrimaryChanged;
        }

        Watched = Clip;
        if (Clip is not null)
        {
            Clip.PropertyChanged += PrimaryChanged;
        }

        RebuildLook();
        RebuildMotion();
        Animated.Refresh();
    }

    private void PrimaryChanged(object? Sender, PropertyChangedEventArgs Event)
    {
        if (Syncing || Sender is not TimelineClip Clip || Event.PropertyName is not { } Property || !SharedProperties.Contains(Property))
        {
            if (Event.PropertyName is "Animation" or "Start" or "InPoint" or "OutPoint")
            {
                Animated.Refresh();
            }

            return;
        }

        Animated.Refresh();

        PropertyInfo Info = typeof(TimelineClip).GetProperty(Property)!;
        object? Value = Info.GetValue(Clip);
        Syncing = true;
        try
        {
            foreach (TimelineClip Other in SelectionSet.Where(Other => Other != Clip && CanEdit(Other) && Applies(Other, Property)))
            {
                Info.SetValue(Other, Value);
            }
        }
        finally
        {
            Syncing = false;
        }
    }

    private void Upsert(TimelineClip Clip, string Property, double Value)
    {
        double Local = Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        PropertyKeyframe? Existing = Clip.Animation.FirstOrDefault(Key => Key.Property == Property && Math.Abs(Key.Time - Local) < FrameSeconds / 2);
        if (Existing is not null)
        {
            Clip.Animation[Clip.Animation.IndexOf(Existing)] = Existing with { Value = Value };
        }
        else
        {
            Clip.Animation.Add(new PropertyKeyframe(Property, Local, Value));
        }

        OnPropertyChanged(nameof(SelectedAnimation));
        Animated.Refresh();
    }

    internal static bool Applies(TimelineClip Clip, string Property) => Property switch
    {
        _ when TimelineClip.IsScoped(Property) => Clip.Effects.Any(Effect => Property.Contains(Effect.Id.ToString("N"), StringComparison.Ordinal))
            || Clip.Masks.Any(Mask => Property.Contains(Mask.Id.ToString("N"), StringComparison.Ordinal)),
        "Volume" or "Pan" or "LowEq" or "MidEq" or "HighEq" or "Room" or "HighPassHz" or "LowPassHz" or "CrossfadeSeconds" or "CrossfadeCurve" or "NoiseGate" or "NoiseGateThresholdDb"
            or "Compressor" or "CompressorThresholdDb" or "CompressorRatio" or "CompressorAttackMs" or "CompressorReleaseMs" or "CompressorMakeupDb" or "Limiter"
            or "LimiterCeilingDb" or "PreservePitch" => Clip.Kind == MediaKind.Audio,
        "Rotation" => Clip.IsVisual || Clip.Kind == MediaKind.Text,
        "Fit" or "Zoom" or "Opacity" or "OffsetX" or "OffsetY" or "Transition" or "TransitionSeconds" or "FrameBlend" => Clip.IsVisual,
        "Speed" or "Reverse" => Clip.Kind is MediaKind.Video or MediaKind.Audio,
        "PositionX" or "PositionY" or "TextOpacity" or "FontSize" or "FontFamily" or "TextColor" or "TextBold" or "TextItalic" or "TextAlignment" or "TextBackground"
            or "TextBackgroundColor" or "TextBackgroundOpacity" or "TextPadding" or "TextOutline" or "Outline" => Clip.Kind == MediaKind.Text,
        _ when Property.StartsWith("Text", StringComparison.Ordinal) && Property != "Text" => Clip.Kind == MediaKind.Text,
        _ => true
    };

    private static double Read(TimelineClip Clip, string Property) => Clip.Get(Property);

    private void Write(TimelineClip Clip, string Property, double Value)
    {
        Syncing = true;
        try
        {
            if (Clip.Animation.Any(Key => Key.Property == Property))
            {
                double Before = Clip.Get(Property);
                Clip.Set(Property, Value);
                double Clamped = Clip.Get(Property);
                Clip.Set(Property, Before);
                Upsert(Clip, Property, Clamped);
            }
            else
            {
                Clip.Set(Property, Value);
            }
        }
        finally
        {
            Syncing = false;
        }
    }
}

public enum KeyMark
{
    None,
    Animated,
    OnKey
}

public sealed record TimelineEntry(Guid Id, string Name, bool IsOpen)
{
    public override string ToString() => Name;
}

public sealed class AnimatedValues(MainViewModel Owner) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public double this[string Property]
    {
        get => Owner.AnimatedGet(Property);
        set => Owner.AnimatedSet(Property, value);
    }

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
}

public enum SourceEdit
{
    Insert,
    Overwrite,
    Replace,
    FitToFill,
    PlaceOnTop,
    Append,
    RippleOverwrite
}

public enum PasteGroup
{
    Transform,
    Effects,
    Masks,
    Compositing,
    Speed,
    Fades,
    Sound,
    Text,
    Keyframes
}
