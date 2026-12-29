namespace Sequence.App;

using Sequence.App.Models;

public static class Config
{
    public const string AppName = "Sequence";
    public const string AppUserModelId = "Sequence.Editor";
    public const int FrameWaitSeconds = 30;
    public const int SheetPixels = 1560;
    public const int SheetFrames = 36;
    public const double MomentStepSeconds = 0.1;
    public const string DiscordApplicationId = "1580776294411665602";
    public const string ProjectExtension = ".sequence";
    public const string TemplateExtension = ".sequencetemplate";
    public const int ProjectFormatVersion = 2;
    public const string PluginFolderName = "plugins";
    public const int PluginLogLines = 500;
    public const string DefaultTheme = "Dark";
    public const string RepositoryUrl = "https://github.com/zlpds/Sequence";
    public const string ReleasesUrl = "https://github.com/zlpds/Sequence/releases";
    public const string CrashReportUrl = "https://sequence-crash-relay.sequence-editor.workers.dev";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/zlpds/Sequence/releases/latest";
    public const string UpdateInstallerName = "SequenceSetup.exe";
    public const string UpdateFolderPrefix = "SequenceUpdate-";
    public const string UpdateLockName = "SequenceUpdating";
    public const string UpdateWindowTitle = "Updating Sequence";
    public const string UpdatedFlag = "--updated";
    public const int InstallerStartSeconds = 90;
    public const int UpdateTimeoutSeconds = 15;
    public const int UpdateCheckMinutes = 5;
    public const int UpdateNoteLines = 12;
    public static readonly string DataFolder = Environment.GetEnvironmentVariable("SEQUENCE_DATA_FOLDER") is { Length: > 0 } Override ? Override : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } Local ? Local : Path.GetTempPath(), AppName);

    public const double DefaultClipSeconds = 10;
    public const double DefaultImageSeconds = 5;
    public const double DefaultTextSeconds = 3;
    public const double DefaultTextSize = 72;
    public const double MinimumTextSize = 16;
    public const double MaximumTextSize = 240;
    public const double MaximumTextOutline = 12;
    public const double MaximumTextPadding = 80;
    public const double MinimumClipSeconds = 0.1;
    public const double MinimumSpeed = 0.05;
    public const double MaximumSpeed = 20;
    public const double FreezeSeconds = 2;
    public const double ShuttleMaximum = 8;
    public const int MaximumNesting = 8;
    public const double AdjustmentSeconds = 5;
    public const double NullSize = 200;
    public const int MotionBlurSamples = 8;
    public const double RetimeSegmentSeconds = 0.25;
    public const double AutomationStepSeconds = 0.05;
    public const double DissolveSeconds = 0.5;
    public const double FadeTransitionSeconds = 0.35;
    public const double MinimumTransitionSeconds = 0.05;
    public const double MaximumTransitionSeconds = 5;
    public const double MaximumFadeSeconds = 5;
    public const double MaximumCrossfadeSeconds = 5;
    public const double MinimumFilterHz = 20;
    public const double MaximumFilterHz = 20_000;
    public const double DuckDb = -15;
    public const double DuckDeepestDb = -40;
    public const double DuckThresholdDb = -38;
    public const double DuckAttackSeconds = 0.04;
    public const double DuckReleaseSeconds = 0.45;
    public const double DuckHoldSeconds = 0.25;
    public const double StretchResyncSeconds = 0.01;
    public const string VoiceModelFile = "rnnoise-sh.rnnn";
    public const string LevelerFilter = "speechnorm=e=12.5:r=0.0001:l=1";
    public const double SceneThreshold = 10;
    public const double SceneShortestSeconds = 0.4;
    public const int FlowLevels = 4;
    public const int FlowIterations = 3;
    public const int FlowDownscale = 4;
    public const double PrerollSeconds = 3;
    public const int StillWidth = 480;
    public const int CacheSegmentPadFrames = 6;
    public const double CacheHeavyMilliseconds = 20;
    public const int MaskFrameLimit = 3000;

    public const double VideoTrackHeight = 62;
    public const double AudioTrackHeight = 54;
    public const double DefaultPixelsPerSecond = 40;
    public const double MinimumPixelsPerSecond = 0.5;
    public const double MaximumPixelsPerSecond = 600;
    public const double SnapPixels = 12;
    public const double NeighbourSnapPixels = 24;
    public const double EditPointTolerance = 1e-6;
    public const double TrimHandlePixels = 7;
    public const double TimelineTailSeconds = 30;

    public const double SilenceDb = -60;
    public const double SilenceAboveFloorDb = 10;
    public const double SilenceBelowLoudDb = 18;
    public const double SilenceShortestSeconds = 0.5;
    public const double SilenceBreathSeconds = 0.12;
    public const int SlowestBeatsPerMinute = 60;
    public const int FastestBeatsPerMinute = 200;
    public const double MaximumGainDb = 12;
    public const double MinimumZoom = 0.5;
    public const double MaximumZoom = 4;
    public const int PeaksPerSecond = 100;
    public const int WaveformMemoryMegabytes = 256;
    public const int UndoLimit = 200;
    public const double PlaybackStartTimeoutSeconds = 1;
    public const double PlaybackWarmupLeadSeconds = 2;
    public const double PlaybackWarmupSeconds = 0.5;
    public const double PlaybackLookaheadSeconds = 1;
    public const int FrameCacheMegabytes = 1024;
    public const int ExportCacheMegabytes = 512;
    public const int CacheDiskGigabytes = 20;
    public const int ProxyHeight = 540;
    public const int ScopeWidth = 512;
    public const int ScopeHeight = 256;
    public const int SmartRenderParallelSpans = 3;
    public const double PreviewRenderBudgetMilliseconds = 12;
    public const double ExportLookaheadSeconds = 0.5;
    public const int LightDecodePixels = 1920 * 1088;
    public const string VideoLibraryFolder = "FFmpeg";
    public const double PlaybackAudioDriftSeconds = 0.25;
    public const double PlaybackAudioSettleSeconds = 1;
    public const double PlaybackResumeToleranceSeconds = 0.3;
    public const int AutosaveSeconds = 30;
    public const int SyncRate = 8000;
    public const double PresentSpinMilliseconds = 2;
    public const double SlowTickMilliseconds = 10;
    public const int ReservedSurfaces = 4;
    public const double SyncSeconds = 180;
    public const int BackupCount = 20;
    public const int IdleTickMilliseconds = 33;
    public const double ScrubPreviewSeconds = 10;
    public const int ScrubSoundMilliseconds = 90;
    public const int AutoCpuMaxPixels = 1280 * 720;
    public const int AutoCpuMinimumCores = 8;
    public const int EncoderProbeSeconds = 15;
    public static readonly int ImportWorkers = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);

    public static readonly IReadOnlyList<string> Themes = ["Dark", "Midnight", "Light"];
    public static readonly IReadOnlyList<string> GraphicsCards = ["Fastest", "Power saving", "Let Windows decide"];

    public static readonly IReadOnlyDictionary<string, string> Fonts = new Dictionary<string, string>
    {
        ["Segoe UI"] = "segoeui.ttf",
        ["Segoe UI Bold"] = "segoeuib.ttf",
        ["Arial"] = "arial.ttf",
        ["Arial Black"] = "ariblk.ttf",
        ["Impact"] = "impact.ttf",
        ["Georgia"] = "georgia.ttf",
        ["Consolas"] = "consola.ttf",
        ["Times New Roman"] = "times.ttf"
    };

    public static readonly IReadOnlyDictionary<string, string> BoldFonts = new Dictionary<string, string>
    {
        ["Segoe UI"] = "segoeuib.ttf",
        ["Segoe UI Bold"] = "segoeuib.ttf",
        ["Arial"] = "arialbd.ttf",
        ["Arial Black"] = "ariblk.ttf",
        ["Impact"] = "impact.ttf",
        ["Georgia"] = "georgiab.ttf",
        ["Consolas"] = "consolab.ttf",
        ["Times New Roman"] = "timesbd.ttf"
    };

    public static readonly IReadOnlyDictionary<string, string> ItalicFonts = new Dictionary<string, string>
    {
        ["Segoe UI"] = "segoeuii.ttf",
        ["Arial"] = "ariali.ttf",
        ["Georgia"] = "georgiai.ttf",
        ["Consolas"] = "consolai.ttf",
        ["Times New Roman"] = "timesi.ttf"
    };

    public static readonly IReadOnlyDictionary<string, string> BoldItalicFonts = new Dictionary<string, string>
    {
        ["Segoe UI"] = "segoeuiz.ttf",
        ["Segoe UI Bold"] = "segoeuiz.ttf",
        ["Arial"] = "arialbi.ttf",
        ["Georgia"] = "georgiaz.ttf",
        ["Consolas"] = "consolaz.ttf",
        ["Times New Roman"] = "timesbi.ttf"
    };

    public static readonly IReadOnlyList<string> TextColors = ["#FFFFFF", "#FFE14D", "#111111", "#FF5A5F", "#4DD6FF", "#7CFF8A"];

    public static readonly IReadOnlyList<string> MarkerColors = ["#4D9DFF", "#FFE14D", "#FF7A85", "#7CFF8A", "#C58CFF"];

    public const string SpeechEngineUrl = "https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-x64.zip";
    public const string SpeechEngineSha256 = "ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b";
    public const long SpeechEngineBytes = 9_168_428;
    public const string SpeechModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";
    public const long AskBeforeDownloadBytes = 100_000_000;
    public const double CaptionPauseSeconds = 0.6;
    public const int CaptionCharacters = 42;
    public const double CaptionLongestSeconds = 5;

    public static readonly IReadOnlyList<Services.SpeechModel> SpeechModels =
    [
        new("Fast", "ggml-base-q5_1.bin", 59_707_625, "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898"),
        new("Accurate", "ggml-small-q5_1.bin", 190_085_487, "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb"),
        new("Best", "ggml-large-v3-turbo-q5_0.bin", 574_041_195, "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2")
    ];

    public static readonly IReadOnlyList<Services.SpeechLanguage> SpeechLanguages =
    [
        new("Detect", "auto"), new("English", "en"), new("Spanish", "es"), new("French", "fr"), new("German", "de"), new("Italian", "it"), new("Portuguese", "pt"),
        new("Dutch", "nl"), new("Polish", "pl"), new("Turkish", "tr"), new("Russian", "ru"), new("Ukrainian", "uk"), new("Arabic", "ar"), new("Hindi", "hi"),
        new("Japanese", "ja"), new("Korean", "ko"), new("Chinese", "zh")
    ];

    public const int ExportsReported = 10;

    public static readonly IReadOnlySet<string> CommandsWithWindows = new HashSet<string>
    {
        "palette", "shortcuts", "new", "open", "home", "save", "save-as", "import", "relink", "export", "export-range", "export-clip", "render-queue", "project-settings", "settings", "updates",
        "plugins", "format", "find", "exit", "releases", "report", "setup", "shortcut-sheet", "save-version", "collect", "relink-folder", "versions", "paste-attributes", "full-screen", "mask-object",
        "import-captions", "import-project", "import-timeline", "export-timeline", "save-project-preset", "run-script", "quick-open", "insert-template", "save-template", "export-captions",
        "graph-editor", "scopes", "voiceover", "adr", "transcript", "text-to-speech"
    };

    public static readonly IReadOnlyList<double> PauseChoices = [0.5, 0.75, 1, 1.5, 2];

    public static readonly IReadOnlyList<(string Name, string Color)> LabelColors =
        [("Red", "#E5534B"), ("Orange", "#E0823D"), ("Yellow", "#D4B83A"), ("Green", "#57AB5A"), ("Blue", "#539BF5"), ("Purple", "#B083F0")];

    public static readonly IReadOnlyList<PlatformPreset> PlatformPresets =
    [
        new("Widescreen 1080p", "YouTube and most players", 1920, 1080, 60, 12_000, 384),
        new("Vertical short", "Shorts, Reels, TikTok", 1080, 1920, 60, 12_000, 256),
        new("Portrait 4:5", "Instagram and Facebook feed", 1080, 1350, 60, 10_000, 256),
        new("Square", "Feeds and ads", 1080, 1080, 60, 10_000, 256),
        new("4K UHD", "Masters and big screens", 3840, 2160, 60, 68_000, 384),
        new("Cinema 2.39:1", "Letterboxed scope look", 1920, 804, 24, 8_000, 384)
    ];
}
