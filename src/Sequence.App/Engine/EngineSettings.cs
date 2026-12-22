using System.Text.Json;

namespace Sequence.App.Engine;

public sealed class EngineSettings
{
    private static readonly string FilePath = Path.Combine(Config.DataFolder, "engine.json");

    public static EngineSettings Current { get; } = Load();

    public bool HardwareDecoding { get; set; } = true;
    public bool CompatibilityMode { get; set; }
    public string GraphicsCard { get; set; } = "Fastest";
    public int FrameMemoryMegabytes { get; set; } = Config.FrameCacheMegabytes;
    public int CacheDiskGigabytes { get; set; } = Config.CacheDiskGigabytes;
    public bool DiscordPresence { get; set; } = true;
    public bool DiscordProjectName { get; set; }
    public string PreviewQuality { get; set; } = "Auto";
    public bool UseProxies { get; set; }
    public bool ScrubSound { get; set; } = true;
    public bool Welcomed { get; set; }
    public string ProjectsFolder { get; set; } = "";
    public double[]? WindowBounds { get; set; }
    public bool WindowMaximized { get; set; }

    public static bool DiscordAvailable => Config.DiscordApplicationId.Length > 0;

    public long FrameMemoryBytes => Math.Clamp(FrameMemoryMegabytes, 128, 16_384) * 1024L * 1024;
    public long CacheDiskBytes => Math.Clamp(CacheDiskGigabytes, 1, 2_000) * 1024L * 1024 * 1024;

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Config.DataFolder);
            File.WriteAllText(FilePath + ".part", JsonSerializer.Serialize(this));
            File.Move(FilePath + ".part", FilePath, true);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static EngineSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<EngineSettings>(File.ReadAllText(FilePath)) ?? new() : new();
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }
}
