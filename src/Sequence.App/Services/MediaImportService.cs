using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Sequence.App.Engine;
using Sequence.App.Models;

namespace Sequence.App.Services;

public sealed class MediaImportService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".wmv"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".mp3", ".flac", ".aac", ".m4a", ".ogg", ".opus", ".wma"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tif", ".tiff"
    };

    private static readonly Dictionary<string, float[]> PeakCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> PeakOrder = [];
    private static readonly Dictionary<string, LinkedListNode<string>> PeakNodes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object PeakCacheLock = new();
    private static readonly SemaphoreSlim ProbeWorkers = new(Config.ImportWorkers);
    private static long PeakCacheBytes;

    internal static bool Probing => ProbeWorkers.CurrentCount < Config.ImportWorkers;

    private static readonly string ThumbnailFolder = Path.Combine(Config.DataFolder, "Thumbnails");

    internal static readonly string AudioFolder = Path.Combine(Config.DataFolder, "Audio");

    public IReadOnlyList<MediaAsset> ChooseFiles()
    {
        return CreateAssets(ChooseFilePaths());
    }

    public IReadOnlyList<string> ChooseFilePaths(IEnumerable<string>? AdditionalExtensions = null)
    {
        IEnumerable<string> Extensions = VideoExtensions.Concat(AudioExtensions).Concat(ImageExtensions).Concat(AdditionalExtensions ?? []);
        string Patterns = string.Join(";", Extensions.Select(NormalizeExtension).Distinct(StringComparer.OrdinalIgnoreCase).Select(Extension => $"*{Extension}"));
        OpenFileDialog Dialog = new()
        {
            Title = "Import media",
            Multiselect = true,
            Filter = $"Media|{Patterns}|All files|*.*"
        };

        return Dialog.ShowDialog() == true ? Dialog.FileNames : [];
    }

    public static IReadOnlyList<MediaAsset> CreateAssets(IEnumerable<string> FilePaths)
    {
        return FilePaths.Select(CreateAsset).OfType<MediaAsset>().ToList();
    }

    private static MediaAsset? CreateAsset(string FilePath)
    {
        string Extension = Path.GetExtension(FilePath);
        MediaKind? Kind = VideoExtensions.Contains(Extension) ? MediaKind.Video
            : AudioExtensions.Contains(Extension) ? MediaKind.Audio
            : ImageExtensions.Contains(Extension) ? MediaKind.Image
            : null;

        return Kind is null
            ? null
            : new MediaAsset
            {
                Name = Path.GetFileNameWithoutExtension(FilePath),
                FilePath = FilePath,
                Kind = Kind.Value,
                HasAudio = Kind == MediaKind.Audio,
                Duration = Kind == MediaKind.Image ? Config.DefaultImageSeconds : Config.DefaultClipSeconds
            };
    }

    private static string NormalizeExtension(string Extension)
    {
        return Extension.StartsWith('.') ? Extension : $".{Extension.TrimStart('*', '.')}";
    }

    public static async Task ProbeAsync(MediaAsset Asset)
    {
        string? FfmpegPath = FfmpegExportService.FindFfmpeg();
        if (FfmpegPath is null || !File.Exists(Asset.FilePath))
        {
            return;
        }

        await ProbeWorkers.WaitAsync();
        try
        {
            string FfprobePath = Path.Combine(Path.GetDirectoryName(FfmpegPath) ?? "", "ffprobe.exe");
            if (File.Exists(FfprobePath))
            {
                string Json = Encoding.UTF8.GetString(await RunAsync(FfprobePath,
                    ["-v", "error", "-show_entries", "stream=codec_type,codec_name,width,height,avg_frame_rate:stream_side_data=rotation:format=duration", "-of", "json", Asset.FilePath]));
                ApplyProbe(Asset, Json);
            }

            Task Thumbnail = Asset.Kind == MediaKind.Audio ? Task.CompletedTask : CreateThumbnailAsync(Asset, FfmpegPath);
            Task Sound = Asset.HasAudio ? LoadSoundAsync(Asset) : Task.CompletedTask;
            await Task.WhenAll(Thumbnail, Sound);
        }
        finally
        {
            ProbeWorkers.Release();
        }
    }

    public static void RestoreCached(MediaAsset Asset)
    {
        if (TryGetPeaks(Asset.FilePath, out float[]? Peaks))
        {
            Asset.Peaks = Peaks;
        }

        string ThumbnailPath = CachePathFor(Asset.FilePath, ThumbnailFolder, ".jpg");
        if (File.Exists(ThumbnailPath))
        {
            Asset.ThumbnailPath = ThumbnailPath;
        }

        string PcmPath = Engine.AudioCache.PathFor(Asset.FilePath);
        if (File.Exists(PcmPath))
        {
            Asset.PcmPath = PcmPath;
        }

        if (Asset.Peaks is null && ReadPeakFile(Asset.FilePath) is { } Saved)
        {
            CachePeaks(Asset.FilePath, Saved);
            Asset.Peaks = Saved;
        }
    }

    private static void ApplyProbe(MediaAsset Asset, string Json)
    {
        try
        {
            using JsonDocument Document = JsonDocument.Parse(Json);
            JsonElement Root = Document.RootElement;
            if (Root.TryGetProperty("format", out JsonElement Format)
                && Format.TryGetProperty("duration", out JsonElement DurationText)
                && double.TryParse(DurationText.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double Duration)
                && Asset.Kind != MediaKind.Image)
            {
                Asset.Duration = Duration;
            }

            if (!Root.TryGetProperty("streams", out JsonElement Streams))
            {
                return;
            }

            foreach (JsonElement Stream in Streams.EnumerateArray())
            {
                string? Type = Stream.GetProperty("codec_type").GetString();
                if (Type == "audio")
                {
                    Asset.HasAudio = true;
                }
                else if (Type == "video")
                {
                    Asset.VideoCodec = Stream.TryGetProperty("codec_name", out JsonElement Codec) ? Codec.GetString() ?? "" : "";
                    Asset.FramesPerSecond = Stream.TryGetProperty("avg_frame_rate", out JsonElement FrameRate) ? ParseFrameRate(FrameRate.GetString()) : 0;
                    if (Asset.Width == 0 && Stream.TryGetProperty("width", out JsonElement Width))
                    {
                        Asset.Width = Width.GetInt32();
                        Asset.Height = Stream.GetProperty("height").GetInt32();
                        bool Sideways = Stream.TryGetProperty("side_data_list", out JsonElement SideData)
                            && SideData.EnumerateArray().Any(Item => Item.TryGetProperty("rotation", out JsonElement Rotation) && Math.Abs(Rotation.GetDouble()) % 180 == 90);
                        if (Sideways)
                        {
                            (Asset.Width, Asset.Height) = (Asset.Height, Asset.Width);
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
        }
    }

    private static double ParseFrameRate(string? Value)
    {
        string[] Parts = Value?.Split('/') ?? [];
        if (Parts.Length == 2
            && double.TryParse(Parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double Numerator)
            && double.TryParse(Parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double Denominator)
            && Denominator != 0)
        {
            return Numerator / Denominator;
        }

        return double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double Parsed) ? Parsed : 0;
    }

    private static async Task CreateThumbnailAsync(MediaAsset Asset, string FfmpegPath)
    {
        string ThumbnailPath = CachePathFor(Asset.FilePath, ThumbnailFolder, ".jpg");
        if (!File.Exists(ThumbnailPath))
        {
            Directory.CreateDirectory(ThumbnailFolder);
            string Seek = Asset.Kind == MediaKind.Video ? Math.Min(1, Asset.Duration / 3).ToString("0.###", CultureInfo.InvariantCulture) : "0";
            await RunAsync(FfmpegPath, ["-v", "error", "-y", "-ss", Seek, "-i", Asset.FilePath, "-frames:v", "1", "-vf", "scale=240:-2", ThumbnailPath]);
        }

        if (File.Exists(ThumbnailPath))
        {
            Asset.ThumbnailPath = ThumbnailPath;
        }
    }

    private static async Task LoadSoundAsync(MediaAsset Asset)
    {
        string? PcmPath = await Engine.AudioCache.EnsureAsync(Asset);
        if (!TryGetPeaks(Asset.FilePath, out float[]? Peaks))
        {
            Peaks = ReadPeakFile(Asset.FilePath);
            if (Peaks is null && Engine.AudioCache.Source(PcmPath) is { } Source)
            {
                Peaks = await Task.Run(() => Engine.AudioCache.Peaks(Source));
                WritePeakFile(Asset.FilePath, Peaks);
            }

            if (Peaks is not null)
            {
                CachePeaks(Asset.FilePath, Peaks);
            }
        }

        Asset.Peaks = Peaks;
    }

    private static float[]? ReadPeakFile(string FilePath)
    {
        string PeakPath = CachePathFor(FilePath, AudioFolder, ".peaks");
        try
        {
            if (!File.Exists(PeakPath))
            {
                return null;
            }

            byte[] Bytes = File.ReadAllBytes(PeakPath);
            float[] Peaks = new float[Bytes.Length / sizeof(float)];
            Buffer.BlockCopy(Bytes, 0, Peaks, 0, Peaks.Length * sizeof(float));
            return Peaks;
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WritePeakFile(string FilePath, float[] Peaks)
    {
        byte[] Bytes = new byte[Peaks.Length * sizeof(float)];
        Buffer.BlockCopy(Peaks, 0, Bytes, 0, Bytes.Length);
        try
        {
            Directory.CreateDirectory(AudioFolder);
            File.WriteAllBytes(CachePathFor(FilePath, AudioFolder, ".peaks"), Bytes);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static float[] ComputePeaks(byte[] Samples, int SamplesPerPeak)
    {
        int SampleCount = Samples.Length / 2;
        float[] Peaks = new float[(SampleCount + SamplesPerPeak - 1) / SamplesPerPeak];
        for (int Index = 0; Index < SampleCount; Index++)
        {
            float Level = Math.Abs(BitConverter.ToInt16(Samples, Index * 2) / 32768f);
            int Bucket = Index / SamplesPerPeak;
            if (Level > Peaks[Bucket])
            {
                Peaks[Bucket] = Level;
            }
        }

        return Peaks;
    }

    public static string ThumbnailFor(string FilePath) => CachePathFor(FilePath, ThumbnailFolder, ".jpg");

    private static bool TryGetPeaks(string FilePath, out float[]? Peaks)
    {
        lock (PeakCacheLock)
        {
            if (!PeakCache.TryGetValue(FilePath, out Peaks))
            {
                return false;
            }

            PeakOrder.Remove(PeakNodes[FilePath]);
            PeakNodes[FilePath] = PeakOrder.AddLast(FilePath);
            return true;
        }
    }

    private static void CachePeaks(string FilePath, float[] Peaks)
    {
        lock (PeakCacheLock)
        {
            if (PeakCache.Remove(FilePath, out float[]? Existing))
            {
                PeakCacheBytes -= Existing.LongLength * sizeof(float);
                PeakOrder.Remove(PeakNodes[FilePath]);
                PeakNodes.Remove(FilePath);
            }

            PeakCache[FilePath] = Peaks;
            PeakNodes[FilePath] = PeakOrder.AddLast(FilePath);
            PeakCacheBytes += Peaks.LongLength * sizeof(float);
            long Limit = Config.WaveformMemoryMegabytes * 1024L * 1024L;
            while (PeakCacheBytes > Limit && PeakOrder.First is { } Oldest)
            {
                string RemovedPath = Oldest.Value;
                PeakOrder.RemoveFirst();
                PeakNodes.Remove(RemovedPath);
                if (PeakCache.Remove(RemovedPath, out float[]? Removed))
                {
                    PeakCacheBytes -= Removed.LongLength * sizeof(float);
                }
            }
        }
    }

    internal static string CachePathFor(string FilePath, string Folder, string Extension)
    {
        string Stamp = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath).Ticks.ToString(CultureInfo.InvariantCulture) : "";
        byte[] Hash = SHA1.HashData(Encoding.UTF8.GetBytes(FilePath.ToLowerInvariant() + Stamp));
        return Path.Combine(Folder, $"{Convert.ToHexString(Hash)}{Extension}");
    }

    internal static async Task<byte[]> RunAsync(string FileName, IEnumerable<string> Arguments)
    {
        ProcessStartInfo StartInfo = StartInfoFor(FileName, Arguments);
        using IDisposable Turn = await Scheduler.BackgroundAsync();
        try
        {
            using Process Process = Process.Start(StartInfo)!;
            Scheduler.Lower(Process, ProcessPriorityClass.Idle);
            using MemoryStream Output = new();
            Task ErrorDrain = Process.StandardError.ReadToEndAsync();
            await Process.StandardOutput.BaseStream.CopyToAsync(Output);
            await ErrorDrain;
            await Process.WaitForExitAsync();
            return Output.ToArray();
        }
        catch (Exception Exception) when (Exception is System.ComponentModel.Win32Exception or IOException)
        {
            return [];
        }
    }

    private static ProcessStartInfo StartInfoFor(string FileName, IEnumerable<string> Arguments)
    {
        ProcessStartInfo StartInfo = new(FileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string Argument in Arguments)
        {
            StartInfo.ArgumentList.Add(Argument);
        }

        return StartInfo;
    }
}
