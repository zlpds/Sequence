using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.Engine;

internal static class SmartRender
{
    private sealed record Source(string Profile, string Level, IReadOnlyList<double> Keyframes);

    internal sealed record Span(double Start, int Frames, string? FilePath, double SourceStart)
    {
        public bool Copy => FilePath is not null;
    }

    internal sealed record Window(TimelineClip Clip, int First, int Count, double SourceStart);

    // ponytail: plans every frame through RenderPlan, sample only at clip and key boundaries if long timelines plan slowly
    public static List<Window>? Candidates(ProjectState Project, string OutputPath)
    {
        if (Path.GetExtension(OutputPath).ToLowerInvariant() is not (".mp4" or ".mov") || Project.ColorSpace != "Rec. 709")
        {
            return null;
        }

        double Rate = Project.FramesPerSecond;
        int Total = (int)Math.Round(Project.Duration * Rate);
        List<Window> Windows = [];
        for (int Frame = 0; Frame < Total; Frame++)
        {
            if (PlainAt(Project, Frame / Rate, OutputPath) is not { } Plain)
            {
                continue;
            }

            if (Windows.Count > 0 && Windows[^1] is { } Last && Last.Clip == Plain.Clip && Last.First + Last.Count == Frame
                && Math.Abs(Last.SourceStart + Last.Count / Rate - Plain.SourceTime) < 0.5 / Rate)
            {
                Windows[^1] = Last with { Count = Last.Count + 1 };
            }
            else
            {
                Windows.Add(new Window(Plain.Clip, Frame, 1, Plain.SourceTime));
            }
        }

        return Windows.Count > 0 ? Windows : null;
    }

    private static Layer? PlainAt(ProjectState Project, double Time, string OutputPath)
    {
        if (RenderPlan.At(Project, Time) is not [{ Clip: { Kind: MediaKind.Video, Asset: { VideoCodec: "h264" } Asset } Clip } Layer]
            || Asset.Width != Project.CanvasWidth
            || Asset.Height != Project.CanvasHeight
            || Math.Abs(Asset.FramesPerSecond - Project.FramesPerSecond) >= 0.01
            || Layer.Alpha < 1
            || Layer.Backdrop is not null
            || Layer.Rotation != 0
            || Layer.Scale != 1
            || Layer.BlendWeight != 0
            || Layer.Look is not null
            || Clip.Reverse
            || Math.Abs(Layer.Destination.X) > 0.5 || Math.Abs(Layer.Destination.Y) > 0.5
            || Math.Abs(Layer.Destination.Width - Project.CanvasWidth) > 0.5 || Math.Abs(Layer.Destination.Height - Project.CanvasHeight) > 0.5
            || Math.Abs(Layer.SourceTime - (Clip.InPoint + Time - Clip.Start)) > 0.5 / Project.FramesPerSecond
            || !File.Exists(Clip.FilePath)
            || Path.GetFullPath(Clip.FilePath).Equals(Path.GetFullPath(OutputPath), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Layer;
    }

    public static async Task<List<Span>?> PlanAsync(ProjectState Project, List<Window> Windows, string Ffprobe, CancellationToken Cancellation)
    {
        double Rate = Project.FramesPerSecond;
        (string Profile, string Level)? Format = null;
        List<Span> Spans = [];
        int Cursor = 0;
        foreach (Window Window in Windows)
        {
            Add(Spans, Cursor / Rate, Window.First - Cursor, null, 0);
            Cursor = Window.First + Window.Count;
            double SourceEnd = Window.SourceStart + Window.Count / Rate;
            Source? Probed = await ProbeAsync(Ffprobe, Window.Clip.FilePath, Window.SourceStart, SourceEnd, Cancellation);
            Format ??= Probed is null ? null : (Probed.Profile, Probed.Level);
            if (Probed is null || (Probed.Profile, Probed.Level) != Format)
            {
                Add(Spans, Window.First / Rate, Window.Count, null, 0);
                continue;
            }

            double Tolerance = 0.5 / Rate;
            double[] Inside = Probed.Keyframes.Where(Key => Key >= Window.SourceStart - Tolerance && Key <= SourceEnd + Tolerance).ToArray();
            int Head = Inside.Length > 0 ? (int)Math.Round((Inside[0] - Window.SourceStart) * Rate) : Window.Count;
            int Tail = Inside.Length > 1 ? (int)Math.Round((Inside[^1] - Window.SourceStart) * Rate) : Head;
            if (Tail - Head <= 0)
            {
                Add(Spans, Window.First / Rate, Window.Count, null, 0);
                continue;
            }

            Add(Spans, Window.First / Rate, Head, null, 0);
            Add(Spans, (Window.First + Head) / Rate, Tail - Head, Window.Clip.FilePath, Inside[0]);
            Add(Spans, (Window.First + Tail) / Rate, Window.Count - Tail, null, 0);
        }

        Add(Spans, Cursor / Rate, (int)Math.Round(Project.Duration * Rate) - Cursor, null, 0);
        return Spans.Any(Span => Span.Copy) ? Spans : null;
    }

    public static async Task ExportAsync(ProjectState Project, List<Span> Spans, string OutputPath, string Ffmpeg, VideoEncoder Encoder, ExportControl? Control, Func<string, Task> RenderSound, IProgress<double> Progress, CancellationToken Cancellation)
    {
        string Work = Path.Combine(Path.GetTempPath(), $"SequenceSmart-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Work);
        Dictionary<TimelineClip, GpuFrame?> Texts = await FfmpegExportService.TextImagesAsync(Project);
        try
        {
            string Profile = (await ProbeAsync(Path.Combine(Path.GetDirectoryName(Ffmpeg) ?? "", "ffprobe.exe"), Spans.First(Span => Span.Copy).FilePath!, 0, 0.01, Cancellation))!.Profile;
            int Total = Spans.Sum(Span => Span.Frames);
            int Done = 0;
            string Rate = Project.FramesPerSecond.ToString("0.####", CultureInfo.InvariantCulture);
            List<string> Segments = Spans.Select((_, Index) => Path.Combine(Work, $"{Index:0000}.ts")).ToList();
            Task Sound = RenderSound(Path.Combine(Work, "sound.wav"));
            await Parallel.ForEachAsync(Enumerable.Range(0, Spans.Count), new ParallelOptions { MaxDegreeOfParallelism = Config.SmartRenderParallelSpans, CancellationToken = Cancellation }, async (Index, Token) =>
            {
                Span Span = Spans[Index];
                if (Span.Copy)
                {
                    await RunAsync(Ffmpeg, ["-ss", Seconds(Span.SourceStart), "-i", Span.FilePath!, "-frames:v", Span.Frames.ToString(CultureInfo.InvariantCulture),
                        "-map", "0:v:0", "-c", "copy", "-f", "mpegts", Segments[Index]], null, Control, Token);
                }
                else
                {
                    using OffscreenRenderer Renderer = new(Project, Texts, Nv12: true, GpuEncoder: FfmpegExportService.OnGraphicsCard(Encoder));
                    IReadOnlyList<double> Times = Enumerable.Range(0, Span.Frames).Select(Frame => Span.Start + Frame / Project.FramesPerSecond).ToList();
                    await RunAsync(Ffmpeg, ["-f", "rawvideo", "-pix_fmt", "nv12", "-s", $"{Renderer.Width}x{Renderer.Height}", "-framerate", Rate, "-i", "pipe:0",
                        "-vf", "setparams=range=tv:colorspace=bt709:color_primaries=bt709:color_trc=bt709", "-pix_fmt", "yuv420p", .. Stitching(Encoder, Profile),
                        "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-f", "mpegts", Segments[Index]],
                        Input => Renderer.Render(Times, (_, Pixels) => Input.Write(Pixels), Token), Control, Token);
                }

                Progress.Report(0.9 * Interlocked.Add(ref Done, Span.Frames) / Math.Max(1, Total));
            });

            await Sound;
            string List = Path.Combine(Work, "segments.txt");
            await File.WriteAllLinesAsync(List, Segments.Select(Segment => $"file '{Segment.Replace("'", "'\\''")}'"), new UTF8Encoding(false), Cancellation);
            await RunAsync(Ffmpeg, ["-f", "concat", "-safe", "0", "-i", List, "-i", Path.Combine(Work, "sound.wav"), "-map", "0:v:0", "-map", "1:a:0", "-c:v", "copy",
                "-c:a", "aac", "-b:a", $"{Project.AudioBitrateKbps}k", "-movflags", "+faststart", "-t", Seconds(Project.Duration), OutputPath], null, Control, Cancellation);
            Progress.Report(1);
        }
        finally
        {
            foreach (GpuFrame? Text in Texts.Values)
            {
                Text?.Dispose();
            }

            try
            {
                Directory.Delete(Work, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static string[] Stitching(VideoEncoder Encoder, string Profile) => Encoder.Codec switch
    {
        "h264_nvenc" => ["-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", "18", "-b:v", "0", "-profile:v", Profile == "baseline" ? "main" : Profile],
        "h264_qsv" => ["-c:v", "h264_qsv", "-global_quality", "18", "-profile:v", Profile == "baseline" ? "main" : Profile],
        "h264_amf" => ["-c:v", "h264_amf", "-rc", "cqp", "-qp_i", "18", "-qp_p", "18", "-profile:v", Profile == "baseline" ? "main" : Profile],
        _ => ["-c:v", "libx264", "-preset", "superfast", "-crf", "16", "-profile:v", Profile, "-x264-params", "repeat-headers=1"]
    };

    private static void Add(List<Span> Spans, double Start, int Frames, string? FilePath, double SourceStart)
    {
        if (Frames <= 0)
        {
            return;
        }

        if (FilePath is null && Spans.Count > 0 && !Spans[^1].Copy)
        {
            Spans[^1] = Spans[^1] with { Frames = Spans[^1].Frames + Frames };
            return;
        }

        Spans.Add(new Span(Start, Frames, FilePath, SourceStart));
    }

    private static async Task<Source?> ProbeAsync(string Ffprobe, string FilePath, double From, double To, CancellationToken Cancellation)
    {
        string Json = await CaptureAsync(Ffprobe, ["-v", "error", "-select_streams", "v:0", "-read_intervals", $"{Seconds(From)}%{Seconds(To + 0.05)}",
            "-show_entries", "stream=profile,level,pix_fmt,avg_frame_rate,r_frame_rate:packet=pts_time,flags", "-of", "json", FilePath], Cancellation);
        try
        {
            using JsonDocument Document = JsonDocument.Parse(Json);
            JsonElement Stream = Document.RootElement.GetProperty("streams")[0];
            if (Stream.GetProperty("pix_fmt").GetString() != "yuv420p" || Stream.GetProperty("avg_frame_rate").GetString() != Stream.GetProperty("r_frame_rate").GetString())
            {
                return null;
            }

            string Profile = Stream.GetProperty("profile").GetString() switch
            {
                "High" => "high",
                "Main" => "main",
                "Constrained Baseline" or "Baseline" => "baseline",
                _ => ""
            };
            List<double> Keyframes = Document.RootElement.TryGetProperty("packets", out JsonElement Packets)
                ? Packets.EnumerateArray()
                    .Where(Packet => Packet.GetProperty("flags").GetString()?.Contains('K') == true && Packet.TryGetProperty("pts_time", out _))
                    .Select(Packet => double.Parse(Packet.GetProperty("pts_time").GetString()!, CultureInfo.InvariantCulture))
                    .Order()
                    .ToList()
                : [];
            return Profile.Length == 0 ? null : new Source(Profile, Stream.GetProperty("level").ToString(), Keyframes);
        }
        catch (Exception Error) when (Error is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException or FormatException)
        {
            return null;
        }
    }

    private static string Seconds(double Value) => Value.ToString("0.######", CultureInfo.InvariantCulture);

    private static async Task<string> CaptureAsync(string FileName, IEnumerable<string> Arguments, CancellationToken Cancellation)
    {
        ProcessStartInfo Start = new(FileName) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in Arguments)
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        Task<string> Errors = Process.StandardError.ReadToEndAsync(Cancellation);
        string Output = await Process.StandardOutput.ReadToEndAsync(Cancellation);
        await Process.WaitForExitAsync(Cancellation);
        await Errors;
        return Output;
    }

    private static async Task RunAsync(string Ffmpeg, IEnumerable<string> Arguments, Action<Stream>? Feed, ExportControl? Control, CancellationToken Cancellation)
    {
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardInput = Feed is not null, CreateNoWindow = true };
        foreach (string Argument in new[] { "-v", "error", "-y", "-hide_banner" }.Concat(Arguments))
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        Scheduler.Lower(Process, ProcessPriorityClass.BelowNormal);
        Control?.Attach(Process);
        Task<string> Errors = Process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            if (Feed is not null)
            {
                await Task.Run(() =>
                {
                    try
                    {
                        Feed(Process.StandardInput.BaseStream);
                    }
                    catch (IOException)
                    {
                    }
                    finally
                    {
                        try
                        {
                            Process.StandardInput.Close();
                        }
                        catch (IOException)
                        {
                        }
                    }
                }, Cancellation);
            }

            await Process.WaitForExitAsync(Cancellation);
        }
        catch (OperationCanceledException)
        {
            Process.Kill(true);
            throw;
        }
        finally
        {
            Control?.Detach(Process);
        }

        string Detail = await Errors;
        if (Process.ExitCode != 0)
        {
            throw new InvalidOperationException($"FFmpeg stopped with exit code {Process.ExitCode}.{Environment.NewLine}{Detail}");
        }
    }
}
