using System.Diagnostics;
using System.Reflection;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Sequence.App.Services;

public sealed record UpdateAsset(string Name, Uri DownloadUrl, long Size, string? Digest);

public sealed record UpdateRelease(string Tag, Version Version, string Name, string Notes, Uri PageUrl, UpdateAsset? Installer);

public sealed class UpdateService
{
    private sealed class UpdatePreferences
    {
        public bool CheckAutomatically { get; set; } = true;
        public string? SkippedVersion { get; set; }
    }

    private static readonly string SettingsPath = Path.Combine(Config.DataFolder, "updates.json");
    public static Version CurrentVersion { get; } = ReadCurrentVersion();
    private static readonly HttpClient Client = CreateClient();
    private UpdatePreferences Preferences = LoadPreferences();

    public static string CurrentVersionText => $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";
    public bool CheckAutomatically => Preferences.CheckAutomatically;
    public string? SkippedVersion => Preferences.SkippedVersion;

    public async Task<UpdateRelease> GetLatestAsync(CancellationToken CancellationToken = default)
    {
        string Json = await Client.GetStringAsync(Config.LatestReleaseApiUrl, CancellationToken);
        return ParseRelease(Json);
    }

    public async Task<string> DownloadInstallerAsync(UpdateRelease Release, IProgress<double>? Progress = null, CancellationToken CancellationToken = default)
    {
        UpdateAsset Asset = Release.Installer ?? throw new InvalidOperationException("This release does not include the Sequence installer.");
        string? ExpectedHash = Asset.Digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
            ? Asset.Digest[7..]
            : null;
        if (ExpectedHash is null || ExpectedHash.Length != 64)
        {
            throw new InvalidDataException("GitHub did not provide a SHA-256 digest for this installer.");
        }

        string DownloadFolder = Path.Combine(Path.GetTempPath(), $"{Config.UpdateFolderPrefix}{Release.Version}");
        Directory.CreateDirectory(DownloadFolder);
        string InstallerPath = Path.Combine(DownloadFolder, Config.UpdateInstallerName);
        string PartialPath = $"{InstallerPath}.part";

        using HttpResponseMessage Response = await Client.GetAsync(Asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, CancellationToken);
        Response.EnsureSuccessStatusCode();
        long Total = Response.Content.Headers.ContentLength ?? Asset.Size;
        await using (Stream Input = await Response.Content.ReadAsStreamAsync(CancellationToken))
        await using (FileStream Output = new(PartialPath, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            byte[] Buffer = new byte[128 * 1024];
            long Written = 0;
            while (await Input.ReadAsync(Buffer, CancellationToken) is int Read && Read > 0)
            {
                await Output.WriteAsync(Buffer.AsMemory(0, Read), CancellationToken);
                Written += Read;
                if (Total > 0)
                {
                    Progress?.Report((double)Written / Total);
                }
            }
        }

        await using (FileStream Installer = File.OpenRead(PartialPath))
        {
            string ActualHash = Convert.ToHexString(await SHA256.HashDataAsync(Installer, CancellationToken));
            if (!ActualHash.Equals(ExpectedHash, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(PartialPath);
                throw new InvalidDataException("The downloaded installer did not match GitHub's SHA-256 digest.");
            }
        }

        File.Move(PartialPath, InstallerPath, true);
        return InstallerPath;
    }

    public static bool Installing
    {
        get
        {
            if (!Mutex.TryOpenExisting(Config.UpdateLockName, out Mutex? Lock))
            {
                return false;
            }

            Lock.Dispose();
            return true;
        }
    }

    public static async Task StartInstallerAsync(string InstallerPath)
    {
        string AppFolder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        ProcessStartInfo Start = new(InstallerPath) { UseShellExecute = false };
        foreach (string Argument in new[]
        {
            "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOCANCEL", "/FORCECLOSEAPPLICATIONS", "/UPDATE",
            $"/WAITPID={Environment.ProcessId}", $"/COMPONENTS={new BuiltIns(AppFolder).Components}", $"/DIR={AppFolder}"
        })
        {
            Start.ArgumentList.Add(Argument);
        }

        // Windows virus-scans the whole installer before the call returns.
        using Process Setup = await Task.Run(() => Process.Start(Start)) ?? throw new IOException("The installer didn't start.");
        Stopwatch Waited = Stopwatch.StartNew();
        while (!Installing)
        {
            if (Setup.HasExited)
            {
                throw new IOException("The installer closed before it could install anything.");
            }

            if (Waited.Elapsed.TotalSeconds > Config.InstallerStartSeconds)
            {
                Setup.Kill(true);
                throw new IOException("The installer didn't open.");
            }

            await Task.Delay(50);
        }
    }

    public static void ShowInstaller() => SetForegroundWindow(FindWindow("TWizardForm", Config.UpdateWindowTitle));

    public static void DeleteDownloads()
    {
        foreach (string Folder in Directory.EnumerateDirectories(Path.GetTempPath(), $"{Config.UpdateFolderPrefix}*"))
        {
            try
            {
                Directory.Delete(Folder, true);
            }
            catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public void SetCheckAutomatically(bool Enabled)
    {
        Preferences.CheckAutomatically = Enabled;
        SavePreferences();
    }

    public void Skip(string Tag)
    {
        Preferences.SkippedVersion = Tag;
        SavePreferences();
    }

    public bool IsSkipped(UpdateRelease Release) => Preferences.SkippedVersion == Release.Tag;

    internal static bool IsNewer(string Tag, Version Current)
    {
        return TryParseVersion(Tag, out Version? Available) && Available is not null && Available > Current;
    }

    internal static UpdateRelease ParseRelease(string Json)
    {
        using JsonDocument Document = JsonDocument.Parse(Json);
        JsonElement Root = Document.RootElement;
        string Tag = Root.GetProperty("tag_name").GetString() ?? throw new InvalidDataException("The release has no version tag.");
        if (!TryParseVersion(Tag, out Version? Version) || Version is null)
        {
            throw new InvalidDataException($"The release tag '{Tag}' is not a version.");
        }

        Uri PageUrl = new(Root.GetProperty("html_url").GetString() ?? Config.ReleasesUrl);
        string Name = Root.TryGetProperty("name", out JsonElement NameValue) ? NameValue.GetString() ?? Tag : Tag;
        string Notes = Root.TryGetProperty("body", out JsonElement NotesValue) ? NotesValue.GetString() ?? "" : "";
        UpdateAsset? Installer = null;
        if (Root.TryGetProperty("assets", out JsonElement Assets))
        {
            foreach (JsonElement Asset in Assets.EnumerateArray())
            {
                string AssetName = Asset.GetProperty("name").GetString() ?? "";
                if (!AssetName.Equals(Config.UpdateInstallerName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Installer = new UpdateAsset(
                    AssetName,
                    new Uri(Asset.GetProperty("browser_download_url").GetString()!),
                    Asset.TryGetProperty("size", out JsonElement Size) ? Size.GetInt64() : 0,
                    Asset.TryGetProperty("digest", out JsonElement Digest) ? Digest.GetString() : null);
                break;
            }
        }

        return new UpdateRelease(Tag, Version, Name, Notes, PageUrl, Installer);
    }

    private static bool TryParseVersion(string Value, out Version? Version)
    {
        string Numeric = Value.Trim().TrimStart('v', 'V').Split('-', '+')[0];
        return System.Version.TryParse(Numeric, out Version);
    }

    private static Version ReadCurrentVersion()
    {
        string Value = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        return TryParseVersion(Value, out Version? Version) && Version is not null ? Version : new Version(0, 0, 0);
    }

    private static HttpClient CreateClient()
    {
        HttpClient Result = new() { Timeout = TimeSpan.FromSeconds(Config.UpdateTimeoutSeconds) };
        Result.DefaultRequestHeaders.UserAgent.ParseAdd($"Sequence/{CurrentVersionText}");
        Result.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        Result.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2026-03-10");
        return Result;
    }

    private static UpdatePreferences LoadPreferences()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<UpdatePreferences>(File.ReadAllText(SettingsPath)) ?? new UpdatePreferences()
                : new UpdatePreferences();
        }
        catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new UpdatePreferences();
        }
    }

    private void SavePreferences()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Preferences));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string ClassName, string Title);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint Window);
}
