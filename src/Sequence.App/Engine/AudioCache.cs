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

    private static Task<string?> DecodeAsync(string Source, string Target) => DecodeAsync(["-i", Source, "-map", "0:a:0", "-vn"], "aresample=async=1:first_pts=0", Target, File.Exists(Source));

    private static async Task<string?> DecodeAsync(string[] Input, string Filter, string Target, bool Present = true, string? Folder = null)
    {
        if (FfmpegExportService.FindFfmpeg() is not { } Ffmpeg || !Present)
        {
            return null;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        string Partial = $"{Target}.part";
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = Folder ?? "" };
        foreach (string Argument in (string[])["-v", "error", "-y", .. Input, "-af", Filter, "-ac", "2", "-ar", "48000", "-f", "f32le", Partial])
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

    private readonly record struct Treatment(string FilePath, double Isolation, string Model, bool Leveler);

    private static readonly ConcurrentDictionary<Treatment, Lazy<Task<string?>>> Treating = new();

    public static string? Treated(TimelineClip Clip)
    {
        Task<string?> Work = TreatedAsync(Clip);
        return Work.IsCompletedSuccessfully ? Work.Result : null;
    }

    public static Task<string?> TreatedAsync(TimelineClip Clip)
    {
        Treatment Key = new(Clip.FilePath, Math.Round(Clip.VoiceIsolation, 2), Clip.VoiceIsolation > 0 ? Clip.VoiceModel : "", Clip.DialogueLeveler);
        return Treating.GetOrAdd(Key, Made => new Lazy<Task<string?>>(() => Task.Run(() => TreatAsync(Made)))).Value;
    }

    private static async Task<string?> TreatAsync(Treatment Key)
    {
        string Stamp = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"{Key.Isolation:0.00}|{Key.Model}|{Key.Leveler}")))[..12];
        string Target = MediaImportService.CachePathFor(Key.FilePath, MediaImportService.AudioFolder, $".{Stamp}.f32");
        if (File.Exists(Target))
        {
            return Target;
        }

        string Leveler = Key.Leveler ? $",{Config.LevelerFilter}" : "";
        if (Key.Model.Length > 0 && Services.PluginService.AudioModels.FirstOrDefault(Model => Model.Id == Key.Model) is { } Model)
        {
            if (await EnsureAsync(new MediaAsset { FilePath = Key.FilePath, Kind = MediaKind.Audio }) is not { } Dry)
            {
                return null;
            }

            float[] Samples = new float[new FileInfo(Dry).Length / sizeof(float)];
            using (FileStream Reading = File.OpenRead(Dry))
            {
                Reading.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(Samples.AsSpan()));
            }

            float[] Wet;
            try
            {
                Wet = await Model.ProcessAsync(Samples, Rate, Channels, new Progress<double>(), CancellationToken.None);
            }
            catch (Exception Error)
            {
                Trace.WriteLine($"Voice model {Model.Id} stopped: {Error.Message}");
                return null;
            }

            float Amount = (float)Key.Isolation;
            for (int Index = 0; Index < Math.Min(Samples.Length, Wet.Length); Index++)
            {
                Samples[Index] = Samples[Index] * (1 - Amount) + Wet[Index] * Amount;
            }

            string Mixed = Key.Leveler ? $"{Target}.wet" : $"{Target}.part";
            await File.WriteAllBytesAsync(Mixed, System.Runtime.InteropServices.MemoryMarshal.AsBytes(Samples.AsSpan()).ToArray());
            if (!Key.Leveler)
            {
                File.Move(Mixed, Target, true);
                return Target;
            }

            string? Leveled = await DecodeAsync(["-f", "f32le", "-ar", "48000", "-ac", "2", "-i", Mixed], Config.LevelerFilter, Target);
            File.Delete(Mixed);
            return Leveled;
        }

        string Models = Path.Combine(AppContext.BaseDirectory, "Models");
        if (Key.Isolation > 0 && !File.Exists(Path.Combine(Models, Config.VoiceModelFile)))
        {
            return null;
        }

        string Isolate = Key.Isolation > 0 ? $",arnndn=m={Config.VoiceModelFile}:mix={Key.Isolation.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}" : "";
        return await DecodeAsync(["-i", Key.FilePath, "-map", "0:a:0", "-vn"], $"aresample=async=1:first_pts=0,aresample=48000{Isolate}{Leveler}", Target, File.Exists(Key.FilePath),
            Models);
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
