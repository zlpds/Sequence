using Sequence.App.Models;

namespace Sequence.App.Services;

public sealed class BuiltIn(string Id, string Name, string Description, Func<bool> Present, Func<long> Bytes, Func<bool> Available) : ObservableObject
{
    private bool BusyValue;
    private string StatusValue = "";

    public string Id { get; } = Id;
    public string Name { get; } = Name;
    public string Description { get; } = Description;
    public bool Installed => Present();
    public bool CanInstall => Available();
    public string Action => Installed ? "Remove" : "Install";
    public string SizeLabel => Installed ? Size(Bytes()) : "Not installed";

    public bool Busy
    {
        get => BusyValue;
        set => SetField(ref BusyValue, value);
    }

    public string Status
    {
        get => StatusValue;
        set => SetField(ref StatusValue, value);
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Installed));
        OnPropertyChanged(nameof(Action));
        OnPropertyChanged(nameof(SizeLabel));
    }

    private static string Size(long Count) => Count >= 1_000_000 ? $"{Count / 1_000_000.0:0} MB" : $"{Math.Max(1, Count / 1000)} KB";
}

public sealed class BuiltIns
{
    public const string Mcp = "mcp";
    public const string Voice = "voice";
    public const string Speech = "speech";

    private readonly string AppFolder;
    private readonly PluginService? Plugins;

    public BuiltIns(string AppFolder, PluginService? Plugins = null)
    {
        this.AppFolder = AppFolder;
        this.Plugins = Plugins;
        Items =
        [
            new BuiltIn(Mcp, "AI app connector (MCP)", "Lets ChatGPT, Claude and other AI apps read and edit the open project when you ask them to. It only listens on this computer.",
                () => HasMcp, () => Length(McpPath), () => File.Exists(Path.Combine(Extras, "McpServer.dll"))),
            new BuiltIn(Voice, "Voice isolation model", "Takes music, wind and room noise out from behind voices.",
                () => HasVoice, () => Length(VoicePath), () => File.Exists(Path.Combine(Extras, Config.VoiceModelFile))),
            new BuiltIn(Speech, "Speech to text", "Transcripts, captions and cutting by words. Runs on this computer; the engine and the Fast model download from GitHub and Hugging Face.",
                () => Transcriber.IsInstalled, () => Transcriber.InstalledBytes, () => true)
        ];
    }

    public IReadOnlyList<BuiltIn> Items { get; }

    private string Extras => Path.Combine(AppFolder, "extras");

    public string McpPath => Path.Combine(AppFolder, Config.PluginFolderName, "McpServer", "McpServer.dll");

    public string VoicePath => Path.Combine(AppFolder, "Models", Config.VoiceModelFile);

    public bool HasMcp => File.Exists(McpPath) && !File.Exists($"{McpPath}.remove");

    public bool HasVoice => File.Exists(VoicePath);

    public static string DesktopShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Sequence.lnk");

    public string Components => string.Join(",", new[] { "main", HasMcp ? Mcp : "", HasVoice ? Voice : "", Transcriber.IsInstalled ? Speech : "", File.Exists(DesktopShortcut) ? "desktop" : "" }.Where(Part => Part.Length > 0));

    private static long Length(string FilePath) => File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0;

    public async Task InstallAsync(BuiltIn Item, IProgress<string> Progress, CancellationToken Cancellation)
    {
        switch (Item.Id)
        {
            case Mcp:
                Directory.CreateDirectory(Path.GetDirectoryName(McpPath)!);
                File.Copy(Path.Combine(Extras, "McpServer.dll"), McpPath, true);
                Plugins?.Add(McpPath);
                break;
            case Voice:
                Directory.CreateDirectory(Path.GetDirectoryName(VoicePath)!);
                File.Copy(Path.Combine(Extras, Config.VoiceModelFile), VoicePath, true);
                break;
            case Speech:
                await Transcriber.PrepareAsync(Config.SpeechModels[0], new Progress<SpeechStep>(Step => Progress.Report(Step.Text)), Cancellation);
                break;
        }

        Item.Refresh();
    }

    public void Remove(BuiltIn Item)
    {
        switch (Item.Id)
        {
            case Mcp when Plugins is not null:
                Plugins.Remove(McpPath);
                break;
            case Mcp:
                File.Delete(McpPath);
                break;
            case Voice:
                File.Delete(VoicePath);
                break;
            case Speech:
                Transcriber.Remove();
                break;
        }

        Item.Refresh();
    }
}
