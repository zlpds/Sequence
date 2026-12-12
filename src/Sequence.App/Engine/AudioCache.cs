using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.Engine;

internal sealed unsafe class PcmSource : IDisposable
{
    private readonly MemoryMappedFile File;
    private readonly MemoryMappedViewAccessor View;
    private byte* Pointer;

    public PcmSource(string FilePath)
    {
        long Length = new FileInfo(FilePath).Length;
        Frames = Length / (sizeof(float) * AudioCache.Channels);
        File = MemoryMappedFile.CreateFromFile(FilePath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        View = File.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        View.SafeMemoryMappedViewHandle.AcquirePointer(ref Pointer);
        Pointer += View.PointerOffset;
    }

    public long Frames { get; }

    public float* Samples => (float*)Pointer;

    public float At(long Frame, int Channel) => Frame < 0 || Frame >= Frames ? 0 : Samples[Frame * AudioCache.Channels + Channel];

    public void Dispose()
    {
        View.SafeMemoryMappedViewHandle.ReleasePointer();
        View.Dispose();
        File.Dispose();
    }
}

internal static class AudioCache
{
    public const int Rate = 48000;
    public const int Channels = 2;

    private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> Decoding = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, PcmSource> Open = new(StringComparer.OrdinalIgnoreCase);

    public static string PathFor(string FilePath) => MediaImportService.CachePathFor(FilePath, MediaImportService.AudioFolder, ".f32");

    public static PcmSource? Source(string? PcmPath)
    {
        if (PcmPath is null || !File.Exists(PcmPath))
        {
            return null;
        }

        try
        {
            return Open.GetOrAdd(PcmPath, Path => new PcmSource(Path));
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static Task<string?> EnsureAsync(MediaAsset Asset)
    {
        string Target = PathFor(Asset.FilePath);
        if (File.Exists(Target))
        {
            Asset.PcmPath = Target;
            return Task.FromResult<string?>(Target);
        }

        return Decoding.GetOrAdd(Target, _ => new Lazy<Task<string?>>(() => DecodeAsync(Asset.FilePath, Target))).Value.ContinueWith(Done =>
        {
            Decoding.TryRemove(Target, out _);
            if (Done.Result is { } Made)
            {
                Asset.PcmPath = Made;
            }

            return Done.Result;
        }, TaskScheduler.Default);
    }

    private static async Task<string?> DecodeAsync(string Source, string Target)
    {
        if (FfmpegExportService.FindFfmpeg() is not { } Ffmpeg || !File.Exists(Source))
        {
            return null;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        string Partial = $"{Target}.part";
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in new[] { "-v", "error", "-y", "-i", Source, "-map", "0:a:0", "-vn", "-af", "aresample=async=1:first_pts=0", "-ac", "2", "-ar", "48000", "-f", "f32le", Partial })
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        Scheduler.Lower(Process, ProcessPriorityClass.Idle);
        await Process.StandardError.ReadToEndAsync();
        await Process.WaitForExitAsync();
        if (Process.ExitCode != 0 || !File.Exists(Partial))
        {
            File.Delete(Partial);
            return null;
        }

        File.Move(Partial, Target, true);
        return Target;
    }

    public static float[] Peaks(PcmSource Source)
    {
        int PerPeak = Rate / Config.PeaksPerSecond;
        float[] Result = new float[(int)((Source.Frames + PerPeak - 1) / PerPeak)];
        for (long Frame = 0; Frame < Source.Frames; Frame++)
        {
            float Level = Math.Max(Math.Abs(Source.At(Frame, 0)), Math.Abs(Source.At(Frame, 1)));
            int Bucket = (int)(Frame / PerPeak);
            if (Level > Result[Bucket])
            {
                Result[Bucket] = Level;
            }
        }

        return Result;
    }
}
