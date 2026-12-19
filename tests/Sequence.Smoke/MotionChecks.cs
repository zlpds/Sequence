using System.Security.Cryptography;
using System.Windows;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;

internal static class MotionChecks
{
    public static void Run()
    {
        PropertyKeyframe Start = new("Opacity", 0, 0, KeyEasing.Bezier);
        PropertyKeyframe End = new("Opacity", 2, 1, KeyEasing.Bezier);
        Check(Near(Curves.Interpolate([Start, End], 1), 0.5) && Curves.Interpolate([Start, End], 0.4) < 0.2, "A default Bezier key should ease in and out symmetrically");
        PropertyKeyframe Overshoot = Start with { OutTime = 0.5, OutValue = 2 };
        Check(Curves.Interpolate([Overshoot, End], 0.8) > 1, "A tall Bezier handle should overshoot");
        PropertyKeyframe Weighted = Start with { OutTime = 1.9, OutValue = 0 };
        Check(Curves.Interpolate([Weighted, End], 1) < Curves.Interpolate([Start, End], 1), "A longer handle should hold the value back for longer");
        double Ramp = Curves.Integral([new PropertyKeyframe("Speed", 0, 1, KeyEasing.Bezier), new PropertyKeyframe("Speed", 2, 1, KeyEasing.Bezier)], 2);
        Check(Near(Ramp, 2, 0.001), $"The area under a flat Bezier speed curve should be its length, got {Ramp}");

        foreach (KeyEasing Easing in Enum.GetValues<KeyEasing>().Where(Easing => Easing is not (KeyEasing.Hold or KeyEasing.Bezier)))
        {
            Check(Near(Curves.Shape(Easing, 0), 0) && Near(Curves.Shape(Easing, 1), 1), $"{Easing} easing should start at the first key and land on the next");
        }

        Check(Curves.Shape(KeyEasing.EaseIn, 0.5) < 0.5 && Curves.Shape(KeyEasing.EaseOut, 0.5) > 0.5, "Ease in should start slow and ease out should finish slow");
        Check(Enumerable.Range(1, 99).Any(Step => Curves.Shape(KeyEasing.Overshoot, Step / 100.0) > 1) && Enumerable.Range(1, 99).Any(Step => Curves.Shape(KeyEasing.Elastic, Step / 100.0) > 1), "Overshoot and elastic should go past the next key");
        Check(Enumerable.Range(0, 101).All(Step => Curves.Shape(KeyEasing.Bounce, Step / 100.0) is >= 0 and <= 1.0001), "Bounce should never pass the next key");
        double Bounced = Curves.Integral([new PropertyKeyframe("Speed", 0, 1, KeyEasing.Bounce), new PropertyKeyframe("Speed", 2, 1)], 2);
        Check(Near(Bounced, 2, 0.001), $"A flat bounce speed curve should still cover its length, got {Bounced}");

        TimelineClip Formula = new() { Kind = MediaKind.Shape, Name = "Spinner", OutPoint = 4, Opacity = 0.4, Rotation = 10 };
        Formula.Expressions["Opacity"] = "value * 2";
        Formula.Expressions["Rotation"] = "time * 90";
        Check(Near(Formula.ValueAt("Opacity", 1, Formula.Opacity), 0.8) && Near(Formula.ValueAt("Rotation", 2, Formula.Rotation), 180), "Expressions should see value and time");
        Formula.Expressions["Opacity"] = "time > 1 ? 1 : 0.25";
        Check(Near(Formula.ValueAt("Opacity", 0.5, 0.4), 0.25) && Near(Formula.ValueAt("Opacity", 1.5, 0.4), 1), "Expressions should support comparisons");
        Formula.Expressions["Opacity"] = "wiggle(2, 0.1)";
        Check(Formula.ValueAt("Opacity", 0.7, 0.4) == Formula.ValueAt("Opacity", 0.7, 0.4) && Formula.ValueAt("Opacity", 0.7, 0.4) != 0.4, "Wiggle should move and repeat exactly");
        Formula.Expressions["Opacity"] = "value * (";
        Check(Near(Formula.ValueAt("Opacity", 1, 0.4), 0.4) && Sequence.App.Models.Formula.Problem("value * (") is not null, "A broken expression should keep the plain value and report the problem");

        ProjectState Linked = new() { CanvasWidth = 1000, CanvasHeight = 1000 };
        TimelineClip Leader = new() { Kind = MediaKind.Shape, Name = "Leader", OutPoint = 4, Rotation = 30, Shape = new ShapeStyle { Width = 100, Height = 100 } };
        TimelineClip Follower = new() { Kind = MediaKind.Shape, Name = "Follower", OutPoint = 4, Shape = new ShapeStyle { Width = 100, Height = 100 } };
        Follower.Expressions["Rotation"] = "clip(\"Leader\").Rotation + 5";
        Linked.Tracks[0].Clips.Add(Leader);
        Linked.Tracks.Insert(0, new Track { Name = "V2", Kind = TrackKind.Video, Clips = [Follower] });
        Check(Near(RenderPlan.At(Linked, 1).Single(Layer => Layer.Clip == Follower).Rotation, 35), "A linked property should follow the other clip");

        ProjectState Family = new() { CanvasWidth = 1000, CanvasHeight = 1000 };
        TimelineClip Holder = new() { Kind = MediaKind.Null, Name = "Null", OutPoint = 4, OffsetX = 0.1, Rotation = 90, Zoom = 2 };
        TimelineClip Child = new() { Kind = MediaKind.Shape, OutPoint = 4, OffsetX = 0.1, ParentId = Holder.Id, Shape = new ShapeStyle { Width = 100, Height = 100 } };
        Family.Tracks[0].Clips.Add(Holder);
        Family.Tracks.Insert(0, new Track { Name = "V2", Kind = TrackKind.Video, Clips = [Child] });
        Layer Placed = RenderPlan.At(Family, 1).Single();
        Point Centre = new(Placed.Destination.X + Placed.Destination.Width / 2, Placed.Destination.Y + Placed.Destination.Height / 2);
        Check(Near(Centre.X, 600, 0.01) && Near(Centre.Y, 700, 0.01) && Near(Placed.Destination.Width, 200) && Near(Placed.Rotation, 90),
            $"A child should follow its parent through position, scale and rotation, got {Centre} size {Placed.Destination.Width} turned {Placed.Rotation}");
        Holder.Animation.Add(new PropertyKeyframe("OffsetX", 0, 0, KeyEasing.Linear));
        Holder.Animation.Add(new PropertyKeyframe("OffsetX", 2, 0.2, KeyEasing.Linear));
        Layer Later = RenderPlan.At(Family, 2).Single();
        Check(Near(Later.Destination.X + Later.Destination.Width / 2, 700, 0.01), "A child should follow its parent's animation");

        TimelineClip Pinned = new() { Kind = MediaKind.Shape, OutPoint = 4, AnchorX = 0, AnchorY = 0, Rotation = 90, Shape = new ShapeStyle { Width = 200, Height = 100 } };
        ProjectState Pinboard = new() { CanvasWidth = 1000, CanvasHeight = 1000 };
        Pinboard.Tracks[0].Clips.Add(Pinned);
        Layer Turned = RenderPlan.At(Pinboard, 1).Single();
        Check(Turned.Pivot is { } Pivot && Near(Pivot.X, 400) && Near(Pivot.Y, 450), $"An anchor should become the rotation pivot, got {Turned.Pivot}");
        Pinned.Zoom = 2;
        Layer Grown = RenderPlan.At(Pinboard, 1).Single();
        Check(Near(Grown.Destination.X, 400) && Near(Grown.Destination.Y, 450) && Near(Grown.Destination.Width, 400), "Scaling should keep the anchor in place");

        TimelineClip Path = new() { Kind = MediaKind.Shape, OutPoint = 4, CurvedPath = true };
        Path.Animation.Add(new PropertyKeyframe("OffsetX", 0, 0, KeyEasing.Linear));
        Path.Animation.Add(new PropertyKeyframe("OffsetY", 0, 0, KeyEasing.Linear));
        Path.Animation.Add(new PropertyKeyframe("OffsetX", 1, 0.2, KeyEasing.Linear));
        Path.Animation.Add(new PropertyKeyframe("OffsetY", 1, 0.2, KeyEasing.Linear));
        Path.Animation.Add(new PropertyKeyframe("OffsetX", 2, 0.4, KeyEasing.Linear));
        Path.Animation.Add(new PropertyKeyframe("OffsetY", 2, 0, KeyEasing.Linear));
        (double X, double Y) Through = Path.OffsetAt(1);
        (double X, double Y) Bent = Path.OffsetAt(0.5);
        Check(Near(Through.X, 0.2) && Near(Through.Y, 0.2) && Bent.Y > 0.11, $"A curved path should pass through its keys and bow between them, got {Bent}");

        ProjectState Blurry = new() { CanvasWidth = 320, CanvasHeight = 180, FramesPerSecond = 30 };
        TimelineClip Streak = new() { Kind = MediaKind.Shape, OutPoint = 2, MotionBlur = true, Shape = new ShapeStyle { Width = 40, Height = 40 } };
        Streak.Animation.Add(new PropertyKeyframe("OffsetX", 0, -0.4, KeyEasing.Linear));
        Streak.Animation.Add(new PropertyKeyframe("OffsetX", 2, 0.4, KeyEasing.Linear));
        Blurry.Tracks[0].Clips.Add(Streak);
        using OffscreenRenderer Renderer = new(Blurry, new Dictionary<TimelineClip, GpuFrame?>());
        int Partial(byte[] Frame) => Enumerable.Range(100, 120).Count(Column => Frame[(90 * 320 + Column) * 4 + 1] is > 10 and < 245);
        int Blurred = Partial(Renderer.RenderOne(1));
        Streak.MotionBlur = false;
        int Sharp;
        using (OffscreenRenderer Still = new(Blurry, new Dictionary<TimelineClip, GpuFrame?>()))
        {
            Sharp = Partial(Still.RenderOne(1));
        }

        Streak.MotionBlur = true;
        Check(Blurred > Sharp + 1, $"Motion blur should soften the leading and trailing edges, {Blurred} soft pixels against {Sharp}");
        IReadOnlyList<double> Times = FfmpegExportService.FrameTimes(Blurry);
        List<string> Exported = [];
        Renderer.Render(Times, (_, Pixels) => Exported.Add(Convert.ToHexString(SHA1.HashData(Pixels))), CancellationToken.None);
        Check(Convert.ToHexString(SHA1.HashData(Renderer.RenderOne(Times[30]))) == Exported[30], "Motion blur should match between preview and export");

        ProjectState Handles = new() { CanvasWidth = 320, CanvasHeight = 180 };
        TimelineClip Tilted = new() { Kind = MediaKind.Shape, OutPoint = 2, Rotation = 30, AnchorX = 0.2, AnchorY = 0.3, OffsetX = 0.05, Zoom = 1.1, Shape = new ShapeStyle { Width = 100, Height = 50 } };
        Handles.Tracks[0].Clips.Add(Tilted);
        Layer Drawn = RenderPlan.At(Handles, 1).Single();
        Point[] Corners = Sequence.App.Controls.ViewerOverlay.Corners(Drawn, Drawn.Destination);
        Point Middle = new(Corners.Average(Corner => Corner.X), Corners.Average(Corner => Corner.Y));
        using (OffscreenRenderer Exact = new(Handles, new Dictionary<TimelineClip, GpuFrame?>()))
        {
            byte[] Pixels = Exact.RenderOne(1);
            int Level(Point At) => Pixels[((int)At.Y * 320 + (int)At.X) * 4 + 1];
            foreach (Point Corner in Corners)
            {
                Vector Inward = Middle - Corner;
                Inward.Normalize();
                Check(Level(Corner + Inward * 2.5) > 200 && Level(Corner - Inward * 2.5) < 40, $"The handle at {Corner} should sit on the rendered corner");
            }
        }

        ProjectState Saved = ProjectService.Deserialize(ProjectService.Serialize(Family));
        TimelineClip Reloaded = Saved.EveryClip.Single(Clip => Clip.Kind == MediaKind.Shape);
        Check(Reloaded.ParentId == Holder.Id && Saved.EveryClip.Any(Clip => Clip.Kind == MediaKind.Null), "Parents and null objects should survive saving");
        Formula.Expressions["Opacity"] = "value * 2";
        TimelineClip Copy = ProjectService.Deserialize(ProjectService.Serialize(new ProjectState { Tracks = [new Track { Kind = TrackKind.Video, Name = "V1", Clips = [Formula] }] })).EveryClip.Single();
        Check(Copy.Expressions["Opacity"] == "value * 2", "Expressions should survive saving");
        PropertyKeyframe Handled = ProjectService.Deserialize(ProjectService.Serialize(new ProjectState { Tracks = [new Track { Kind = TrackKind.Video, Name = "V1", Clips = [new TimelineClip { Animation = [Overshoot] }] }] })).EveryClip.Single().Animation.Single();
        Check(Handled == Overshoot, "Bezier handles should survive saving");
        Console.WriteLine("Motion checks passed");
    }

    private static bool Near(double Actual, double Expected, double Tolerance = 1e-6) => Math.Abs(Actual - Expected) <= Tolerance;

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
