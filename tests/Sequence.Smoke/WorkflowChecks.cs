using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;
using static EditChecks;

internal static class WorkflowChecks
{
    public static void Run()
    {
        Targets();
        SourceEditKinds();
        MatchFrames();
        Attributes();
        Selecting();
        Swapping();
        DynamicTrimming();
        Multicam();
        Looping();
    }

    private static void Mark(MainViewModel Editor, double In, double Out)
    {
        Editor.SelectedAsset = Editor.Project.Assets[0];
        Editor.SourceMode = true;
        Editor.SourcePlayhead = In;
        Editor.MarkSource(true);
        Editor.SourcePlayhead = Out;
        Editor.MarkSource(false);
        Editor.SourceMode = false;
    }

    private static List<TimelineClip> On(Track Track) => [.. Track.Clips.OrderBy(Clip => Clip.Start)];

    private static void Targets()
    {
        MainViewModel Editor = Timeline((0, 0, 2));
        Track Low = Editor.Project.Tracks.First(Track => Track.Kind == TrackKind.Video);
        Track High = Editor.AddTrack(TrackKind.Video);
        Track Second = Editor.AddTrack(TrackKind.Audio);
        Check(Editor.TargetVideo == Low && Low.Target && !High.Target, "New projects should send source edits to V1");
        Editor.SetTarget(High);
        Editor.SetTarget(Second);
        Mark(Editor, 30, 31);
        Editor.PlayheadSeconds = 5;
        Editor.PlaceFromSource(SourceEdit.Overwrite);
        Check(High.Clips.Count == 1 && Second.Clips.Count == 1 && Low.Clips.Count == 1 && Near(High.Clips[0].Start, 5) && High.Clips[0].LinkId == Second.Clips[0].LinkId,
            "Overwrite should land on the chosen video and audio tracks");
    }

    private static void SourceEditKinds()
    {
        MainViewModel Editor = Timeline((0, 0, 2), (2, 10, 12), (4, 20, 22));
        Video(Editor)[1].Zoom = 1.3;
        Mark(Editor, 30, 40);
        Editor.PlayheadSeconds = 3;
        Editor.PlaceFromSource(SourceEdit.Replace);
        List<TimelineClip> Clips = Video(Editor);
        TimelineClip Sound = On(Editor.Project.Tracks[1])[1];
        Check(Clips.Count == 3 && Near(Clips[1].Start, 2) && Near(Clips[1].InPoint, 30) && Near(Clips[1].Duration, 2) && Near(Clips[1].Zoom, 1.3) && Near(Clips[2].Start, 4)
            && Near(Sound.InPoint, 30) && Sound.LinkId == Clips[1].LinkId, $"Replace should swap the shot, keep its length and look and bring its sound along, got {Describe(Clips)}");
        Editor.Undo();

        Editor.Project.Assets[0].MarkIn = null;
        Editor.Project.Assets[0].MarkOut = null;
        Editor.SourcePlayhead = 50;
        Editor.PlayheadSeconds = 3;
        Editor.PlaceFromSource(SourceEdit.Replace);
        Check(Near(Video(Editor)[1].InPoint, 49), "Replace without marks should line the source playhead up with the timeline playhead");

        Editor = Timeline((0, 0, 2), (2, 10, 12), (4, 20, 22));
        Mark(Editor, 30, 33);
        Editor.PlayheadSeconds = 3;
        Editor.PlaceFromSource(SourceEdit.RippleOverwrite);
        Clips = Video(Editor);
        Check(Clips.Count == 3 && Near(Clips[1].Duration, 3) && Near(Clips[2].Start, 5) && Near(On(Editor.Project.Tracks[1])[2].Start, 5),
            $"Ripple overwrite should replace the shot and move the rest to fit, got {Describe(Clips)}");

        Editor = Timeline((0, 0, 10));
        Mark(Editor, 30, 34);
        Editor.PlayheadSeconds = 2;
        Editor.SetRangeIn();
        Editor.PlayheadSeconds = 4;
        Editor.SetRangeOut();
        Editor.PlaceFromSource(SourceEdit.FitToFill);
        TimelineClip Fitted = Video(Editor).Single(Clip => Near(Clip.InPoint, 30));
        Check(Near(Fitted.Start, 2) && Near(Fitted.Duration, 2) && Near(Fitted.Speed, 2) && Near(Editor.DurationSeconds, 10), "Fit to fill should speed the source up to fill the range");

        Editor = Timeline((0, 0, 10));
        Mark(Editor, 30, 32);
        Editor.PlayheadSeconds = 1;
        Editor.PlaceFromSource(SourceEdit.PlaceOnTop);
        Check(Editor.Project.Tracks.Count(Track => Track.Kind == TrackKind.Video) == 2 && Editor.Project.Tracks[0].Clips.Single() is { Start: 1, InPoint: 30 } && Editor.Project.Tracks[1].Clips.Count == 1,
            "Place on top should use a new track above and leave V1 alone");

        Editor = Timeline((0, 0, 4), (4, 0, 2));
        Mark(Editor, 30, 32);
        Editor.PlayheadSeconds = 1;
        Editor.PlaceFromSource(SourceEdit.Append);
        Check(Near(Video(Editor)[^1].Start, 6) && Near(Editor.DurationSeconds, 8), "Append should add the source after the last clip");
    }

    private static void MatchFrames()
    {
        MainViewModel Editor = Timeline((0, 0, 2), (2, 10, 12));
        Editor.PlayheadSeconds = 2.5;
        Editor.MatchFrame();
        Check(Editor.SelectedAsset == Editor.Project.Assets[0] && Near(Editor.SourcePlayhead, 10.5) && Editor.SelectedAsset!.MarkIn == 10 && Editor.SelectedAsset.MarkOut == 12,
            "Match frame should open the same frame of the source with the clip's range marked");
    }

    private static void Attributes()
    {
        MainViewModel Editor = Timeline((0, 0, 2), (2, 10, 14));
        List<TimelineClip> Clips = Video(Editor);
        Clips[0].Zoom = 1.4;
        Clips[0].Speed = 2;
        Clips[0].Effects.Add(new ClipEffect { Kind = "Blur" });
        Editor.Select([Clips[0]], Clips[0]);
        Editor.CopySelection();
        Editor.Select([Clips[1]], Clips[1]);
        Editor.PasteAttributes([PasteGroup.Transform, PasteGroup.Effects]);
        Check(Near(Clips[1].Zoom, 1.4) && Clips[1].Effects.Count == 1 && Near(Clips[1].Speed, 1), "Paste attributes should copy only the ticked groups");
        Editor.PasteAttributes([PasteGroup.Speed]);
        Check(Near(Clips[1].Speed, 2) && Near(Clips[1].Duration, 2), "Pasting speed should change the clip's length to match");
        Editor.Undo();
        Check(Near(Video(Editor)[1].Speed, 1) && Near(Video(Editor)[1].Zoom, 1.4), "Paste attributes should undo in one step");
    }

    private static void Selecting()
    {
        MainViewModel Editor = Timeline((0, 0, 2), (2, 10, 12), (4, 20, 22));
        Editor.PlayheadSeconds = 2.5;
        Editor.SelectFrom(true, false);
        Check(Editor.Selection.Count == 4 && Editor.Selection.All(Clip => Clip.End > 2.5), "Select forward should take every clip from the playhead on, with its sound");
        Editor.SelectFrom(false, false);
        Check(Editor.Selection.Count == 4 && Editor.Selection.All(Clip => Clip.Start < 2.5), "Select backward should take every clip up to the playhead");
    }

    private static void Swapping()
    {
        MainViewModel Editor = Timeline((0, 0, 2), (2, 10, 13), (5, 20, 21));
        List<TimelineClip> Clips = Video(Editor);
        TimelineClip Moving = Clips[2];
        List<TimelineClip> Group = [Moving, .. Editor.Partners(Moving)];
        List<(TimelineClip, double)> Moved = Group.Select(Clip => (Clip, Clip.Start)).ToList();
        foreach (TimelineClip Clip in Group)
        {
            Clip.Start = 0.2;
        }

        Editor.SwapInto(Moving, Moved);
        Clips = Video(Editor);
        Check(Clips[0] == Moving && Near(Clips[1].Start, 1) && Near(Clips[2].Start, 3) && Near(Editor.DurationSeconds, 6) && Near(Editor.Partners(Moving).Single().Start, 0),
            $"Swapping should drop the clip on the nearest cut and push the rest along, got {Describe(Clips)}");
    }

    private static void DynamicTrimming()
    {
        MainViewModel Editor = Timeline((0, 0, 4), (4, 20, 24));
        List<TimelineClip> Clips = Video(Editor);
        Editor.SelectedClip = Clips[0];
        Editor.PlayheadSeconds = 3.9;
        Editor.ToggleDynamicTrim(false);
        Check(Editor.DynamicTrim && Near(Editor.PlayheadSeconds, 4), "Dynamic trim should pick the nearest cut and jump to it");
        Editor.PlayheadSeconds = 5;
        Editor.ApplyDynamicTrim();
        Check(Near(Clips[0].OutPoint, 5) && Near(Clips[1].Start, 5) && Near(Clips[1].InPoint, 21) && Near(Editor.DurationSeconds, 8) && Near(On(Editor.Project.Tracks[1])[1].Start, 5),
            "Stopping in dynamic trim should roll the cut, and its sound, to the playhead");
        Editor.ToggleDynamicTrim(false);

        Editor = Timeline((0, 0, 4), (4, 20, 24));
        Clips = Video(Editor);
        Editor.SelectedClip = Clips[0];
        Editor.PlayheadSeconds = 4;
        Editor.ToggleDynamicTrim(true);
        Editor.PlayheadSeconds = 3;
        Editor.ApplyDynamicTrim();
        Check(Near(Clips[0].End, 3) && Near(Clips[1].Start, 3) && Near(Clips[1].InPoint, 20) && Near(On(Editor.Project.Tracks[1])[0].End, 3) && Near(On(Editor.Project.Tracks[1])[1].Start, 3),
            "Ripple dynamic trim should shorten the clip and its sound and pull the rest in");
    }

    private static void Multicam()
    {
        MainViewModel Editor = Timeline((0, 0, 10));
        MediaAsset Wide = Editor.Project.Assets[0];
        MediaAsset Close = new() { Name = "Close", FilePath = Path.Combine(AppContext.BaseDirectory, "close.mp4"), Kind = MediaKind.Video, Duration = 100, HasAudio = true, Width = 1920, Height = 1080, FramesPerSecond = 30 };
        Editor.Project.Assets.Add(Close);
        Track Upper = Editor.AddTrack(TrackKind.Video);
        Track Lower = Editor.AddTrack(TrackKind.Audio);
        Guid Link = Guid.NewGuid();
        Upper.Clips.Add(new TimelineClip { Asset = Close, AssetId = Close.Id, FilePath = Close.FilePath, Kind = MediaKind.Video, OutPoint = 10, LinkId = Link });
        Lower.Clips.Add(new TimelineClip { Asset = Close, AssetId = Close.Id, FilePath = Close.FilePath, Kind = MediaKind.Audio, OutPoint = 10, LinkId = Link });
        Editor.NotifyTimelineChanged();
        Editor.Select(Editor.Project.AllClips.Where(Clip => Clip.Kind == MediaKind.Video), null);
        Editor.MakeMulticamAsync(false).GetAwaiter().GetResult();
        TimelineClip Multicam = Editor.Project.AllClips.Single(Clip => Clip.Kind == MediaKind.Sequence);
        Check(Editor.IsMulticam(Multicam) && Editor.Project.AllClips.Count() == 1 && Editor.Project.TracksOf(Multicam.SequenceId)!.Count == 4,
            "Making a multicam clip should put each angle and its sound inside one clip");
        Check(RenderPlan.At(Editor.Project, 1).Single().Clip.FilePath == Wide.FilePath, "A multicam clip should only show its live angle");

        Editor.PlayheadSeconds = 4;
        Editor.SwitchAngle(1);
        Check(Editor.Project.AllClips.Count() == 2 && RenderPlan.At(Editor.Project, 5).Single().Clip.FilePath == Close.FilePath && RenderPlan.At(Editor.Project, 1).Single().Clip.FilePath == Wide.FilePath,
            "Cutting to an angle should split the multicam clip and show the new angle after the cut");
        Check(ProjectService.Flatten(Editor.Project).Tracks.Where(Track => Track.Kind == TrackKind.Audio).SelectMany(Track => Track.Clips).Count(Clip => Clip.FilePath == Close.FilePath && Clip.Start >= 4) == 1,
            "The sound should follow the picture angle unless told otherwise");
        TimelineClip Later = Editor.MulticamAt(5)!;
        Later.AudioAngle = 0;
        Check(ProjectService.Flatten(Editor.Project).Tracks.Where(Track => Track.Kind == TrackKind.Audio).SelectMany(Track => Track.Clips).All(Clip => Clip.FilePath == Wide.FilePath),
            "A fixed sound angle should keep its sound under every picture angle");
        Later.AudioAngle = -1;

        Editor.PlayheadSeconds = 6;
        Editor.SwitchAngle(1);
        Check(Editor.Project.AllClips.Count() == 2, "Cutting to the angle that's already live shouldn't leave an extra cut behind");
        Editor.SwitchAngle(0, false);
        Check(Editor.MulticamAt(6)!.Angle == 0 && Editor.Project.AllClips.Count() == 2, "Switching without cutting should change the shot in place");

        Editor.MulticamView = true;
        ProjectState Grid = Editor.MulticamGrid()!;
        List<Layer> Cells = RenderPlan.At(Grid, 5);
        Check(Cells.Count == 2 && Cells.All(Cell => Math.Abs(Cell.Destination.Width - 960) < 1) && Editor.AngleCells.Count == 2,
            "The multicam viewer should show every angle side by side");
        Editor.PickAngleAt(1500, 500);
        Check(Editor.MulticamAt(7)!.Angle == 1 && Editor.MulticamAt(5)!.Angle == 0, "Clicking an angle in the viewer should cut to it at the playhead");
        Editor.MulticamView = false;

        Editor.SelectedClip = Editor.MulticamAt(1);
        Editor.BreakApart();
        Check(Editor.Project.AllClips.Count(Clip => Clip.Kind == MediaKind.Video) == 1 && Editor.Project.AllClips.Any(Clip => Clip.FilePath == Wide.FilePath && Clip.Kind == MediaKind.Video),
            "Breaking a multicam clip apart should leave just its live angle");
    }

    private static void Looping()
    {
        MainViewModel Editor = Timeline((0, 0, 10));
        Check(Editor.LoopSpan == (0, 10), "Loop should cover the whole timeline without a range");
        Editor.PlayheadSeconds = 2;
        Editor.SetRangeIn();
        Editor.PlayheadSeconds = 4;
        Editor.SetRangeOut();
        Check(Editor.LoopSpan == (2, 4), "Loop should cover the marked range");
    }

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
