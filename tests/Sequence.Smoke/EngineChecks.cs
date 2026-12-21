using System.Diagnostics;
using System.Security.Cryptography;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;
using Flyleaf.FFmpeg;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using static Flyleaf.FFmpeg.Raw;
using ID3D11Device = Vortice.Direct3D11.ID3D11Device;
using ID3D11DeviceContext = Vortice.Direct3D11.ID3D11DeviceContext;

internal static class EngineChecks
{
    private sealed record Fixture(string Name, string FileName, double Time, string[] Arguments, bool Rotate = false);

    private static readonly string[] Bt709 = ["-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709"];

    private static readonly Fixture[] Fixtures =
    [
        new("H.264 1080p", "h264.mp4", 0.5, ["-f", "lavfi", "-i", "testsrc2=s=1920x1080:r=30:d=2", "-c:v", "libx264", "-preset", "ultrafast", "-g", "30", "-pix_fmt", "yuv420p", .. Bt709]),
        new("Variable frame rate", "vfr.mp4", 1.5, ["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=3", "-vf", "select='lt(n,30)+not(mod(n,3))'", "-fps_mode", "vfr", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", .. Bt709]),
        new("Rotated phone video", "rotated.mp4", 0.5, ["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", .. Bt709], true),
        new("Unicode path", "Fíxtürë 動画.mp4", 0.6, ["-f", "lavfi", "-i", "testsrc2=s=640x360:r=25:d=2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", .. Bt709]),
        new("Odd size", "odd-size.mp4", 0.5, ["-f", "lavfi", "-i", "testsrc2=s=642x362:r=30:d=2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", .. Bt709]),
        new("HEVC 10-bit", "hevc10.mp4", 0.5, ["-f", "lavfi", "-i", "testsrc2=s=1280x720:r=30:d=2", "-c:v", "libx265", "-preset", "ultrafast", "-pix_fmt", "yuv420p10le", "-tag:v", "hvc1", .. Bt709]),
        new("ProRes 422", "prores.mov", 0.5, ["-f", "lavfi", "-i", "testsrc2=s=1280x720:r=30:d=2", "-c:v", "prores_ks", "-profile:v", "2", "-pix_fmt", "yuv422p10le", .. Bt709]),
        new("Full-range MJPEG", "mjpeg.avi", 0.5, ["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=2", "-c:v", "mjpeg", "-pix_fmt", "yuvj420p", "-q:v", "2", .. Bt709]),
        new("VP9", "vp9.webm", 0.5, ["-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=2", "-c:v", "libvpx-vp9", "-deadline", "realtime", "-cpu-used", "8", "-pix_fmt", "yuv420p", .. Bt709])
    ];

    public static async Task RunAsync(string Ffmpeg, string Folder)
    {
        Check(Gpu.Start(), $"The video engine should start: {Gpu.Failure}");
        CheckDeviceFallbacks();
        foreach (Fixture Fixture in Fixtures)
        {
            Step(Fixture.Name);
            string FilePath = Path.Combine(Folder, Fixture.FileName);
            await Run(Ffmpeg, ["-y", .. Fixture.Arguments, FilePath]);
            if (Fixture.Rotate)
            {
                string Upright = Path.Combine(Folder, $"upright-{Fixture.FileName}");
                File.Move(FilePath, Upright);
                await Run(Ffmpeg, ["-y", "-display_rotation", "90", "-i", Upright, "-c", "copy", FilePath]);
            }

            Step("  probe");
            MediaAsset Asset = new() { FilePath = FilePath, Name = Fixture.Name, Kind = MediaKind.Video };
            await MediaImportService.ProbeAsync(Asset);
            Step("  reference");
            Check(!Fixture.Rotate || Asset.Height > Asset.Width, "Rotated video should probe as portrait");
            byte[] Expected = await Reference(Ffmpeg, FilePath, Fixture.Time, Asset.Width, Asset.Height);
            foreach (bool Hardware in new[] { true, false })
            {
                ProjectState Project = new() { CanvasWidth = Asset.Width, CanvasHeight = Asset.Height, FramesPerSecond = 30 };
                Project.Tracks[0].Clips.Add(new TimelineClip { Asset = Asset, FilePath = FilePath, Kind = MediaKind.Video, OutPoint = Asset.Duration, Fit = FitMode.Fit });
                Step($"  render, hardware decoding {Hardware}");
                using OffscreenRenderer Renderer = new(Project, new Dictionary<TimelineClip, GpuFrame?>(), Hardware);
                Step("  renderer ready");
                double Error = Difference(Expected, Renderer.RenderOne(Fixture.Time));
                Check(Error < 4, $"{Fixture.Name} with hardware decoding {(Hardware ? "on" : "off")} is {Error:0.0} levels away from FFmpeg's own decode. {Renderer.DecodeError}");
            }
        }

        Step("CheckPreviewMatchesExport");
        await CheckPreviewMatchesExport(Folder);
        Step("CheckScrubbing");
        await CheckScrubbing(Ffmpeg, Folder);
        Step("CheckProxies");
        await CheckProxies(Folder);
        Step("CheckSmartRender");
        await CheckSmartRender(Ffmpeg, Folder);
        Step("CheckRetiming");
        await CheckRetiming(Ffmpeg, Folder);
    }

    private static async Task CheckRetiming(string Ffmpeg, string Folder)
    {
        string Camera = Path.Combine(Folder, "camera.mp4");
        MediaAsset Asset = await Probe(Camera);
        ProjectState Project = new() { CanvasWidth = 1920, CanvasHeight = 1080, FramesPerSecond = 30, EncoderPreference = "CPU (libx264)" };
        Project.Assets.Add(Asset);
        TimelineClip Fast = new() { Asset = Asset, AssetId = Asset.Id, FilePath = Camera, Kind = MediaKind.Video, InPoint = 1, OutPoint = 5, Speed = 2 };
        TimelineClip Backwards = new() { Asset = Asset, AssetId = Asset.Id, FilePath = Camera, Kind = MediaKind.Video, Start = 2, InPoint = 6, OutPoint = 8, Reverse = true };
        TimelineClip Ramp = new() { Asset = Asset, AssetId = Asset.Id, FilePath = Camera, Kind = MediaKind.Video, Start = 4, InPoint = 8, OutPoint = 10, FrameBlend = true, Rotation = 10,
            Animation = [new("Speed", 0, 0.5, KeyEasing.Linear), new("Speed", 2, 2, KeyEasing.Linear), new("Opacity", 0, 0.2), new("Opacity", 1, 1)] };
        Project.Tracks[0].Clips.Add(Fast);
        Project.Tracks[0].Clips.Add(Backwards);
        Project.Tracks[0].Clips.Add(Ramp);
        foreach (TimelineClip Picture in Project.Tracks[0].Clips.ToList())
        {
            TimelineClip Sound = Picture.Clone();
            Sound.Kind = MediaKind.Audio;
            Sound.PreservePitch = Picture != Backwards;
            if (Picture == Fast)
            {
                Sound.Animation = [new("Volume", 0, 1), new("Volume", 2, 0.2), new("LowEq", 0, -6), new("HighPassHz", 1, 200)];
            }

            Project.Tracks[1].Clips.Add(Sound);
        }

        using OffscreenRenderer Renderer = new(Project, new Dictionary<TimelineClip, GpuFrame?>());
        foreach ((double Time, double Source) in new[] { (0.5, 2.0), (2.0, 8.0), (3.5, 6.5) })
        {
            double Error = Difference(Renderer.RenderOne(Time), await Reference(Ffmpeg, Camera, Source, 1920, 1080));
            Check(Error < 4, $"The retimed frame at {Time}s should show source {Source}s, it's {Error:0.0} levels away");
        }

        string Output = Path.Combine(Folder, "retimed.mp4");
        await new FfmpegExportService().ExportAsync(Project, Output, FfmpegExportService.Presets[3], new Progress<double>(), CancellationToken.None);
        MediaAsset Rendered = await Probe(Output);
        Check(Rendered.HasAudio && Math.Abs(Rendered.Duration - Project.Duration) < 0.15, $"A retimed export should last {Project.Duration:0.00}s with sound, got {Rendered.Duration:0.00}s");
    }

    private static unsafe void CheckDeviceFallbacks()
    {
        Check(Gpu.Candidates(true).All(Candidate => Candidate.Driver == DriverType.Warp), "Compatibility mode should only use the software renderer");
        Check(Gpu.Candidates(false).Last().Driver == DriverType.Warp, "The software renderer should be the last fallback");
        using (Microsoft.Win32.RegistryKey Cards = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
        {
            const string Program = @"C:\SequenceSmoke\Sequence.exe";
            Gpu.PickCard(Program, "Let Windows decide");
            Check(Cards.GetValue(Program) is null, "Letting Windows decide should leave its graphics card choice alone");
            Gpu.PickCard(Program, "Fastest");
            Check(Cards.GetValue(Program) as string == "GpuPreference=2;", "Fastest should ask Windows for the high performance graphics card");
            Gpu.PickCard(Program, "Power saving");
            Check(Cards.GetValue(Program) as string == "GpuPreference=1;", "Power saving should ask Windows for the power saving graphics card");
            Gpu.PickCard(Program, "Let Windows decide");
            Check(Cards.GetValue(Program) as string == "GpuPreference=1;", "Letting Windows decide should keep a choice made in Windows settings");
            Gpu.PickCard(Program, "Let Windows decide", Changed: true);
            Check(Cards.GetValue(Program) is null, "Switching to letting Windows decide should drop the earlier choice");
        }

        D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, [FeatureLevel.Level_11_0], out ID3D11Device? Warp).CheckError();
        using ID3D11Device Device = Warp!;
        using ID3D11DeviceContext Context = Device.ImmediateContext;
        Device.AddRef();
        uint Before = Device.Release();
        AVBufferRef* Hardware = Gpu.CreateHardwareDevice(Device, Context);
        if (Hardware != null)
        {
            av_buffer_unref(&Hardware);
        }

        Device.AddRef();
        uint After = Device.Release();
        Check(After == Before, $"Setting up hardware decoding should leave the device's references alone, went from {Before} to {After}");
        Compositor.Probe(Device);
    }

    private static async Task CheckSmartRender(string Ffmpeg, string Folder)
    {
        string Camera = Path.Combine(Folder, "camera.mp4");
        await Run(Ffmpeg, ["-y", "-f", "lavfi", "-i", "testsrc2=s=1920x1080:r=30:d=12", "-f", "lavfi", "-i", "sine=frequency=500:duration=12", "-c:v", "libx264", "-preset", "ultrafast",
            "-g", "30", "-pix_fmt", "yuv420p", .. Bt709, "-c:a", "aac", "-shortest", Camera]);
        MediaAsset Asset = await Probe(Camera);
        ProjectState Project = new() { CanvasWidth = 1920, CanvasHeight = 1080, FramesPerSecond = 30 };
        Project.Assets.Add(Asset);
        foreach ((double Start, double In, double Out) in new[] { (0.0, 0.4, 3.6), (3.2, 5.2, 9.0) })
        {
            Guid Link = Guid.NewGuid();
            Project.Tracks[0].Clips.Add(new TimelineClip { Asset = Asset, AssetId = Asset.Id, FilePath = Camera, Kind = MediaKind.Video, Start = Start, InPoint = In, OutPoint = Out, LinkId = Link });
            Project.Tracks[1].Clips.Add(new TimelineClip { Asset = Asset, AssetId = Asset.Id, FilePath = Camera, Kind = MediaKind.Audio, Start = Start, InPoint = In, OutPoint = Out, LinkId = Link });
        }

        string Output = Path.Combine(Folder, "smart.mp4");
        FfmpegExportService Exporter = new();
        await Exporter.ExportAsync(Project, Output, FfmpegExportService.Presets[4], new Progress<double>(), CancellationToken.None);
        Check(Exporter.ActiveEncoderName.StartsWith("Smart render"), $"A cuts-only timeline from one camera should smart render, it used {Exporter.ActiveEncoderName}");
        string Problems = await Capture(Ffmpeg, ["-v", "error", "-i", Output, "-f", "null", "-"]);
        Check(Problems.Length == 0, $"The smart render should decode cleanly: {Problems}");
        MediaAsset Rendered = await Probe(Output);
        Check(Rendered.HasAudio && Math.Abs(Rendered.Duration - 7) < 0.1, $"The smart render should last 7 seconds with sound, got {Rendered.Duration:0.00}");

        string Encoded = Path.Combine(Folder, "encoded.mp4");
        await new FfmpegExportService().ExportAsync(Project, Encoded, FfmpegExportService.Presets[3], new Progress<double>(), CancellationToken.None);
        using OffscreenRenderer Renderer = new(Project, new Dictionary<TimelineClip, GpuFrame?>());
        foreach (double Time in new[] { 0.0, 0.6, 2.0, 3.1, 3.2, 5.0, 6.9 })
        {
            byte[] Timeline = Renderer.RenderOne(Time);
            double Error = Difference(Timeline, await Reference(Ffmpeg, Output, Time, 1920, 1080));
            Check(Error < 3, $"Smart rendered frame at {Time}s is {Error:0.0} levels away from the timeline");
            Error = Difference(Timeline, await Reference(Ffmpeg, Encoded, Time, 1920, 1080));
            Check(Error < 3, $"Exported frame at {Time}s is {Error:0.0} levels away from the timeline");
        }

        await CheckMixedSmartRender(Ffmpeg, Folder);
    }

    private static async Task CheckMixedSmartRender(string Ffmpeg, string Folder)
    {
        string Camera = Path.Combine(Folder, "long camera.mp4");
        await Run(Ffmpeg, ["-y", "-f", "lavfi", "-i", "testsrc2=s=1280x720:r=30:d=20", "-f", "lavfi", "-i", "sine=frequency=500:duration=20", "-c:v", "libx264", "-preset", "ultrafast",
            "-g", "30", "-pix_fmt", "yuv420p", .. Bt709, "-c:a", "aac", "-shortest", Camera]);
        MediaAsset Asset = await Probe(Camera);
        ProjectState Project = new() { CanvasWidth = 1280, CanvasHeight = 720, FramesPerSecond = 30 };
        Project.Assets.Add(Asset);
        Track Titles = new() { Name = "V2", Kind = TrackKind.Video };
        Project.Tracks.Insert(0, Titles);
        TimelineClip Add(double Start, double In, double Out)
        {
            TimelineClip Clip = new() { Asset = Asset, AssetId = Asset.Id, FilePath = Camera, Kind = MediaKind.Video, Start = Start, InPoint = In, OutPoint = Out };
            Project.Tracks[1].Clips.Add(Clip);
            return Clip;
        }

        Add(0, 0.4, 8.4);
        TimelineClip Dissolved = Add(8, 10, 14);
        Dissolved.Transition = TransitionKind.Dissolve;
        Dissolved.TransitionSeconds = 0.5;
        Add(12, 15, 17).Speed = 2;
        Titles.Clips.Add(new TimelineClip { Kind = MediaKind.Text, Text = "Title", Start = 2, OutPoint = 1, FontSize = 60, TextBackground = true });

        List<SmartRender.Span> Spans = (await SmartRender.PlanAsync(Project, SmartRender.Candidates(Project, Path.Combine(Folder, "mixed.mp4"))!, Path.Combine(Path.GetDirectoryName(Ffmpeg)!, "ffprobe.exe"), CancellationToken.None))!;
        Check(Spans.Count(Span => Span.Copy) == 3, $"The camera around the title, after the dissolve and before the fast clip should be copied, got {Spans.Count(Span => Span.Copy)} copied spans");
        (double From, double To)[] Changed = [(2, 3), (8, 8.5), (12, 13)];
        Check(Spans.Where(Span => Span.Copy).All(Span => Changed.All(Range => Span.Start + Span.Frames / 30.0 <= Range.From + 0.001 || Span.Start >= Range.To - 0.001)),
            "Nothing under the title, the dissolve or the fast clip should be copied");
        Check(Spans.Sum(Span => Span.Frames) == 390, $"The spans should cover all 390 frames, got {Spans.Sum(Span => Span.Frames)}");

        string Output = Path.Combine(Folder, "mixed.mp4");
        FfmpegExportService Exporter = new();
        await Exporter.ExportAsync(Project, Output, FfmpegExportService.Presets[4], new Progress<double>(), CancellationToken.None);
        Check(Exporter.ActiveEncoderName.StartsWith("Smart render"), $"A timeline with a title and a dissolve should still smart render, it used {Exporter.ActiveEncoderName}");
        string Problems = await Capture(Ffmpeg, ["-v", "error", "-i", Output, "-f", "null", "-"]);
        Check(Problems.Length == 0, $"The mixed smart render should decode cleanly: {Problems}");
        MediaAsset Rendered = await Probe(Output);
        Check(Math.Abs(Rendered.Duration - 13) < 0.1, $"The mixed smart render should last 13 seconds, got {Rendered.Duration:0.00}");

        Dictionary<TimelineClip, GpuFrame?> Texts = await FfmpegExportService.TextImagesAsync(Project);
        using OffscreenRenderer Renderer = new(Project, Texts);
        foreach (double Time in new[] { 1.5, 2.5, 5.0, 8.2, 10.0, 12.5 })
        {
            double Error = Difference(Renderer.RenderOne(Time), await Reference(Ffmpeg, Output, Time, 1280, 720));
            Check(Error < 3, $"Mixed smart rendered frame at {Time}s is {Error:0.0} levels away from the timeline");
        }

        Project.Tracks[0].Clips.Clear();
        Project.Tracks[1].Clips.Clear();
        Guid Link = Guid.NewGuid();
        TimelineClip Whole = Add(0, 0, Asset.Duration);
        Whole.LinkId = Link;
        Project.Tracks[2].Clips.Add(new TimelineClip { Asset = Asset, AssetId = Asset.Id, FilePath = Camera, Kind = MediaKind.Audio, OutPoint = Asset.Duration, LinkId = Link });
        Check(FfmpegExportService.CanSmartCopy(Project, Output), "An untouched whole camera file should be stream copied");
        Whole.Reverse = true;
        Check(!FfmpegExportService.CanSmartCopy(Project, Output), "A reversed clip must not be stream copied");
    }

    private static async Task<string> Capture(string Ffmpeg, string[] Arguments)
    {
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in Arguments)
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        string Errors = await Process.StandardError.ReadToEndAsync();
        await Process.WaitForExitAsync();
        return Errors.Trim();
    }

    private static async Task CheckProxies(string Folder)
    {
        MediaAsset Large = await Probe(Path.Combine(Folder, "h264.mp4"));
        Check(ProxyService.Wants(Large) && !ProxyService.Wants(await Probe(Path.Combine(Folder, "vfr.mp4"))), "Only videos taller than the proxy size should get proxies");
        ProxyService.Request([Large]);
        Stopwatch Waited = Stopwatch.StartNew();
        while (ProxyService.Find(Large.FilePath) is null && Waited.Elapsed.TotalSeconds < 60)
        {
            await Task.Delay(100);
        }

        string? ProxyPath = ProxyService.Find(Large.FilePath);
        Check(ProxyPath is not null && (await Probe(ProxyPath)).Height == Sequence.App.Config.ProxyHeight, "A proxy should be made in the background at the proxy height");
        File.Delete(ProxyPath!);

        string Cache = Path.Combine(Folder, "cache");
        Directory.CreateDirectory(Cache);
        for (int Index = 0; Index < 3; Index++)
        {
            string FilePath = Path.Combine(Cache, $"{Index}.bin");
            File.WriteAllBytes(FilePath, new byte[1000]);
            File.SetLastWriteTimeUtc(FilePath, DateTime.UtcNow.AddHours(Index - 3));
            File.SetLastAccessTimeUtc(FilePath, DateTime.UtcNow.AddHours(Index - 3));
        }

        ProxyService.Trim(2000, Cache);
        Check(!File.Exists(Path.Combine(Cache, "0.bin")) && File.Exists(Path.Combine(Cache, "2.bin")), "The disk budget should remove the oldest copies first");
    }

    private static async Task CheckPreviewMatchesExport(string Folder)
    {
        MediaAsset Wide = await Probe(Path.Combine(Folder, "h264.mp4"));
        MediaAsset Phone = await Probe(Path.Combine(Folder, "rotated.mp4"));
        ProjectState Project = new() { CanvasWidth = 640, CanvasHeight = 360, FramesPerSecond = 30 };
        Track Upper = new() { Name = "V2", Kind = TrackKind.Video };
        Project.Tracks.Insert(0, Upper);
        Project.Tracks[1].Clips.Add(new TimelineClip { Asset = Wide, FilePath = Wide.FilePath, Kind = MediaKind.Video, OutPoint = 1, Fit = FitMode.Fill, Zoom = 1.5, Keyframes = [new(0, 0, 0.5), new(1, 1, 0.5)] });
        Project.Tracks[1].Clips.Add(new TimelineClip { Asset = Phone, FilePath = Phone.FilePath, Kind = MediaKind.Video, Start = 1, InPoint = 0.2, OutPoint = 1.6, Fit = FitMode.Blur, Transition = TransitionKind.Dissolve, TransitionSeconds = 0.4 });
        Upper.Clips.Add(new TimelineClip { Kind = MediaKind.Text, Text = "Title", Start = 0.3, OutPoint = 1.4, FontSize = 40, PositionY = 0.8, FadeInSeconds = 0.2, TextBackground = true });

        Dictionary<TimelineClip, GpuFrame?> Texts = await FfmpegExportService.TextImagesAsync(Project);
        IReadOnlyList<double> Times = FfmpegExportService.FrameTimes(Project);
        List<string> Exported = [];
        using (OffscreenRenderer Export = new(Project, Texts))
        {
            Export.Render(Times, (_, Pixels) => Exported.Add(Hash(Pixels)), CancellationToken.None);
        }

        Check(Exported.Distinct().Count() > Times.Count / 2, "Exported frames should change over time");
        using OffscreenRenderer Preview = new(Project, Texts);
        foreach (int Index in new[] { 40, 3, 25, 31, 33, 12, 47, 0 })
        {
            Check(Hash(Preview.RenderOne(Times[Index])) == Exported[Index], $"Preview frame {Index} should match the exported frame exactly");
        }

        Project.Assets.Add(Wide);
        Project.Assets.Add(Phone);
        foreach (TimelineClip Clip in Project.AllClips.Where(Clip => Clip.Asset is not null))
        {
            Clip.AssetId = Clip.Asset!.Id;
        }

        ProjectState Nested = ProjectService.Relink(ProjectService.Deserialize(ProjectService.Serialize(Project)));
        SequenceState Inner = new() { Name = "Compound", Tracks = [new Track { Name = "V1", Kind = TrackKind.Video }] };
        foreach (TimelineClip Clip in Nested.Tracks[1].Clips.ToList())
        {
            Nested.Tracks[1].Clips.Remove(Clip);
            Inner.Tracks[0].Clips.Add(Clip);
        }

        Nested.Sequences.Add(Inner);
        Nested.Tracks[1].Clips.Add(new TimelineClip { Kind = MediaKind.Sequence, SequenceId = Inner.Id, OutPoint = Nested.LengthOf(Inner.Id) });
        Dictionary<TimelineClip, GpuFrame?> NestedTexts = await FfmpegExportService.TextImagesAsync(Nested);
        using OffscreenRenderer Flat = new(Nested, NestedTexts);
        foreach (int Index in new[] { 5, 28, 33, 45 })
        {
            string Plans = string.Join(" || ", new[] { Project, Nested }.Select(Item => string.Join(";", RenderPlan.At(Item, Times[Index]).Select(Layer => $"{Layer.Clip.Kind}@{Layer.SourceTime:0.####} {Layer.Destination} a{Layer.Alpha:0.####} r{Layer.Rotation} s{Layer.Scale} b{Layer.Backdrop}"))));
            Check(Hash(Flat.RenderOne(Times[Index])) == Exported[Index], $"A compound clip should render frame {Index} exactly like its contents laid out flat: {Plans}");
        }
    }

    private static async Task CheckScrubbing(string Ffmpeg, string Folder)
    {
        string FilePath = Path.Combine(Folder, "scrub.mp4");
        await Run(Ffmpeg, ["-y", "-f", "lavfi", "-i", "testsrc2=s=1920x1080:r=30:d=6", "-c:v", "libx264", "-preset", "ultrafast", "-g", "60", "-pix_fmt", "yuv420p", FilePath]);
        using FrameServer Frames = new(1024L * 1024 * 1024, ThreadPriority.AboveNormal);
        List<double> Latencies = [];
        for (double Time = 4; Time > 3; Time -= 1 / 30.0)
        {
            Stopwatch Clock = Stopwatch.StartNew();
            Frames.Want([new Demand(FilePath, Time, 0)]);
            Check(Frames.Wait(FilePath, Time, CancellationToken.None) is not null, "Scrubbing should produce a frame");
            Latencies.Add(Clock.Elapsed.TotalMilliseconds);
        }

        Check(Frames.Seeks <= 2, $"Stepping back frame by frame through one GOP should decode it once, not {Frames.Seeks} times");
        double Slowest = Latencies.Order().ElementAt(Latencies.Count * 9 / 10);
        Check(Slowest < 50, $"Nine in ten scrub steps should show a frame within 50 ms, the slowest of those took {Slowest:0} ms");
    }

    private static async Task<MediaAsset> Probe(string FilePath)
    {
        MediaAsset Asset = new() { FilePath = FilePath, Name = Path.GetFileName(FilePath), Kind = MediaKind.Video };
        await MediaImportService.ProbeAsync(Asset);
        return Asset;
    }

    private static async Task<byte[]> Reference(string Ffmpeg, string FilePath, double Time, int Width, int Height)
    {
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in new[] { "-v", "error", "-i", FilePath, "-ss", Time.ToString(System.Globalization.CultureInfo.InvariantCulture), "-frames:v", "1",
            "-sws_flags", "bilinear+accurate_rnd+full_chroma_int", "-vf", $"scale={Width}:{Height}", "-f", "rawvideo", "-pix_fmt", "bgra", "-" })
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        using MemoryStream Output = new();
        Task Errors = Process.StandardError.ReadToEndAsync();
        await Process.StandardOutput.BaseStream.CopyToAsync(Output);
        await Process.WaitForExitAsync();
        await Errors;
        return Output.ToArray();
    }

    private static double Difference(byte[] Expected, byte[] Actual)
    {
        Check(Expected.Length == Actual.Length, $"Frame sizes differ: {Expected.Length} and {Actual.Length} bytes");
        long Total = 0;
        for (int Index = 0; Index < Expected.Length; Index += 4)
        {
            Total += Math.Abs(Expected[Index] - Actual[Index]) + Math.Abs(Expected[Index + 1] - Actual[Index + 1]) + Math.Abs(Expected[Index + 2] - Actual[Index + 2]);
        }

        return Total / (Expected.Length / 4 * 3.0);
    }

    private static string Hash(byte[] Pixels) => Convert.ToHexString(SHA256.HashData(Pixels));

    private static async Task Run(string Ffmpeg, string[] Arguments)
    {
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in new[] { "-v", "error" }.Concat(Arguments))
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        string Errors = await Process.StandardError.ReadToEndAsync();
        await Process.WaitForExitAsync();
        Check(Process.ExitCode == 0, Errors);
    }

    private static (string Name, DateTime Since) Current;
    private static Timer? Watchdog;

    internal static void Step(string Name)
    {
        Current = (Name, DateTime.Now);
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} {Name}");
        Watchdog ??= new Timer(_ =>
        {
            if (DateTime.Now - Current.Since < TimeSpan.FromSeconds(60))
            {
                return;
            }

            object? Slots = typeof(MediaImportService).GetField("ProbeWorkers", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null);
            Console.WriteLine($"  still on {Current.Name} after {(DateTime.Now - Current.Since).TotalSeconds:0}s, free import slots {(Slots as SemaphoreSlim)?.CurrentCount}");
            foreach (Process Tool in Process.GetProcesses().Where(Item => Item.ProcessName is "ffmpeg" or "ffprobe"))
            {
                try
                {
                    Console.WriteLine($"  {Tool.ProcessName} {Tool.Id} started {Tool.StartTime:HH:mm:ss} cpu {Tool.TotalProcessorTime.TotalSeconds:0.0}s priority {Tool.PriorityClass}");
                }
                catch (Exception Error) when (Error is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            }
        }, null, 60_000, 60_000);
    }

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
