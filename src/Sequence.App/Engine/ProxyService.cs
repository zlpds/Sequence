using System.Collections.Concurrent;
using System.Globalization;
using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.Engine;

internal static class ProxyService
{
    private static readonly string Folder = Path.Combine(Config.DataFolder, "Proxies");
    private static readonly ConcurrentDictionary<string, Task> Pending = new(StringComparer.OrdinalIgnoreCase);

    public static event Action? Ready;

    public static bool Wants(MediaAsset Asset) => Asset.Kind == MediaKind.Video && Asset.Height > Config.ProxyHeight && File.Exists(Asset.FilePath);

    public static string? Find(string FilePath)
    {
        string ProxyPath = MediaImportService.CachePathFor(FilePath, Folder, ".mp4");
        if (!File.Exists(ProxyPath))
        {
            return null;
        }

        try
        {
            File.SetLastAccessTimeUtc(ProxyPath, DateTime.UtcNow);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }

        return ProxyPath;
    }

    public static void Request(IEnumerable<MediaAsset> Assets)
    {
        foreach (MediaAsset Asset in Assets.Where(Wants).Where(Asset => Find(Asset.FilePath) is null))
        {
            Pending.GetOrAdd(Asset.FilePath, _ => CreateAsync(Asset.FilePath));
        }
    }

    public static void Trim(long Budget) => Trim(Budget, Folder, MediaImportService.AudioFolder);

    public static void Trim(long Budget, params string[] Folders)
    {
        try
        {
            List<FileInfo> Files = Folders
                .Where(Directory.Exists)
                .SelectMany(Path => new DirectoryInfo(Path).EnumerateFiles())
                .OrderBy(File => File.LastAccessTimeUtc > File.LastWriteTimeUtc ? File.LastAccessTimeUtc : File.LastWriteTimeUtc)
                .ToList();
            long Total = Files.Sum(File => File.Length);
            foreach (FileInfo File in Files)
            {
                if (Total <= Budget)
                {
                    break;
                }

                long Length = File.Length;
                try
                {
                    File.Delete();
                    Total -= Length;
                }
                catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static async Task CreateAsync(string FilePath)
    {
        try
        {
            string? Ffmpeg = FfmpegExportService.FindFfmpeg();
            if (Ffmpeg is null)
            {
                return;
            }

            Directory.CreateDirectory(Folder);
            string ProxyPath = MediaImportService.CachePathFor(FilePath, Folder, ".mp4");
            string PartialPath = Path.ChangeExtension(ProxyPath, ".part.mp4");
            await MediaImportService.RunAsync(Ffmpeg, ["-v", "error", "-y", "-i", FilePath, "-map", "0:v:0", "-vf", $"scale=-2:{Config.ProxyHeight.ToString(CultureInfo.InvariantCulture)}",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-g", "15", "-pix_fmt", "yuv420p", "-an", PartialPath]);
            if (File.Exists(PartialPath))
            {
                File.Move(PartialPath, ProxyPath, true);
                Trim(EngineSettings.Current.CacheDiskBytes);
                Ready?.Invoke();
            }
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            Pending.TryRemove(FilePath, out _);
        }
    }
}
