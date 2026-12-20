using System.Diagnostics;
using Sequence.App.Engine;

namespace Sequence.App.Services;

internal static class PlaybackTuner
{
    public sealed record Choice(string PreviewQuality, bool UseProxies, int FrameMemoryMegabytes, double FramesPerSecond);

    public static async Task<Choice> RunAsync()
    {
        double Memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024);
        double Rate = await Task.Run(Measure);
        (string Quality, bool Proxies) = Pick(Rate, Gpu.IsHardware);
        Choice Picked = new(Quality, Proxies, (int)Math.Clamp(Memory / 8, 512, 4096), Rate);
        EngineSettings Settings = EngineSettings.Current;
        Settings.PreviewQuality = Picked.PreviewQuality;
        Settings.UseProxies = Picked.UseProxies;
        Settings.FrameMemoryMegabytes = Picked.FrameMemoryMegabytes;
        Settings.Save();
        return Picked;
    }

    internal static (string Quality, bool Proxies) Pick(double FramesPerSecond, bool Hardware) => FramesPerSecond switch
    {
        _ when !Hardware => ("Quarter", true),
        double.NaN => ("Auto", false),
        >= 60 => ("Auto", false),
        >= 30 => ("Auto", true),
        >= 15 => ("Half", true),
        _ => ("Quarter", true)
    };

    public static string Describe(Choice Picked)
    {
        string Speed = double.IsNaN(Picked.FramesPerSecond) ? "" : $"This computer decodes 4K video at about {Picked.FramesPerSecond:0} frames a second, so ";
        string Preview = Picked.PreviewQuality == "Auto" ? "previews match the size of the viewer" : $"previews play at {Picked.PreviewQuality.ToLowerInvariant()} resolution";
        string Proxies = Picked.UseProxies ? " and large videos get lighter proxy copies for editing" : "";
        string Sentence = $"{Speed}{Preview}{Proxies}.";
        return $"{char.ToUpperInvariant(Sentence[0])}{Sentence[1..]} You can change this per project in its settings.";
    }

    private static double Measure()
    {
        if (!Gpu.Start() || FfmpegExportService.FindFfmpeg() is not { } Ffmpeg)
        {
            return double.NaN;
        }

        string Clip = Path.Combine(Path.GetTempPath(), $"sequence-tune-{Guid.NewGuid():N}.mp4");
        try
        {
            ProcessStartInfo Start = new(Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=s=3840x2160:r=30:d=2", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", Clip])
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (Process Making = Process.Start(Start)!)
            {
                if (!Making.WaitForExit(60_000) || Making.ExitCode != 0 || !File.Exists(Clip))
                {
                    return double.NaN;
                }
            }

            using SourceDecoder Decoder = SourceDecoder.Open(Clip, EngineSettings.Current.HardwareDecoding && !EngineSettings.Current.CompatibilityMode);
            Stopwatch Clock = Stopwatch.StartNew();
            int Frames = 0;
            while (Decoder.Read() is { } Frame)
            {
                Frame.Dispose();
                Frames++;
            }

            return Frames < 10 ? double.NaN : Frames / Clock.Elapsed.TotalSeconds;
        }
        catch (Exception Error) when (Error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or SharpGen.Runtime.SharpGenException)
        {
            return double.NaN;
        }
        finally
        {
            try
            {
                File.Delete(Clip);
            }
            catch (IOException)
            {
            }
        }
    }
}
