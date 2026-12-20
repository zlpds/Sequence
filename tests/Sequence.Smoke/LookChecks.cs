using System.Diagnostics;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;

internal static class LookChecks
{
    private const int Width = 320;
    private const int Height = 180;

    public static async Task RunAsync(string Ffmpeg, string Folder)
    {
        string Gray = Path.Combine(Folder, "gray.png");
        string White = Path.Combine(Folder, "white.png");
        string Split = Path.Combine(Folder, "split.png");
        string Bars = Path.Combine(Folder, "bars.png");
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", $"color=c=0x808080:s={Width}x{Height}", "-frames:v", "1", Gray);
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", $"color=c=white:s={Width}x{Height}", "-frames:v", "1", White);
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", $"color=c=0xE02020:s={Width / 2}x{Height}", "-f", "lavfi", "-i", $"color=c=0x20C020:s={Width / 2}x{Height}", "-filter_complex", "hstack", "-frames:v", "1", Split);
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", $"testsrc2=s={Width}x{Height}", "-frames:v", "1", Bars);
        string Pattern = Path.Combine(Folder, "pattern.png");
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", $"testsrc=s={Width}x{Height}", "-frames:v", "1", Pattern);

        byte[] Plain = Render(Still(Gray));
        Check(Near(At(Plain, 160, 90), (128, 128, 128), 3), $"A plain gray still should render gray, got {At(Plain, 160, 90)}");

        Check(Near(At(Render(Still(Gray, Effect("Color", ("Exposure", 0.5)))), 160, 90), (181, 181, 181), 5), "Exposure +0.5 should brighten by about 41%");
        Check(Near(At(Render(Still(Gray, Effect("Color", ("Saturation", 0)))), 160, 90), (128, 128, 128), 3), "Desaturating gray should leave it gray");

        TimelineClip Masked = Still(Gray);
        Masked.Masks.Add(new ClipMask { Points = ClipMask.Rectangle(0.25, 0.25, 0.75, 0.75), Feather = 0 });
        byte[] Cut = Render(Masked);
        Check(Near(At(Cut, 160, 90), (128, 128, 128), 3) && Near(At(Cut, 10, 10), (0, 0, 0), 2), "A rectangle mask should keep the middle and cut the corners");
        Masked.Masks[0].Invert = true;
        byte[] Inverted = Render(Masked);
        Check(Near(At(Inverted, 160, 90), (0, 0, 0), 2) && Near(At(Inverted, 10, 10), (128, 128, 128), 3), "An inverted mask should cut the middle");
        Masked.Masks[0].Invert = false;
        Masked.Masks[0].Feather = 60;
        byte[] Feathered = Render(Masked);
        int Edge = At(Feathered, 80, 90).R;
        Check(Edge is > 30 and < 100, $"A feathered mask edge should be half way, got {Edge}");

        Check(Near(At(Render(Stack(Still(Gray), Still(White, Blend: BlendMode.Multiply))), 160, 90), (128, 128, 128), 3), "Multiplying by white should change nothing");
        Check(Near(At(Render(Stack(Still(Gray), Still(Gray, Blend: BlendMode.Screen))), 160, 90), (192, 192, 192), 4), "Screening gray over gray should reach three quarters");
        Check(Near(At(Render(Stack(Still(Gray), Still(Gray, Blend: BlendMode.Difference))), 160, 90), (0, 0, 0), 3), "Difference of the same picture should be black");

        TimelineClip Box = new() { Kind = MediaKind.Shape, OutPoint = 2, Shape = new ShapeStyle { Width = 100, Height = 60, Fill = "#FF0000" } };
        byte[] Shape = Render(Box);
        Check(Near(At(Shape, 160, 90), (255, 0, 0), 3) && Near(At(Shape, 20, 20), (0, 0, 0), 2), $"A shape should fill its box, got {At(Shape, 160, 90)}");
        Box.Shape.Paths.Add(new ShapePath { Kind = ShapeKind.Ellipse, Operation = PathOperation.Subtract });
        Check(Near(At(Render(Box), 160, 90), (0, 0, 0), 2) && Near(At(Render(Box), 112, 62), (255, 0, 0), 3), "Subtracting an ellipse should hollow the middle and keep the corners");
        Box.Shape.Paths.RemoveAt(1);
        Box.Shape.StrokeWidth = 8;
        Box.Shape.Stroke = "#0000FF";
        Check(Near(At(Render(Box), 160, 61), (0, 0, 255), 30), $"A stroke should run along the edge, got {At(Render(Box), 160, 61)}");

        TimelineClip Matted = Still(White);
        Matted.Matte = MatteMode.Alpha;
        TimelineClip Hole = new() { Kind = MediaKind.Shape, OutPoint = 2, Shape = new ShapeStyle { Width = 100, Height = 60 } };
        byte[] Matte = Render(Stack(Matted, Hole));
        Check(Near(At(Matte, 160, 90), (255, 255, 255), 3) && Near(At(Matte, 20, 20), (0, 0, 0), 2), "An alpha matte should show the clip only where the track above has picture");
        Matted.Matte = MatteMode.AlphaInverted;
        byte[] Outside = Render(Stack(Matted, Hole));
        Check(Near(At(Outside, 160, 90), (0, 0, 0), 2) && Near(At(Outside, 20, 20), (255, 255, 255), 3), "An inverted matte should show the clip outside the shape");

        TimelineClip Qualified = Still(Split, Effect("Color", ("Saturation", 0), ("Qualify", 1), ("HueCentre", 0), ("HueWidth", 40), ("Softness", 0)));
        byte[] Picked = Render(Qualified);
        (int R, int G, int B) Left = At(Picked, 40, 90);
        (int R, int G, int B) Right = At(Picked, 280, 90);
        Check(Math.Abs(Left.R - Left.G) < 6 && Right.G > Right.R + 100, $"A qualified grade should only change the selected hue, got {Left} and {Right}");

        TimelineClip Adjust = new() { Kind = MediaKind.Adjustment, OutPoint = 2, Effects = [Effect("Color", ("Saturation", 0))] };
        (int R, int G, int B) Flat = At(Render(Stack(Still(Split), Adjust)), 40, 90);
        Check(Math.Abs(Flat.R - Flat.G) < 6 && Math.Abs(Flat.G - Flat.B) < 6, $"An adjustment layer should grade everything under it, got {Flat}");

        byte[] Source = Render(Still(Bars));
        foreach (string Kind in new[] { "Blur", "Glow", "Sharpen", "Grain", "Vignette", "Distort", "Chromatic", "Key" }.Concat(ShaderEffects.All.Select(Definition => Definition.Kind)))
        {
            byte[] Changed = Render(Still(Bars, Kind == "Deflicker" ? Effect(Kind, ("Gain", 0.7)) : new ClipEffect { Kind = Kind }));
            Check(Changed.Length == Source.Length && Difference(Source, Changed) > 0.2, $"The {Kind} effect should change the picture");
            Check(!Compositor.ShaderErrors.ContainsKey(Kind), $"The {Kind} shader should compile: {Compositor.ShaderErrors.GetValueOrDefault(Kind)}");
        }

        Check(EffectCatalog.BuiltIn.Where(Definition => !Definition.IsAudio).All(Definition => Definition.Group.Length > 0), "Every built-in picture effect should sit in a group of the Add effect menu");
        byte[] Leaving = Render(Still(Bars));
        byte[] Arriving = Render(Still(Pattern));
        foreach (TransitionKind Kind in Enum.GetValues<TransitionKind>().Where(Kind => Kind >= TransitionKind.WipeLeft))
        {
            TimelineClip First = Still(Bars);
            TimelineClip Second = Still(Pattern);
            (Second.Start, Second.Transition, Second.TransitionSeconds) = (2, Kind, 1);
            ProjectState Edit = Canvas(First);
            Edit.Tracks[0].Clips.Add(Second);
            foreach (double Time in new[] { 2.3, 2.7 })
            {
                byte[] During = Render(Edit, Time);
                Check(Difference(During, Leaving) > 0.2 && Difference(During, Arriving) > 0.2, $"{Kind} should show something between the two shots at {Time} s");
            }

            Check(Difference(Render(Edit, 3.5), Arriving) < 0.01, $"{Kind} should end on the incoming shot");
            Check(!Compositor.ShaderErrors.ContainsKey("TransitionMask") && !Compositor.ShaderErrors.ContainsKey("TransitionDip"), "The transition shaders should compile");
        }

        Check(Near(At(Render(Still(Gray, Effect("Invert"))), 160, 90), (127, 127, 127), 3) && Near(At(Render(Still(White, Effect("Invert"))), 160, 90), (0, 0, 0), 3), "Invert should turn white black and leave middle gray");
        byte[] Boxed = Render(Still(White, Effect("Letterbox", ("Aspect", 2.39))));
        Check(Near(At(Boxed, 160, 2), (0, 0, 0), 2) && Near(At(Boxed, 160, 90), (255, 255, 255), 2), "A 2.39 letterbox on a 16:9 frame should black out the top and keep the middle");
        byte[] Mirrored = Render(Still(Split, Effect("Mirror")));
        Check(Near(At(Mirrored, 300, 90), At(Mirrored, 20, 90), 6) && At(Mirrored, 300, 90).R > 150, "Mirror should copy the left half onto the right");

        Check(At(Render(Still(White, new ClipEffect { Kind = "Vignette" })), 2, 2).R < 200, "A vignette should darken the corners");
        Check(At(Render(Still(Gray, new ClipEffect { Kind = "Key", Values = new() { ["Hue"] = 0, ["Tolerance"] = 0.3 } })), 160, 90).R > 100, "Keying should leave grays alone");

        ClipEffect Grade = Effect("Color", ("Exposure", 0.3), ("Saturation", 1.3), ("GainRed", 0.1), ("Contrast", 0.2));
        Grade.Curves["Master"] = [new(0, 0), new(0.5, 0.58), new(1, 1)];
        string Cube = Path.Combine(Folder, "grade.cube");
        CubeLut.Bake([Grade]).Save(Cube, "Smoke grade");
        CubeLut? Loaded = CubeLut.Load(Cube);
        Check(Loaded is { Size: 33 }, "A baked LUT should load back");
        byte[] Graded = Render(Still(Bars, Grade));
        byte[] Cubed = Render(Still(Bars, new ClipEffect { Kind = "Lut", Path = Cube }));
        double LutError = Difference(Graded, Cubed);
        Check(LutError < 3, $"A LUT made from a grade should reproduce it, it's {LutError:0.00} levels away");

        TimelineClip Looked = Still(Bars, Effect("Blur", ("Radius", 6)), Effect("Color", ("Exposure", 0.4)));
        ProjectState Project = Canvas(Looked, Box);
        Looked.Masks.Add(new ClipMask { Points = ClipMask.Ellipse(0.5, 0.5, 0.4, 0.4), Feather = 20 });
        Looked.Animation.Add(new PropertyKeyframe(Looked.Effects[0].Key("Radius"), 0, 0));
        Looked.Animation.Add(new PropertyKeyframe(Looked.Effects[0].Key("Radius"), 1, 20));
        IReadOnlyList<double> Times = FfmpegExportService.FrameTimes(Project);
        List<string> Exported = [];
        using (OffscreenRenderer Export = new(Project, new Dictionary<TimelineClip, GpuFrame?>()))
        {
            Export.Render(Times, (_, Pixels) => Exported.Add(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Pixels))), CancellationToken.None);
        }

        using (OffscreenRenderer Preview = new(Project, new Dictionary<TimelineClip, GpuFrame?>()))
        {
            foreach (int Index in new[] { 0, 15, 29, 45 })
            {
                Check(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Preview.RenderOne(Times[Index]))) == Exported[Index], $"Preview frame {Index} with effects should match the export");
            }
        }

        Check(Exported[0] != Exported[29], "An animated effect should change between frames");
        ProjectState Copy = ProjectService.Deserialize(ProjectService.Serialize(Project));
        TimelineClip Saved = Copy.Tracks[1].Clips[0];
        Check(Saved.Effects.Count == 2 && Saved.Masks.Count == 1 && Copy.Tracks[0].Clips[0].Shape?.Width == 100 && Saved.Effects[0].Value("Radius") == 6, "Effects, masks and shapes should survive saving");

        await CheckTrackingAsync(Ffmpeg, Folder);
        CheckSharing();
        await CheckOpticalFlowAsync(Ffmpeg, Folder);
        await ProjectChecks.OnUi(() => CheckRenderingAsync(Ffmpeg, Folder, Bars));
        await ProjectChecks.OnUi(() => CheckColorAsync(Gray, Split));

        string Output = Path.Combine(Folder, "looks.mp4");
        Stopwatch Timer = Stopwatch.StartNew();
        Project.EncoderPreference = "CPU (libx264)";
        await new FfmpegExportService().ExportAsync(Project, Output, FfmpegExportService.Presets[4], new Progress<double>(), CancellationToken.None);
        Check(new FileInfo(Output).Length > 1000, "A project with effects, masks and shapes should export");
        Console.WriteLine($"Looks exported in {Timer.Elapsed.TotalSeconds:0.00}s");
    }

    private static async Task CheckTrackingAsync(string Ffmpeg, string Folder)
    {
        string Background = Path.Combine(Folder, "track-background.png");
        string Patch = Path.Combine(Folder, "track-patch.png");
        string Moving = Path.Combine(Folder, "moving.mp4");
        string Shaky = Path.Combine(Folder, "shaky.mp4");
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", "testsrc2=s=640x360", "-frames:v", "1", Background);
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", "testsrc=s=80x80", "-frames:v", "1", Patch);
        await Run(Ffmpeg, "-y", "-loop", "1", "-i", Background, "-loop", "1", "-i", Patch, "-filter_complex", "[0][1]overlay=x='100+t*120':y='140+t*20',format=yuv420p",
            "-t", "2", "-r", "30", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", Moving);
        await Run(Ffmpeg, "-y", "-loop", "1", "-i", Background, "-vf", "crop=600:320:'20+10*sin(t*20)':'20+8*cos(t*17)',format=yuv420p",
            "-t", "2", "-r", "30", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", Shaky);

        MotionTracker.Frames Frames = await MotionTracker.ReadAsync(Moving, 0, 2, 30, CancellationToken.None);
        Check(Frames.Pictures.Count >= 58, $"Tracking should read every frame, got {Frames.Pictures.Count}");
        List<PathPoint> Box = ClipMask.Rectangle(100 / 640.0, 140 / 360.0, 180 / 640.0, 220 / 360.0);
        List<PathKey> Keys = MotionTracker.TrackMask(Frames, Box, 0, 30);
        Check(Keys.Count >= 58, $"The mask should be tracked through the whole clip, got {Keys.Count} keys");
        PathKey Late = Keys.First(Key => Math.Abs(Key.Time - 1.5) < 0.02);
        double CentreX = Late.Points.Average(Point => Point.X) * 640;
        double CentreY = Late.Points.Average(Point => Point.Y) * 360;
        Check(Math.Abs(CentreX - 320) < 4 && Math.Abs(CentreY - 210) < 4, $"A tracked mask should follow the subject to (320, 210), it reached ({CentreX:0.0}, {CentreY:0.0})");

        MotionTracker.Frames Shake = await MotionTracker.ReadAsync(Shaky, 0, 2, 30, CancellationToken.None);
        List<(double Local, double X, double Y, double Turn)> Corrections = MotionTracker.Steady(Shake, 0, 30);
        double[] Expected = Corrections.Select(Item => 10 * Math.Sin(20 * Item.Local)).ToArray();
        double[] Found = Corrections.Select(Item => Item.X * 600).ToArray();
        double Match = Correlation(Expected, Found);
        Check(Match > 0.9, $"Stabilizing should counter the shake, the correction only matches it by {Match:0.00}");
    }

    private static async Task CheckColorAsync(string Gray, string Split)
    {
        Sequence.App.ViewModels.MainViewModel Editor = new();
        Editor.LoadProject(new ProjectState { CanvasWidth = Width, CanvasHeight = Height, FramesPerSecond = 30 });
        TimelineClip Halves = Still(Split);
        Editor.Project.Assets.Add(Halves.Asset!);
        Editor.Project.Tracks[0].Clips.Add(Halves);
        Editor.NotifyTimelineChanged();
        Editor.Select([Halves], Halves);
        Editor.AddModelMask(MaskStore.BuiltIn.Id);
        Check(Editor.PickingSubject is not null, "Adding an object mask should ask for a click on the subject");
        await Editor.PickSubjectAtAsync(Width * 0.25, Height * 0.5);
        byte[] Kept = Render(Editor.Project, 0.5);
        Check(At(Kept, 60, 90).R > 180 && Near(At(Kept, 260, 90), (0, 0, 0), 4), $"An object mask should keep the picked colour and cut the rest, got {At(Kept, 60, 90)} and {At(Kept, 260, 90)}");
        ClipMask Object = Halves.Masks.Single();
        Editor.SetMask(Object, Mask => Mask.Invert = true);
        byte[] Inverted = Render(Editor.Project, 0.5);
        Check(Near(At(Inverted, 60, 90), (0, 0, 0), 4) && At(Inverted, 260, 90).G > 150, "An inverted object mask should cut the picked colour");
        Editor.SetMask(Object, Mask => (Mask.Invert, Mask.ForEffects) = (false, true));
        Halves.Effects.Add(Effect("Color", ("Saturation", 0)));
        Halves.Effects[0].LimitToMask = true;
        Halves.NotifyLook();
        byte[] Limited = Render(Editor.Project, 0.5);
        (int R, int G, int B) Left = At(Limited, 60, 90);
        Check(Math.Abs(Left.R - Left.G) < 8 && At(Limited, 260, 90).G > 150, $"A grade limited to an object mask should only change the object, got {Left} and {At(Limited, 260, 90)}");

        Sequence.App.Services.PluginService Host = new(Path.Combine(Path.GetTempPath(), $"SequenceMasks-{Guid.NewGuid():N}"));
        Host.RegisterMaskModel(new TopHalf());
        Check(Editor.MaskModelChoices.Any(Model => Model.Id == "smoke.top"), "A mask model from a plugin should be offered");
        TimelineClip Plain = Still(Gray);
        Editor.Project.Assets.Add(Plain.Asset!);
        Editor.Project.Tracks[0].Clips.Clear();
        Editor.Project.Tracks[0].Clips.Add(Plain);
        Editor.NotifyTimelineChanged();
        Editor.Select([Plain], Plain);
        Editor.AddModelMask("smoke.top");
        await Editor.PickSubjectAtAsync(160, 40);
        byte[] Top = Render(Editor.Project, 0.5);
        Check(Near(At(Top, 160, 30), (128, 128, 128), 4) && Near(At(Top, 160, 150), (0, 0, 0), 4), "A plugin mask model should decide what the mask keeps");

        Editor.LoadProject(new ProjectState { CanvasWidth = Width, CanvasHeight = Height, FramesPerSecond = 30 });
        TimelineClip Bright = Still(Gray, Effect("Color", ("Exposure", 0.5)));
        TimelineClip Dull = Still(Gray);
        Dull.Start = 2;
        Editor.Project.Assets.Add(Bright.Asset!);
        Editor.Project.Tracks[0].Clips.Add(Bright);
        Editor.Project.Tracks[0].Clips.Add(Dull);
        Editor.NotifyTimelineChanged();
        Editor.Select([Bright], Bright);
        Editor.PlayheadSeconds = 0.5;
        await Editor.GrabStillAsync();
        GradeStill Reference = Editor.Project.Stills.Single();
        Check(File.Exists(Reference.ImagePath) && Reference.Grade.Count == 1 && Editor.StillViews.Single().Picture is not null, "Grabbing a still should save the frame and its grade to the gallery");
        Editor.Select([Dull], Dull);
        Editor.ApplyStill(Reference);
        Check(Dull.Effects.Single().Kind == "Color" && Dull.Effects[0].Id != Reference.Grade[0].Id && Math.Abs(Dull.Effects[0].Value("Exposure") - 0.5) < 1e-9, "Applying a still should copy its grade");
        Editor.Undo();
        Dull = Editor.Project.Tracks[0].Clips.Single(Clip => Clip.Start == 2);
        Reference = Editor.Project.Stills.Single();
        Check(Dull.Effects.Count == 0 && Editor.StillViews.Single().Still == Reference, "Applying a still's grade should undo in one step and keep the gallery");
        Editor.Select([Dull], Dull);
        Editor.PlayheadSeconds = 2.5;
        await Editor.MatchStillAsync(Reference);
        (int R, int G, int B) Matched = At(Render(Editor.Project, 2.5), 160, 90);
        Check(Near(Matched, (181, 181, 181), 8), $"Matching to a still should bring the shot to the still's colours, got {Matched}");
        Editor.CompareStill(Reference);
        Check(Editor.IsComparing && Editor.ComparedPicture is not null, "Comparing should show the still in the viewer");
        Editor.CompareStill(Reference);
        Check(!Editor.IsComparing, "Comparing again should stop");
    }

    private sealed class TopHalf : Sequence.PluginSdk.IMaskModel
    {
        public string Id => "smoke.top";
        public string DisplayName => "Top half";

        public Task<byte[]> SegmentAsync(Sequence.PluginSdk.MaskRequest Request, CancellationToken CancellationToken) =>
            Task.FromResult(Enumerable.Range(0, Request.Width * Request.Height).Select(Index => (byte)(Index / Request.Width < Request.Height / 2 ? 255 : 0)).ToArray());
    }

    private static async Task CheckRenderingAsync(string Ffmpeg, string Folder, string Bars)
    {
        string Scenes = Path.Combine(Folder, "scenes.mp4");
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", $"color=c=red:s={Width}x{Height}:d=1:r=30", "-f", "lavfi", "-i", $"testsrc2=s={Width}x{Height}:d=1:r=30",
            "-f", "lavfi", "-i", $"color=c=blue:s={Width}x{Height}:d=1:r=30", "-filter_complex", "[0][1][2]concat=n=3:v=1,format=yuv420p", "-c:v", "libx264", "-preset", "ultrafast", Scenes);
        MediaAsset Shots = new() { FilePath = Scenes, Name = "scenes.mp4", Kind = MediaKind.Video };
        await MediaImportService.ProbeAsync(Shots);
        Sequence.App.ViewModels.MainViewModel Editor = new();
        Editor.LoadProject(new ProjectState { CanvasWidth = Width, CanvasHeight = Height, FramesPerSecond = 30 });
        Editor.Project.Assets.Add(Shots);
        TimelineClip Whole = new() { Asset = Shots, AssetId = Shots.Id, FilePath = Scenes, Kind = MediaKind.Video, InPoint = 0.5, OutPoint = 3 };
        Editor.Project.Tracks[0].Clips.Add(Whole);
        Editor.NotifyTimelineChanged();
        Editor.Select([Whole], Whole);
        await Editor.DetectScenesAsync();
        double[] Starts = [.. Editor.Project.Tracks[0].Clips.Select(Clip => Clip.Start).Order()];
        Check(Starts.Length == 3 && Math.Abs(Starts[1] - 0.5) < 0.05 && Math.Abs(Starts[2] - 1.5) < 0.05, $"Scene detection should cut at each change of shot, got {string.Join(", ", Starts.Select(Start => Start.ToString("0.00")))}");

        Editor.LoadProject(new ProjectState { CanvasWidth = Width, CanvasHeight = Height, FramesPerSecond = 30 });
        MediaAsset Picture = new() { FilePath = Bars, Kind = MediaKind.Image, Width = Width, Height = Height };
        Editor.Project.Assets.Add(Picture);
        TimelineClip Styled = new() { Asset = Picture, AssetId = Picture.Id, FilePath = Bars, Kind = MediaKind.Image, OutPoint = 1, Zoom = 0.7, Rotation = 10, Effects = [Effect("Blur", ("Radius", 6))] };
        Editor.Project.Tracks[0].Clips.Add(Styled);
        Editor.NotifyTimelineChanged();
        byte[] Live = Render(Editor.Project, 0.5);
        Editor.Select([Styled], Styled);
        await Editor.RenderInPlaceAsync(Path.Combine(Folder, "Rendered"));
        TimelineClip Baked = Editor.Project.Tracks[0].Clips.Single();
        double Gap = Difference(Live, Render(Editor.Project, 0.5));
        Check(Baked.Kind == MediaKind.Video && Baked.Effects.Count == 0 && Baked.Original is { Length: > 0 } && Gap < 3, $"Rendering in place should bake the look into a new file that looks the same, they differ by {Gap:0.00}");
        Editor.RestoreOriginal();
        TimelineClip Back = Editor.Project.Tracks[0].Clips.Single();
        Check(Back.Kind == MediaKind.Image && Back.Effects.Count == 1 && Math.Abs(Back.Zoom - 0.7) < 1e-9, "Restoring should bring back the clip with its effects");

        Editor.PlayheadSeconds = 0;
        Editor.SetRangeIn();
        Editor.PlayheadSeconds = 1;
        Editor.SetRangeOut();
        await Editor.CacheRangeAsync();
        List<Layer>? Cached = Editor.Cache.Swap(Editor.Project, Editor.TimelineVersion, 0.5);
        Check(Cached is [{ Clip.Kind: MediaKind.Video }] && File.Exists(Cached[0].Clip.FilePath), "A cached range should play from one rendered file");
        ProjectState FromCache = Canvas(new TimelineClip { Asset = Cached![0].Clip.Asset, FilePath = Cached[0].Clip.FilePath, Kind = MediaKind.Video, OutPoint = 1, Fit = FitMode.Fit });
        Gap = Difference(Live, Render(FromCache, 0.5));
        Check(Gap < 4, $"The cached frames should match the live render, they differ by {Gap:0.00}");
        Editor.Checkpoint(() => Editor.Project.Tracks[0].Clips.Single().Zoom = 0.5);
        Check(Editor.Cache.Swap(Editor.Project, Editor.TimelineVersion, 0.5) is null, "Changing a cached clip should stop the cache being used");
        Editor.Undo();
        Check(Editor.Cache.Swap(Editor.Project, Editor.TimelineVersion, 0.5) is not null, "Undoing the change should make the cache good again");
        Editor.ClearCache();
        Check(Editor.Cache.Swap(Editor.Project, Editor.TimelineVersion, 0.5) is null && !Directory.Exists(RenderCache.Folder), "Clearing the cache should delete it");
    }

    private static async Task CheckOpticalFlowAsync(string Ffmpeg, string Folder)
    {
        string Background = Path.Combine(Folder, "flow-background.png");
        string Patch = Path.Combine(Folder, "flow-patch.png");
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", $"color=c=0x606060:s={Width}x{Height}", "-frames:v", "1", Background);
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", "testsrc=s=60x60", "-frames:v", "1", Patch);
        List<MediaAsset> Assets = [];
        foreach (int Rate in new[] { 10, 40 })
        {
            string Output = Path.Combine(Folder, $"flow-{Rate}.mp4");
            await Run(Ffmpeg, "-y", "-framerate", $"{Rate}", "-loop", "1", "-i", Background, "-framerate", $"{Rate}", "-loop", "1", "-i", Patch, "-filter_complex", "[0][1]overlay=x='30+t*120':y=60,format=yuv420p",
                "-t", "2", "-r", $"{Rate}", "-c:v", "libx264", "-preset", "ultrafast", "-qp", "0", Output);
            MediaAsset Asset = new() { FilePath = Output, Name = Path.GetFileName(Output), Kind = MediaKind.Video };
            await MediaImportService.ProbeAsync(Asset);
            Assets.Add(Asset);
        }

        TimelineClip Slowed(bool Flow) => new() { Asset = Assets[0], AssetId = Assets[0].Id, FilePath = Assets[0].FilePath, Kind = MediaKind.Video, OutPoint = 2, Speed = 0.25, FrameBlend = !Flow, OpticalFlow = Flow };
        byte[] Want = Render(Canvas(new TimelineClip { Asset = Assets[1], AssetId = Assets[1].Id, FilePath = Assets[1].FilePath, Kind = MediaKind.Video, OutPoint = 2 }), 1.051);
        double Blended = Difference(Want, Render(Canvas(Slowed(false)), 4.2));
        double Flowed = Difference(Want, Render(Canvas(Slowed(true)), 4.2));
        Check(Flowed < Blended * 0.6, $"Optical flow should draw the in-between frame much closer to the real one than blending, the error is {Flowed:0.00} against {Blended:0.00}");
    }

    private static void CheckSharing()
    {
        Sequence.App.ViewModels.MainViewModel Editor = new();
        TimelineClip First = new() { Kind = MediaKind.Shape, Name = "One", OutPoint = 3, Shape = new ShapeStyle() };
        TimelineClip Second = new() { Kind = MediaKind.Shape, Name = "Two", OutPoint = 3, Start = 3, Shape = new ShapeStyle() };
        Editor.Project.Tracks[0].Clips.Add(First);
        Editor.Project.Tracks[0].Clips.Add(Second);
        Editor.Select([First, Second], First);
        Editor.AddEffect("Blur");
        ClipEffect Shared = First.Effects.Single();
        Editor.ShareEffect(Shared);
        Editor.Select([First], First);
        Editor.Animated[Shared.Key("Radius")] = 40;
        Check(Second.Effects.Single().Value("Radius") == 40 && Second.Effects.Single().LinkId == Shared.LinkId, "A shared effect should follow changes made on another clip");
        Editor.UnlinkEffect(Shared);
        Editor.Animated[Shared.Key("Radius")] = 5;
        Check(Second.Effects.Single().Value("Radius") == 40, "An unlinked effect should stop following");

        string Preset = Path.Combine(Sequence.App.ViewModels.MainViewModel.EffectPresetDirectory(), "Smoke look.json");
        Editor.SaveEffectPreset(Preset);
        Editor.Select([Second], Second);
        Editor.ApplyEffectPreset("Smoke look");
        Check(Second.Effects.Count == 2 && Second.Effects[1].Value("Radius") == 5 && Second.Effects[1].Id != Shared.Id, "An effect preset should add copies of the saved effects");
        Editor.Undo();
        Check(Editor.Project.EveryClip.Single(Clip => Clip.Name == "Two").Effects.Count == 1, "Applying a preset should be one undo step");
    }

    private static double Correlation(double[] Left, double[] Right)
    {
        double MeanLeft = Left.Average();
        double MeanRight = Right.Average();
        double Top = Left.Zip(Right, (A, B) => (A - MeanLeft) * (B - MeanRight)).Sum();
        double Bottom = Math.Sqrt(Left.Sum(A => (A - MeanLeft) * (A - MeanLeft)) * Right.Sum(B => (B - MeanRight) * (B - MeanRight)));
        return Bottom == 0 ? 0 : Top / Bottom;
    }

    private static ClipEffect Effect(string Kind, params (string Name, double Value)[] Values) =>
        new() { Kind = Kind, Values = Values.ToDictionary(Item => Item.Name, Item => Item.Value) };

    private static TimelineClip Still(string FilePath, params ClipEffect[] Effects) => Still(FilePath, BlendMode.Normal, Effects);

    private static TimelineClip Still(string FilePath, BlendMode Blend, params ClipEffect[] Effects)
    {
        MediaAsset Asset = new() { FilePath = FilePath, Kind = MediaKind.Image, Width = Width, Height = Height };
        return new TimelineClip { Asset = Asset, AssetId = Asset.Id, FilePath = FilePath, Kind = MediaKind.Image, OutPoint = 2, Blend = Blend, Effects = [.. Effects] };
    }

    private static ProjectState Stack(params TimelineClip[] Clips) => Canvas(Clips);

    private static ProjectState Canvas(params TimelineClip[] Clips)
    {
        ProjectState Project = new() { CanvasWidth = Width, CanvasHeight = Height, FramesPerSecond = 30 };
        Project.Tracks.Clear();
        foreach (TimelineClip Clip in Clips)
        {
            Track Track = new() { Name = $"V{Project.Tracks.Count + 1}", Kind = TrackKind.Video };
            Track.Clips.Add(Clip);
            Project.Tracks.Insert(0, Track);
        }

        Project.Tracks.Add(new Track { Name = "A1", Kind = TrackKind.Audio });
        return Project;
    }

    private static byte[] Render(TimelineClip Clip) => Render(Canvas(Clip));

    private static byte[] Render(ProjectState Project, double Time = 0.5)
    {
        using OffscreenRenderer Renderer = new(Project, new Dictionary<TimelineClip, GpuFrame?>());
        return Renderer.RenderOne(Time);
    }

    private static (int R, int G, int B) At(byte[] Pixels, int X, int Y)
    {
        int Offset = (Y * Width + X) * 4;
        return (Pixels[Offset + 2], Pixels[Offset + 1], Pixels[Offset]);
    }

    private static bool Near((int R, int G, int B) Actual, (int R, int G, int B) Expected, int Tolerance) =>
        Math.Abs(Actual.R - Expected.R) <= Tolerance && Math.Abs(Actual.G - Expected.G) <= Tolerance && Math.Abs(Actual.B - Expected.B) <= Tolerance;

    private static double Difference(byte[] Expected, byte[] Actual)
    {
        double Total = 0;
        for (int Index = 0; Index < Expected.Length; Index++)
        {
            Total += Math.Abs(Expected[Index] - Actual[Index]);
        }

        return Total / Expected.Length;
    }

    private static async Task Run(string Ffmpeg, params string[] Arguments)
    {
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in Arguments)
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        string Error = await Process.StandardError.ReadToEndAsync();
        await Process.WaitForExitAsync();
        Check(Process.ExitCode == 0, Error);
    }

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
