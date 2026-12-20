using System.Diagnostics;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;
using Vortice.Direct3D11;
using Vortice.DXGI;

internal static class DeliveryChecks
{
    public static async Task RunAsync(string Ffmpeg, string Folder)
    {
        string Probe = Path.Combine(Path.GetDirectoryName(Ffmpeg)!, "ffprobe.exe");
        IReadOnlyList<VideoEncoder> Found = [VideoEncoder.Nvidia, VideoEncoder.Intel, VideoEncoder.Amd];
        Check(FfmpegExportService.Ranked(Found, 0x1002)[0] == VideoEncoder.Amd && FfmpegExportService.Ranked(Found, 0x8086)[0] == VideoEncoder.Intel
            && FfmpegExportService.Ranked(Found, 0x10DE)[0] == VideoEncoder.Nvidia && FfmpegExportService.Ranked(Found, 0)[0] == VideoEncoder.Nvidia,
            "Exports should use the encoder on the strongest graphics card first");
        Check(FfmpegExportService.CpuEncoderThreads(16) == 14 && FfmpegExportService.CpuEncoderThreads(2) == 2, "Encoding on the processor should leave two cores for the rest of the computer");
        CheckScopes(Ffmpeg, Folder);

        string Ramp = Path.Combine(Folder, "pq-ramp.mp4");
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", "color=black:s=1024x64:d=1:r=30,format=yuv420p10le", "-vf", "geq=lum='64+X*876/1023':cb=512:cr=512,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc",
            "-c:v", "libx265", "-preset", "ultrafast", "-x265-params", "lossless=1:log-level=none", "-pix_fmt", "yuv420p10le",
            "-color_primaries", "bt2020", "-color_trc", "smpte2084", "-colorspace", "bt2020nc", Ramp);
        MediaAsset Source = new() { FilePath = Ramp, Kind = MediaKind.Video };
        await MediaImportService.ProbeAsync(Source);
        ProjectState Hdr = new() { CanvasWidth = 1024, CanvasHeight = 64, FramesPerSecond = 30, ColorSpace = "Rec. 2020 PQ", EncoderPreference = "CPU (libx264)", RateControl = "Constant quality", Quality = 4 };
        Hdr.Tracks[0].Clips.Add(new TimelineClip { Asset = Source, FilePath = Ramp, Kind = MediaKind.Video, OutPoint = 1, Fit = FitMode.Fit });
        string Graded = Path.Combine(Folder, "pq-out.mp4");
        await new FfmpegExportService().ExportAsync(Hdr, Graded, FfmpegExportService.Presets[3], new Progress<double>(), CancellationToken.None);
        string Stream = await Output(Probe, "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name,pix_fmt,color_transfer,color_primaries", "-of", "csv=p=0", Graded);
        Check(Stream.Contains("hevc") && Stream.Contains("yuv420p10le") && Stream.Contains("smpte2084") && Stream.Contains("bt2020"), $"An HDR export should be 10-bit HEVC tagged PQ, got {Stream.Trim()}");
        byte[] Lumas = await Bytes(Ffmpeg, "-v", "error", "-i", Graded, "-frames:v", "1", "-vf", "format=gray16le,crop=1024:1:0:32", "-f", "rawvideo", "-");
        int Levels = Enumerable.Range(0, Lumas.Length / 2).Select(Index => BitConverter.ToUInt16(Lumas, Index * 2) >> 6).Distinct().Count();
        Check(Levels > 600, $"A 10-bit HDR source should keep its gradient through a 10-bit export, it kept {Levels} levels");

        ProjectState Overlay = new() { CanvasWidth = 320, CanvasHeight = 180, FramesPerSecond = 10, ExportAlpha = true, VideoCodec = "ProRes 4444" };
        Overlay.Tracks[0].Clips.Add(new TimelineClip { Kind = MediaKind.Shape, OutPoint = 1, Shape = new ShapeStyle { Width = 100, Height = 60, Fill = "#FF0000" } });
        string Alpha = Path.Combine(Folder, "alpha.mov");
        await new FfmpegExportService().ExportAsync(Overlay, Alpha, FfmpegExportService.Presets[1], new Progress<double>(), CancellationToken.None);
        string AlphaStream = await Output(Probe, "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name,pix_fmt", "-of", "csv=p=0", Alpha);
        Check(AlphaStream.Contains("prores") && AlphaStream.Contains("yuva444p"), $"A transparent ProRes export should carry alpha, got {AlphaStream.Trim()}");
        byte[] Rgba = await Bytes(Ffmpeg, "-v", "error", "-i", Alpha, "-frames:v", "1", "-pix_fmt", "rgba", "-f", "rawvideo", "-");
        Check(Rgba[3] < 5 && Rgba[(90 * 320 + 160) * 4 + 3] > 250, "A transparent export should be clear around the shape and solid on it");

        string Frames = Path.Combine(Folder, "frames");
        Directory.CreateDirectory(Frames);
        await new FfmpegExportService().ExportAsync(Overlay, Path.Combine(Frames, "shot.png"), FfmpegExportService.Presets[1], new Progress<double>(), CancellationToken.None);
        string[] Pictures = Directory.GetFiles(Frames, "shot_*.png");
        Check(Pictures.Length == 10 && File.Exists(Path.Combine(Frames, "shot_00001.png")), $"A PNG sequence should write one file per frame, got {Pictures.Length}");

        ProjectState Deep = new() { CanvasWidth = 320, CanvasHeight = 180, FramesPerSecond = 30, VideoCodec = "HEVC", BitDepth = 10, ExportFrameRate = 24, EncoderPreference = "CPU (libx264)" };
        Deep.Tracks[0].Clips.Add(new TimelineClip { Kind = MediaKind.Shape, OutPoint = 1, Shape = new ShapeStyle { Width = 100, Height = 60 } });
        string Ten = Path.Combine(Folder, "ten.mp4");
        await new FfmpegExportService().ExportAsync(Deep, Ten, FfmpegExportService.Presets[4], new Progress<double>(), CancellationToken.None);
        string TenStream = await Output(Probe, "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name,pix_fmt,avg_frame_rate", "-of", "csv=p=0", Ten);
        Check(TenStream.Contains("hevc") && TenStream.Contains("yuv420p10le") && TenStream.Contains("24/1"), $"A 10-bit HEVC export at 24 fps should come out that way, got {TenStream.Trim()}");

        Deep.VideoCodec = "AV1";
        Deep.BitDepth = 8;
        string Av1 = Path.Combine(Folder, "small.mkv");
        await new FfmpegExportService().ExportAsync(Deep, Av1, FfmpegExportService.Presets[4], new Progress<double>(), CancellationToken.None);
        Check((await Output(Probe, "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name", "-of", "csv=p=0", Av1)).Contains("av1"), "AV1 should export");

        Deep.VideoCodec = "DNxHR";
        string Dnx = Path.Combine(Folder, "finish.mov");
        await new FfmpegExportService().ExportAsync(Deep, Dnx, FfmpegExportService.Presets[4], new Progress<double>(), CancellationToken.None);
        string DnxStream = await Output(Probe, "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=codec_name,pix_fmt,profile", "-of", "csv=p=0", Dnx);
        Check(DnxStream.Contains("dnxhd") && DnxStream.Contains("yuv422p") && DnxStream.Contains("HQ"), $"A DNxHR export should be DNxHR HQ in 4:2:2, got {DnxStream.Trim()}");

        ProjectState Choices = new() { CanvasWidth = 320, CanvasHeight = 180, EncoderPreference = "CPU (libx264)", RateControl = "Constant quality", Quality = 23, CodecProfile = "Baseline" };
        Choices.Tracks[0].Clips.Add(new TimelineClip { Kind = MediaKind.Shape, OutPoint = 1, Shape = new ShapeStyle() });
        IReadOnlyList<string> Crf = FfmpegExportService.BuildArguments(Choices, @"C:\Out\a.mp4", FfmpegExportService.Presets[1]);
        Check(Crf.Contains("-crf") && Crf.Contains("23") && Crf.Contains("baseline"), "Constant quality and a profile should reach the encoder");
        Choices.RateControl = "Constant bitrate";
        Check(FfmpegExportService.BuildArguments(Choices, @"C:\Out\a.mp4", FfmpegExportService.Presets[1]).Contains("-minrate"), "Constant bitrate should pin the rate");
        Choices.VideoCodec = "ProRes 422";
        bool Refused = false;
        try
        {
            FfmpegExportService.BuildArguments(Choices, @"C:\Out\a.mp4", FfmpegExportService.Presets[1]);
        }
        catch (InvalidOperationException)
        {
            Refused = true;
        }

        Check(Refused, "ProRes in an MP4 should be refused with a reason");
        string Camera = Path.Combine(Folder, "quick.mp4");
        await Run(Ffmpeg, "-y", "-f", "lavfi", "-i", "testsrc2=s=1920x1080:r=30:d=10", "-f", "lavfi", "-i", "sine=frequency=330:duration=10", "-shortest",
            "-c:v", "libx264", "-preset", "veryfast", "-g", "60", "-pix_fmt", "yuv420p", "-c:a", "aac", Camera);
        MediaAsset Clip = new() { FilePath = Camera, Kind = MediaKind.Video };
        await MediaImportService.ProbeAsync(Clip);
        string Trimmed = Path.Combine(Folder, "quick trimmed.mp4");
        Stopwatch Timer = Stopwatch.StartNew();
        string How = await QuickTrim.SaveAsync(Clip, 2.3, 6.7, Trimmed, new Progress<double>(), CancellationToken.None);
        Timer.Stop();
        MediaAsset Cut = new() { FilePath = Trimmed, Kind = MediaKind.Video };
        await MediaImportService.ProbeAsync(Cut);
        Check(How.StartsWith("Smart", StringComparison.Ordinal) && Timer.Elapsed.TotalSeconds < 10 && Math.Abs(Cut.Duration - 4.4) < 0.05 && Cut.HasAudio,
            $"A quick trim should copy the picture and finish in under 10 seconds, it took {Timer.Elapsed.TotalSeconds:0.0} s via {How} and lasts {Cut.Duration:0.00} s");
        await CheckScriptAsync(Folder);
        Console.WriteLine("Delivery checks passed");
    }

    private static async Task CheckScriptAsync(string Folder)
    {
        string Projects = Path.Combine(Folder, "script projects");
        Directory.CreateDirectory(Projects);
        foreach (string Name in new[] { "Red", "Blue" })
        {
            ProjectState Project = new() { CanvasWidth = 160, CanvasHeight = 90, FramesPerSecond = 10, ProjectName = Name };
            Project.Tracks[0].Clips.Add(new TimelineClip { Kind = MediaKind.Shape, OutPoint = 0.5, Shape = new ShapeStyle { Width = 40, Height = 40, Fill = Name == "Red" ? "#FF0000" : "#0000FF" } });
            await ProjectService.WriteAtomicAsync(Path.Combine(Projects, $"{Name}{Sequence.App.Config.ProjectExtension}"), ProjectService.Serialize(Project));
        }

        string Script = Path.Combine(Folder, "export all.csx");
        await File.WriteAllTextAsync(Script, """
            foreach (string ProjectPath in ProjectsIn(Args[0]))
            {
                await ExportAsync(Open(ProjectPath), Path.ChangeExtension(ProjectPath, ".mp4"));
                Print($"Exported {Path.GetFileName(ProjectPath)}");
            }
            """);
        StringWriter Printed = new();
        bool Worked = await ScriptHost.RunFileAsync(Script, [Projects], Printed, null);
        Check(Worked && File.Exists(Path.Combine(Projects, "Red.mp4")) && File.Exists(Path.Combine(Projects, "Blue.mp4")), $"A script should export every project in a folder, it printed: {Printed}");
        StringWriter Broken = new();
        await File.WriteAllTextAsync(Path.Combine(Folder, "broken.csx"), "Print(Missing);");
        Check(!await ScriptHost.RunFileAsync(Path.Combine(Folder, "broken.csx"), [], Broken, null) && Broken.ToString().Contains("Missing"), "A script that doesn't compile should say why");
    }

    private static unsafe void CheckScopes(string Ffmpeg, string Folder)
    {
        string Gray = Path.Combine(Folder, "scope-gray.png");
        string Red = Path.Combine(Folder, "scope-red.png");
        Run(Ffmpeg, "-y", "-f", "lavfi", "-i", "color=c=0x808080:s=320x180", "-frames:v", "1", Gray).Wait();
        Run(Ffmpeg, "-y", "-f", "lavfi", "-i", "color=c=0xFF0000:s=320x180", "-frames:v", "1", Red).Wait();
        Check(Gpu.Start(), "The engine should start for scopes");
        using Scopes Scope = new();
        int[] Rows(string FilePath, ScopeKind Kind, out int[] Columns)
        {
            using GpuFrame Frame = ImageLoader.Load(FilePath)!;
            using ID3D11Texture2D Target = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, 512, 256, 1, 1, BindFlags.RenderTarget));
            using ID3D11RenderTargetView View = Gpu.Device.CreateRenderTargetView(Target);
            using ID3D11Texture2D Staging = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, 512, 256, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            Scope.Draw(Frame.Plane0, Frame.Width, Frame.Height, View, 512, 256, Kind);
            int[] Totals = new int[256];
            int[] Across = new int[512];
            lock (Gpu.Gate)
            {
                Gpu.Context.CopyResource(Staging, Target);
                MappedSubresource Mapped = Gpu.Context.Map(Staging, 0, MapMode.Read);
                for (int Row = 0; Row < 256; Row++)
                {
                    byte* Line = (byte*)Mapped.DataPointer + Row * Mapped.RowPitch;
                    for (int Column = 0; Column < 512; Column++)
                    {
                        int Level = Line[Column * 4 + 1] > 180 ? 1 : 0;
                        Totals[Row] += Level;
                        Across[Column] += Level;
                    }
                }

                Gpu.Context.Unmap(Staging, 0);
            }

            Columns = Across;
            return Totals;
        }

        int[] Wave = Rows(Gray, ScopeKind.Waveform, out _);
        int Peak = Array.IndexOf(Wave, Wave.Max());
        Check(Math.Abs(Peak - 128) < 6 && Wave[Peak] > 250, $"A gray frame should draw a flat line half way up the waveform, the brightest row is {Peak}");
        Rows(Gray, ScopeKind.Histogram, out int[] Bars);
        int Bar = Array.IndexOf(Bars, Bars.Max());
        Check(Math.Abs(Bar - 256) < 6 && Bars[50] == 0, $"A gray frame should be one bar in the middle of the histogram, found it at {Bar}");
        int[] Vector = Rows(Red, ScopeKind.Vectorscope, out int[] VectorColumns);
        int Up = Array.FindIndex(Vector, Count => Count > 0);
        int Left = Array.FindIndex(VectorColumns, Count => Count > 0);
        Check(Up is > 0 and < 128 && Left is > 0 and < 256, $"Pure red should sit up and to the left on the vectorscope, found row {Up} column {Left}");
    }

    private static async Task<string> Output(string Tool, params string[] Arguments)
    {
        ProcessStartInfo Start = new(Tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in Arguments)
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        string Text = await Process.StandardOutput.ReadToEndAsync();
        await Process.WaitForExitAsync();
        return Text;
    }

    private static async Task<byte[]> Bytes(string Tool, params string[] Arguments)
    {
        ProcessStartInfo Start = new(Tool) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in Arguments)
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        using MemoryStream Buffer = new();
        Task Errors = Process.StandardError.ReadToEndAsync();
        await Process.StandardOutput.BaseStream.CopyToAsync(Buffer);
        await Process.WaitForExitAsync();
        await Errors;
        return Buffer.ToArray();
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
