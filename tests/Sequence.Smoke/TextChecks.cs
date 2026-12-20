using System.Security.Cryptography;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;

internal static class TextChecks
{
    public static async Task RunAsync(string Folder)
    {
        TimelineClip Plain = Words("Hello world");
        TimelineClip Spaced = Words("Hello world");
        Spaced.TextTracking = 20;
        Dictionary<TimelineClip, GpuFrame?> Sizes = await FfmpegExportService.TextImagesAsync(Canvas(Plain, Spaced));
        int Narrow = Sizes[Plain]!.Width;
        int Wide = Sizes[Spaced]!.Width;
        Check(Wide - Narrow is > 150 and < 260, $"Tracking 20 over ten gaps should widen the text by about 200 pixels, got {Wide - Narrow}");

        TimelineClip Typed = Words("Hello world");
        Typed.TextReveal = TextReveal.Typewriter;
        Typed.TextRevealUnit = TextUnit.Character;
        Typed.TextRevealSeconds = 1;
        ProjectState Typing = Canvas(Typed);
        byte[] Early = await Render(Typing, 0.05);
        byte[] Done = await Render(Typing, 2);
        Typed.TextReveal = TextReveal.None;
        byte[] Still = await Render(Typing, 2);
        Check(Lit(Early) > 0 && Lit(Early) < Lit(Done) / 5, $"A typewriter should show only the first letter at the start, {Lit(Early)} lit pixels against {Lit(Done)}");
        Check(Hash(Done) == Hash(Still), "A finished reveal should look exactly like the plain title");

        TimelineClip Popped = Words("Big news today");
        Popped.TextReveal = TextReveal.Pop;
        Popped.TextRevealUnit = TextUnit.Word;
        Popped.TextRevealSeconds = 0.8;
        ProjectState Popping = Canvas(Popped);
        Check(Hash(await Render(Popping, 0.3)) != Hash(await Render(Popping, 2)) && Lit(await Render(Popping, 0.02)) < Lit(await Render(Popping, 2)), "A word pop should build up over time");

        TimelineClip Plain2 = Words("Hello world");
        string Settled = Hash(await Render(Canvas(Plain2), 2));
        foreach (TextReveal Style in new[] { TextReveal.Drop, TextReveal.Slide, TextReveal.Bounce, TextReveal.Stamp, TextReveal.Flicker })
        {
            TimelineClip Animated = Words("Hello world");
            Animated.TextReveal = Style;
            Animated.TextRevealUnit = TextUnit.Character;
            ProjectState Scene = Canvas(Animated);
            Check(Hash(await Render(Scene, 0.2)) != Settled && Hash(await Render(Scene, 2)) == Settled, $"{Style} should move the letters in and then settle on the plain title");
        }

        TimelineClip Leaving = Words("Hello world");
        Leaving.TextExit = TextReveal.Typewriter;
        Leaving.TextRevealUnit = TextUnit.Character;
        ProjectState Exit = Canvas(Leaving);
        Check(Hash(await Render(Exit, 2)) == Settled && Lit(await Render(Exit, 3.97)) < Lit(await Render(Exit, 2)) / 5, "An out animation should leave the title alone until the end, then take it away");
        TimelineClip Waving = Words("Hello world");
        Waving.TextReveal = TextReveal.Wave;
        ProjectState Wave = Canvas(Waving);
        Check(Hash(await Render(Wave, 1.2)) != Hash(await Render(Wave, 1.45)) && Lit(await Render(Wave, 0)) > Lit(Done) / 2, "A wave should keep the whole title visible and keep moving");

        TimelineClip Styled = Words("Shadow");
        Styled.TextShadow = true;
        Styled.TextGradient = true;
        Styled.TextStroke2 = 4;
        Check(Hash(await Render(Canvas(Styled), 1)) != Hash(await Render(Canvas(Words("Shadow")), 1)), "Shadows, gradients and a second stroke should change the title");

        TimelineClip Sung = Words("one two");
        Sung.TextKaraoke = true;
        Sung.TextHighlightColor = "#FF0000";
        Sung.WordTimes = [0, 2];
        ProjectState Singing = Canvas(Sung);
        double? First = RedAcross(await Render(Singing, 1), 960);
        double? Second = RedAcross(await Render(Singing, 3), 960);
        Sung.TextKaraoke = false;
        Check(First < 480 && Second > 480 && RedAcross(await Render(Singing, 1), 960) is null, $"Karaoke should colour the first word, then the second, got red around {First:0} then {Second:0}");

        string Source = Path.Combine(Folder, "captions.srt");
        File.WriteAllText(Source, "1\n00:00:01,250 --> 00:00:03,040\nHello there\n\n2\n00:00:03,500 --> 00:00:05,999\nTwo lines\nof text\n\n3\n00:01:02,007 --> 00:01:04,000\n<i>Last</i>\n");
        List<Cue> Read = Captions.Read(Source);
        ProjectState Captioned = new() { CanvasWidth = 640, CanvasHeight = 360 };
        Track Lane = new() { Name = "V2", Kind = TrackKind.Video, IsCaptions = true };
        Captioned.Tracks.Insert(0, Lane);
        foreach (Cue Cue in Read)
        {
            Lane.Clips.Add(Captions.Clip(Cue, false));
        }

        string Written = Path.Combine(Folder, "round.srt");
        Captions.Write(Captions.From(Captioned), Written);
        List<Cue> Again = Captions.Read(Written);
        Check(Read.Count == 3 && Read[1].Text == "Two lines\nof text" && Read[2].Text == "Last" && Read.SequenceEqual(Again), "An imported SRT should round-trip with unchanged timing");
        foreach (string Extension in new[] { ".vtt", ".ass" })
        {
            string Other = Path.ChangeExtension(Written, Extension);
            Captions.Write(Read, Other);
            List<Cue> Back = Captions.Read(Other);
            Check(Back.Count == 3 && Back.Zip(Read).All(Pair => Math.Abs(Pair.First.Start - Pair.Second.Start) < 0.011 && Math.Abs(Pair.First.End - Pair.Second.End) < 0.011 && Pair.First.Text == Pair.Second.Text),
                $"Captions should survive a trip through {Extension}");
        }

        File.WriteAllText(Path.Combine(Folder, "styled.vtt"), "WEBVTT\n\nNOTE a comment\n\n00:00.500 --> 00:02.000 align:start\n<b>Hi</b>\n");
        Check(Captions.Read(Path.Combine(Folder, "styled.vtt")) is [{ Start: 0.5, End: 2, Text: "Hi" }], "WebVTT cues with settings and tags should import");

        Captioned.Tracks[1].Clips.Add(new TimelineClip { Kind = MediaKind.Shape, OutPoint = 6, Shape = new ShapeStyle { Width = 100, Height = 100 } });
        Captioned.CaptionExport = "Sidecar file";
        Captioned.EncoderPreference = "CPU (libx264)";
        string Video = Path.Combine(Folder, "captioned.mp4");
        await new FfmpegExportService().ExportAsync(Captioned, Video, FfmpegExportService.Presets[4], new Progress<double>(), CancellationToken.None);
        Check(File.Exists(Path.ChangeExtension(Video, ".srt")) && Captions.Read(Path.ChangeExtension(Video, ".srt")).Count == 3, "A sidecar export should write the captions next to the video");
        Check(!RenderPlan.At(Captions.WithoutCaptions(Captioned), 2).Any(Layer => Layer.Clip.Kind == MediaKind.Text), "A sidecar export should leave captions out of the picture");

        ProjectState Library = new() { CanvasWidth = 1920, CanvasHeight = 1080 };
        TimelineClip Bar = new() { Kind = MediaKind.Shape, OutPoint = 3, Shape = new ShapeStyle { Width = 600, Height = 100 }, Animation = [new("OffsetX", 0, -0.5), new("OffsetX", 1, 0)] };
        TimelineClip Name = Words("Your name");
        Name.TextReveal = TextReveal.Rise;
        Name.Start = 0.2;
        Library.Tracks[0].Clips.Add(Bar);
        Library.Tracks.Insert(0, new Track { Name = "V2", Kind = TrackKind.Video, Clips = [Name] });
        string Saved = Path.Combine(Folder, $"Lower{Sequence.App.Config.TemplateExtension}");
        Templates.Save(Templates.Capture(Library, [Bar, Name], "Lower"), Saved);
        ProjectState Template = ProjectService.Deserialize(File.ReadAllText(Saved));
        IReadOnlyList<TemplateField> Fields = Templates.Fields(Template);
        ProjectState Fresh = new() { CanvasWidth = 1280, CanvasHeight = 720 };
        List<TimelineClip> Placed = Templates.Insert(Fresh, Template, new Dictionary<Guid, string> { [Fields[0].ClipId] = "Ada Lovelace" }, 2, () =>
        {
            Track Added = new() { Name = $"V{Fresh.Tracks.Count + 1}", Kind = TrackKind.Video };
            Fresh.Tracks.Insert(0, Added);
            return Added;
        });
        TimelineClip Moving = Placed.Single(Clip => Clip.Kind == MediaKind.Shape);
        TimelineClip Typing2 = Placed.Single(Clip => Clip.Kind == MediaKind.Text);
        double Before = RenderPlan.At(Fresh, 2.1).Single(Layer => Layer.Clip == Moving).Destination.X;
        double After = RenderPlan.At(Fresh, 3.5).Single(Layer => Layer.Clip == Moving).Destination.X;
        Check(Fields.Count == 1 && Typing2.Text == "Ada Lovelace" && Typing2.TextReveal == TextReveal.Rise && Moving.Animation.Count == 2 && After > Before + 100 && Moving.Id != Bar.Id,
            "A template applied to a new project should keep its animation and take the new text");
        Check(Templates.BuiltIn().Any(Item => Item.EveryClip.Any(Clip => Clip.TextReveal == TextReveal.Typewriter)) && Templates.BuiltIn().Any(Item => Item.EveryClip.Any(Clip => Clip is { TextReveal: TextReveal.Pop, TextRevealUnit: TextUnit.Word })),
            "Typewriter and word pop-in presets should ship");
        Console.WriteLine("Text checks passed");
    }

    private static TimelineClip Words(string Text) => new() { Kind = MediaKind.Text, Text = Text, OutPoint = 4, FontSize = 72, Outline = false };

    private static ProjectState Canvas(params TimelineClip[] Clips)
    {
        ProjectState Project = new() { CanvasWidth = 960, CanvasHeight = 540, FramesPerSecond = 30 };
        foreach (TimelineClip Clip in Clips)
        {
            Project.Tracks[0].Clips.Add(Clip);
        }

        return Project;
    }

    private static async Task<byte[]> Render(ProjectState Project, double Time)
    {
        Dictionary<TimelineClip, GpuFrame?> Texts = await FfmpegExportService.TextImagesAsync(Project);
        using OffscreenRenderer Renderer = new(Project, Texts);
        return Renderer.RenderOne(Time);
    }

    private static double? RedAcross(byte[] Pixels, int Width)
    {
        List<int> Found = [];
        for (int Index = 0; Index < Pixels.Length; Index += 4)
        {
            if (Pixels[Index + 2] > 200 && Pixels[Index + 1] < 80 && Pixels[Index] < 80)
            {
                Found.Add(Index / 4 % Width);
            }
        }

        return Found.Count > 50 ? Found.Average() : null;
    }

    private static int Lit(byte[] Pixels)
    {
        int Count = 0;
        for (int Index = 1; Index < Pixels.Length; Index += 4)
        {
            Count += Pixels[Index] > 128 ? 1 : 0;
        }

        return Count;
    }

    private static string Hash(byte[] Pixels) => Convert.ToHexString(SHA1.HashData(Pixels));

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
