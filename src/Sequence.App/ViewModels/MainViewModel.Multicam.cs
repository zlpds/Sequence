using System.Collections.ObjectModel;
using Sequence.App.Models;

namespace Sequence.App.ViewModels;

public sealed record AngleCell(int Number, string Name, double X, double Y, double Width, double Height, bool IsLive);

public sealed partial class MainViewModel
{
    private bool MulticamViewValue;

    public bool MulticamView
    {
        get => MulticamViewValue;
        set
        {
            if (SetField(ref MulticamViewValue, value))
            {
                OnPropertyChanged(nameof(AngleCells));
            }
        }
    }

    public bool HasMulticam => Project.Multicams.Count > 0 && Project.AllClips.Any(IsMulticam);

    public bool IsMulticam(TimelineClip? Clip) => Clip is { Kind: MediaKind.Sequence } && Project.Multicams.Contains(Clip.SequenceId);

    public bool IsMulticamSelected => IsMulticam(SelectedClip);

    public TimelineClip? MulticamAt(double Time) =>
        Project.Tracks.Where(Track => Track.Kind == TrackKind.Video && !Track.Mute).Select(Track => ClipAt(Track, Time)).FirstOrDefault(IsMulticam);

    public static List<Track> AngleTracks(IEnumerable<Track> Inner) => Inner.Where(Track => Track.Kind == TrackKind.Video).Reverse().ToList();

    public static List<Track> SoundAngles(IEnumerable<Track> Inner) => Inner.Where(Track => Track.Kind == TrackKind.Audio).ToList();

    public IReadOnlyList<string> AngleNames => SelectedClip is { } Clip && IsMulticam(Clip) && Project.TracksOf(Clip.SequenceId) is { } Inner
        ? AngleTracks(Inner).Select((Track, Index) => $"{Index + 1}  {Track.Clips.FirstOrDefault()?.Name ?? Track.Name}").ToList()
        : [];

    public IReadOnlyList<string> SoundAngleNames => SelectedClip is { } Clip && IsMulticam(Clip) && Project.TracksOf(Clip.SequenceId) is { } Inner
        ? ["Follows the picture", .. SoundAngles(Inner).Select((Track, Index) => $"{Index + 1}  {Track.Clips.FirstOrDefault()?.Name ?? Track.Name}")]
        : [];

    public int SelectedSoundAngle
    {
        get => SelectedClip?.AudioAngle + 1 ?? 0;
        set
        {
            if (SelectedClip is { } Clip && IsMulticam(Clip) && Clip.AudioAngle != value - 1)
            {
                Checkpoint(() => Clip.AudioAngle = value - 1);
                OnPropertyChanged();
            }
        }
    }

    public int SelectedAngle
    {
        get => SelectedClip?.Angle ?? 0;
        set
        {
            if (SelectedClip is { } Clip && IsMulticam(Clip) && Clip.Angle != value && value >= 0)
            {
                Checkpoint(() => Clip.Angle = value);
                OnPropertyChanged();
            }
        }
    }

    public async Task MakeMulticamAsync(bool SyncFirst)
    {
        List<TimelineClip> Chosen = SelectionSet.Where(CanEdit).Where(Clip => Clip.Kind is MediaKind.Video or MediaKind.Audio).ToList();
        if (Chosen.Count(Clip => Clip.Kind == MediaKind.Video) < 2)
        {
            Status = "Select two or more camera angles to make a multicam clip";
            return;
        }

        if (SyncFirst)
        {
            await SyncByAudioAsync();
        }

        List<TimelineClip> Pictures = Chosen.Where(Clip => Clip.Kind == MediaKind.Video).OrderBy(Clip => VideoTracks.ToList().IndexOf(TrackOf(Clip))).ThenBy(Clip => Clip.Start).ToList();
        List<TimelineClip?> Sounds = [.. Pictures.Select(Picture => Chosen.FirstOrDefault(Clip => Clip.Kind == MediaKind.Audio && Clip.IsLinked && Clip.LinkId == Picture.LinkId)),
            .. Chosen.Where(Clip => Clip.Kind == MediaKind.Audio && !Pictures.Any(Picture => Picture.IsLinked && Picture.LinkId == Clip.LinkId))];
        List<TimelineClip> Everything = [.. Pictures, .. Sounds.OfType<TimelineClip>()];
        double From = Everything.Min(Clip => Clip.Start);
        double To = Everything.Max(Clip => Clip.End);
        int Number = Project.Multicams.Count + 1;
        SequenceState Angles = new() { Name = $"Multicam {Number}", Tracks = [] };
        TimelineClip Multicam = new() { Kind = MediaKind.Sequence, Name = Angles.Name, SequenceId = Angles.Id, Start = From, OutPoint = To - From, Fit = FitMode.Fit };
        Track Home = TrackOf(Pictures[0]);
        Checkpoint(() =>
        {
            for (int Index = Pictures.Count - 1; Index >= 0; Index--)
            {
                Angles.Tracks.Add(Holding($"V{Index + 1}", TrackKind.Video, Pictures[Index]));
            }

            for (int Index = 0; Index < Sounds.Count; Index++)
            {
                Angles.Tracks.Add(Holding($"A{Index + 1}", TrackKind.Audio, Sounds[Index]));
            }

            foreach (TimelineClip Clip in Everything)
            {
                TrackOf(Clip).Clips.Remove(Clip);
                Clip.Start -= From;
                Clip.LinkId = Guid.Empty;
            }

            Project.Sequences.Add(Angles);
            Project.Multicams.Add(Angles.Id);
            Overwrite(Home, Multicam);
            Select([Multicam], Multicam);
        });
        OnPropertyChanged(nameof(Timelines));
        OnPropertyChanged(nameof(HasMulticam));
        Status = $"Made {Angles.Name} with {Pictures.Count} angles. Press 1 to {Math.Min(9, Pictures.Count)} to cut between them";

        static Track Holding(string Name, TrackKind Kind, TimelineClip? Clip)
        {
            Track Lane = new() { Name = Name, Kind = Kind };
            if (Clip is not null)
            {
                Lane.Clips.Add(Clip);
            }

            return Lane;
        }
    }

    public void SwitchAngle(int Angle, bool Cut = true)
    {
        double Time = PlayheadSeconds;
        if (MulticamAt(Time) is not { } Clip || Project.TracksOf(Clip.SequenceId) is not { } Inner)
        {
            Status = "Put the playhead over a multicam clip to cut between its angles";
            return;
        }

        if (Angle >= AngleTracks(Inner).Count || !CanEdit(Clip) || Clip.Angle == Angle)
        {
            return;
        }

        Checkpoint(() =>
        {
            TimelineClip Live = Clip;
            if (Cut && Time - Clip.Start > FrameSeconds / 2 && Clip.End - Time > FrameSeconds / 2)
            {
                Live = SplitClip(Clip, Time);
                Live.LinkId = Guid.Empty;
                TrackOf(Clip).Clips.Add(Live);
            }

            Live.Angle = Angle;
            TimelineClip? Next = TrackOf(Live).Clips.FirstOrDefault(Other => Other != Live && IsMulticam(Other) && Other.SequenceId == Live.SequenceId
                && Math.Abs(Other.Start - Live.End) < Config.EditPointTolerance * 10 && Other.Angle == Angle && Other.AudioAngle == Live.AudioAngle
                && Math.Abs(Other.InPoint - Live.OutPoint) < Config.EditPointTolerance * 10 && Other.Speed == Live.Speed && Other.Effects.Count == 0 && Live.Effects.Count == 0);
            if (Next is not null)
            {
                TrackOf(Next).Clips.Remove(Next);
                Live.OutPoint = Next.OutPoint;
            }
        });
        OnPropertyChanged(nameof(AngleCells));
        Status = Cut ? $"Cut to angle {Angle + 1}" : $"Switched this shot to angle {Angle + 1}";
    }

    public IReadOnlyList<AngleCell> AngleCells
    {
        get
        {
            if (!MulticamView || MulticamAt(PlayheadSeconds) is not { } Clip || Project.TracksOf(Clip.SequenceId) is not { } Inner)
            {
                return [];
            }

            List<Track> Angles = AngleTracks(Inner);
            (int Columns, int Rows) = GridOf(Angles.Count);
            double Width = Project.CanvasWidth / (double)Columns;
            double Height = Project.CanvasHeight / (double)Rows;
            return Angles.Select((Track, Index) => new AngleCell(Index + 1, Track.Clips.FirstOrDefault()?.Name ?? Track.Name,
                Index % Columns * Width, Index / Columns * Height, Width, Height, Index == Clip.Angle)).ToList();
        }
    }

    private (Guid Clip, int Angle) ShownAngle;

    private void RefreshAngles()
    {
        (Guid, int) Now = MulticamAt(PlayheadSeconds) is { } Clip ? (Clip.Id, Clip.Angle) : default;
        if (Now != ShownAngle)
        {
            ShownAngle = Now;
            OnPropertyChanged(nameof(AngleCells));
        }
    }

    public void PickAngleAt(double X, double Y)
    {
        if (AngleCells.FirstOrDefault(Cell => X >= Cell.X && X < Cell.X + Cell.Width && Y >= Cell.Y && Y < Cell.Y + Cell.Height) is { } Cell)
        {
            SwitchAngle(Cell.Number - 1);
        }
    }

    private static (int Columns, int Rows) GridOf(int Count)
    {
        int Columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(Count)));
        return (Columns, Math.Max(1, (int)Math.Ceiling(Count / (double)Columns)));
    }

    public ProjectState? MulticamGrid()
    {
        if (MulticamAt(PlayheadSeconds) is not { } Clip || Project.TracksOf(Clip.SequenceId) is not { } Inner)
        {
            return null;
        }

        int Count = AngleTracks(Inner).Count;
        (int Columns, int Rows) = GridOf(Count);
        double Scale = 1.0 / Math.Max(Columns, Rows);
        ProjectState Grid = new()
        {
            CanvasWidth = Project.CanvasWidth,
            CanvasHeight = Project.CanvasHeight,
            FramesPerSecond = Project.FramesPerSecond,
            Assets = Project.Assets,
            Sequences = Project.Sequences,
            Multicams = Project.Multicams,
            OpenSequenceId = Project.OpenSequenceId,
            PreviewQuality = Project.PreviewQuality,
            UseProxies = Project.UseProxies,
            Tracks = []
        };
        double Origin = Clip.Start - Clip.InPoint / Math.Max(1e-9, Clip.Speed);
        for (int Angle = Count - 1; Angle >= 0; Angle--)
        {
            Track Lane = new() { Name = $"V{Angle + 1}", Kind = TrackKind.Video };
            Lane.Clips.Add(new TimelineClip
            {
                Kind = MediaKind.Sequence,
                Name = Clip.Name,
                SequenceId = Clip.SequenceId,
                Angle = Angle,
                Start = Origin,
                OutPoint = Project.LengthOf(Clip.SequenceId),
                Speed = Clip.Speed,
                Zoom = Scale,
                OffsetX = ((Angle % Columns + 0.5) / Columns - 0.5),
                OffsetY = ((Angle / Columns + 0.5) / Rows - 0.5)
            });
            Grid.Tracks.Add(Lane);
        }

        return Grid;
    }
}
