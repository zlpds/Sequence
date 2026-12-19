using Sequence.App.Models;
using Sequence.App.Services;

internal static class InterchangeChecks
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Interchange");

    public static void Run()
    {
        InterchangeResult Premiere = Interchange.Read(Path.Combine(Fixtures, "premiere.xml"), 25);
        List<TimelineClip> Shots = Lane(Premiere, "V1");
        double Frame = 1001 / 30000.0;
        Check(Premiere.Project.ProjectName == "Interview cut" && Math.Abs(Premiere.Project.FramesPerSecond - 29.97) < 0.01 && Premiere.Project.CanvasWidth == 1920, "A Premiere XML should bring its name, rate and size");
        Check(Shots.Count == 2 && Near(Shots[0].Start, 0) && Near(Shots[0].End, 150 * Frame) && Near(Shots[0].InPoint, 60 * Frame) && Near(Shots[1].Start, 150 * Frame) && Near(Shots[1].Speed, 1),
            $"Premiere clips should land on the cut under a centred dissolve, got {string.Join(", ", Shots.Select(Clip => $"{Clip.Start:0.000}-{Clip.End:0.000}"))}");
        Check(Shots[1].Transition == TransitionKind.Dissolve && Near(Shots[1].TransitionSeconds, 30 * Frame), "A Premiere cross dissolve should become a dissolve");
        Check(Shots[0].FilePath == @"D:\Shoot\Day 1\A001.mp4" && Lane(Premiere, "A1").Single().LinkId == Shots[0].LinkId && Shots[0].IsLinked, "Premiere file paths and linked audio should come across");
        Check(Premiere.Skipped == 1, $"The colour generator should be counted as left out, got {Premiere.Skipped}");

        InterchangeResult Final = Interchange.Read(Path.Combine(Fixtures, "resolve.fcpxml"), 30);
        List<TimelineClip> Spine = Lane(Final, "V1");
        Check(Final.Project.FramesPerSecond == 25 && Final.Project.ProjectName == "Rough cut", "An FCPXML project should bring its rate and name");
        Check(Spine.Count == 2 && Near(Spine[0].InPoint, 2) && Near(Spine[0].End, 4) && Near(Spine[1].Start, 4) && Spine[1].Transition == TransitionKind.Dissolve && Near(Spine[1].TransitionSeconds, 1),
            "The FCPXML spine should play back to back with the dissolve");
        TimelineClip Insert = Lane(Final, "V2").Single();
        TimelineClip Score = Lane(Final, "A2").Single();
        Check(Near(Insert.Start, 9) && Near(Insert.InPoint, 12) && Near(Score.Start, 0) && Near(Score.Duration, 12), $"Connected clips should land where Final Cut shows them, got the insert at {Insert.Start} and the score at {Score.Start}");
        Check(Lane(Final, "A1").Single().LinkId == Spine[0].LinkId && Final.Skipped == 1, "Clip audio should link to its picture and the title should be left out");

        InterchangeResult Edl = Interchange.Read(Path.Combine(Fixtures, "resolve.edl"), 24);
        List<TimelineClip> Cuts = Lane(Edl, "V1");
        Check(Cuts.Count == 2 && Near(Cuts[0].Start, 0) && Near(Cuts[0].InPoint, 2) && Near(Cuts[1].Start, 4) && Near(Cuts[1].Duration, 3) && Cuts[1].Transition == TransitionKind.Dissolve && Near(Cuts[1].TransitionSeconds, 1),
            "EDL events should start at the first hour and keep their dissolve");
        Check(Lane(Edl, "A1").Single().InPoint == 10 && Lane(Edl, "A2").Count == 1, "An AA event should fill two audio tracks");

        InterchangeResult Otio = Interchange.Read(Path.Combine(Fixtures, "sample.otio"), 30);
        List<TimelineClip> Assembly = Lane(Otio, "V1");
        Check(Assembly.Count == 2 && Near(Assembly[0].InPoint, 1) && Near(Assembly[1].Start, 3) && Near(Assembly[1].InPoint, 0.5) && Near(Assembly[1].TransitionSeconds, 0.5) && Lane(Otio, "A1").Single().FilePath == @"D:\Sound\Room tone.wav",
            "OTIO clips should follow gaps, honour available ranges and keep transitions");

        RoundTrip();
    }

    private static void RoundTrip()
    {
        string Folder = Path.Combine(Path.GetTempPath(), $"SequenceInterchange-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Folder);
        try
        {
            MediaAsset Film = new() { FilePath = Path.Combine(Folder, "film.mp4"), Name = "film", Kind = MediaKind.Video, HasAudio = true, Duration = 20, Width = 1920, Height = 1080 };
            MediaAsset Other = new() { FilePath = Path.Combine(Folder, "other clip.mov"), Name = "other clip", Kind = MediaKind.Video, Duration = 20, Width = 1920, Height = 1080 };
            ProjectState Project = new() { FramesPerSecond = 30, OpenSequenceName = "Round trip" };
            Project.Assets.Add(Film);
            Project.Assets.Add(Other);
            Guid Link = Guid.NewGuid();
            Project.Tracks[0].Clips.Add(new TimelineClip { Kind = MediaKind.Video, Asset = Film, AssetId = Film.Id, FilePath = Film.FilePath, Name = "film", InPoint = 1, OutPoint = 4, LinkId = Link });
            Project.Tracks[0].Clips.Add(new TimelineClip { Kind = MediaKind.Video, Asset = Other, AssetId = Other.Id, FilePath = Other.FilePath, Name = "other clip", Start = 3, InPoint = 2, OutPoint = 6, Transition = TransitionKind.Dissolve, TransitionSeconds = 0.5 });
            Project.Tracks[1].Clips.Add(new TimelineClip { Kind = MediaKind.Audio, Asset = Film, AssetId = Film.Id, FilePath = Film.FilePath, Name = "film", InPoint = 1, OutPoint = 4, LinkId = Link });
            Project.Tracks.Insert(0, new Track { Name = "V2", Kind = TrackKind.Video, Clips = [new TimelineClip { Kind = MediaKind.Text, Start = 1, OutPoint = 2 }] });
            foreach (string Extension in new[] { ".xml", ".otio", ".edl" })
            {
                string FilePath = Path.Combine(Folder, $"timeline{Extension}");
                int Skipped = Interchange.Write(Project, FilePath);
                InterchangeResult Back = Interchange.Read(FilePath, 30);
                List<TimelineClip> Shots = Lane(Back, "V1");
                Check(Skipped == 1 && Shots.Count == 2, $"{Extension} should carry both shots and report the title it can't hold, skipped {Skipped}, got {Shots.Count}");
                Check(Near(Shots[0].InPoint, 1) && Near(Shots[0].End, 3) && Near(Shots[1].Start, 3) && Near(Shots[1].InPoint, 2) && Shots[1].FilePath == Other.FilePath,
                    $"{Extension} should keep times and paths, got {Shots[1].Start} {Shots[1].InPoint} {Shots[1].FilePath}");
                Check(Shots[1].Transition == TransitionKind.Dissolve && Near(Shots[1].TransitionSeconds, 0.5), $"{Extension} should keep the dissolve");
                Check(Lane(Back, "A1").Count == 1, $"{Extension} should keep the audio");
            }

            Check(File.ReadAllText(Path.Combine(Folder, "timeline.xml")).Contains("<linkclipref>", StringComparison.Ordinal), "The XML should link picture and sound");
        }
        finally
        {
            Directory.Delete(Folder, true);
        }
    }

    private static List<TimelineClip> Lane(InterchangeResult Result, string Name) => [.. Result.Project.Tracks.Single(Track => Track.Name == Name).Clips.OrderBy(Clip => Clip.Start)];

    private static bool Near(double Left, double Right) => Math.Abs(Left - Right) < 0.002;

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
