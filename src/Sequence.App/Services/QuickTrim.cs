using System.Diagnostics;
using System.Globalization;
using Sequence.App.Models;

namespace Sequence.App.Services;

public static class QuickTrim
{
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mov", ".m4v", ".mkv", ".webm", ".avi", ".mts", ".m2ts" };

    public static ProjectState ProjectFor(MediaAsset Asset, double In, double Out)
    {
        ProjectState Project = new()
        {
            ProjectName = Path.GetFileNameWithoutExtension(Asset.FilePath),
            CanvasWidth = Math.Max(16, Asset.Width),
            CanvasHeight = Math.Max(16, Asset.Height),
            FramesPerSecond = Asset.FramesPerSecond > 0 ? Math.Round(Asset.FramesPerSecond, 3) : 30
        };
        Project.Assets.Add(Asset);
        TimelineClip Picture = new() { Asset = Asset, AssetId = Asset.Id, FilePath = Asset.FilePath, Name = Asset.Name, Kind = MediaKind.Video, InPoint = In, OutPoint = Out };
        Project.Tracks[0].Clips.Add(Picture);
        if (Asset.HasAudio)
        {
            TimelineClip Sound = Picture.Clone();
            Sound.Kind = MediaKind.Audio;
            Picture.LinkId = Sound.LinkId = Guid.NewGuid();
            Project.Tracks[1].Clips.Add(Sound);
        }

        return Project;
    }

    public static async Task<string> SaveAsync(MediaAsset Asset, double In, double Out, string OutputPath, IProgress<double> Progress, CancellationToken Cancellation)
    {
        if (Out - In < Config.MinimumClipSeconds)
        {
            throw new InvalidOperationException("Mark an in point before the out point first.");
        }

        if (Asset.VideoCodec == "h264")
        {
            FfmpegExportService Exporter = new();
            await Exporter.ExportAsync(ProjectFor(Asset, In, Out), OutputPath, FfmpegExportService.Presets[4], Progress, Cancellation);
            return Exporter.ActiveEncoderName;
        }

        string Ffmpeg = FfmpegExportService.FindFfmpeg() ?? throw new FileNotFoundException("FFmpeg wasn't found, so the trim can't be saved.");
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in new[] { "-y", "-hide_banner", "-nostdin", "-ss", Number(In), "-to", Number(Out), "-i", Asset.FilePath, "-map", "0", "-c", "copy", "-avoid_negative_ts", "make_zero", OutputPath })
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        string Errors = await Process.StandardError.ReadToEndAsync(Cancellation);
        await Process.WaitForExitAsync(Cancellation);
        if (Process.ExitCode != 0)
        {
            throw new InvalidOperationException($"FFmpeg couldn't copy the trim: {Errors.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()}");
        }

        Progress.Report(1);
        return "Stream copy · starts on the nearest keyframe";
    }

    private static string Number(double Value) => Value.ToString("0.###", CultureInfo.InvariantCulture);
}
