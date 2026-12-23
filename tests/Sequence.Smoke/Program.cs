using System.Diagnostics;
using System.Windows;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.PluginSdk;

if (args.Length != 1 || !File.Exists(args[0]))
{
    throw new ArgumentException("Pass the full path to ffmpeg.exe.");
}

Environment.SetEnvironmentVariable("SEQUENCE_DATA_FOLDER", Path.Combine(Path.GetTempPath(), $"SequenceSmokeData-{Environment.ProcessId}"));
Sequence.App.Engine.AudioPlayer.Silent = true;
string FfmpegPath = Path.GetFullPath(args[0]);
Environment.SetEnvironmentVariable("PATH", $"{Path.GetDirectoryName(FfmpegPath)}{Path.PathSeparator}{Environment.GetEnvironmentVariable("PATH")}");

if (Environment.GetEnvironmentVariable("SEQUENCE_SMOKE_ONLY") is { Length: > 0 } Only)
{
    string Scratch = Path.Combine(Path.GetTempPath(), $"SequenceSmoke-{Guid.NewGuid():N}");
    Directory.CreateDirectory(Scratch);
    try
    {
        Task Single = Only switch
        {
            "looks" => LookChecks.RunAsync(FfmpegPath, Scratch),
            "motion" => Task.Run(MotionChecks.Run),
            "edit" => Task.Run(EditChecks.Run),
            "workflow" => Task.Run(WorkflowChecks.Run),
            "mcp" => Task.Run(async () =>
            {
                await McpChecks.RunAsync();
                await McpChecks.CheckBuiltInsAsync();
            }),
            "interchange" => Task.Run(InterchangeChecks.Run),
            "crash" => Task.Run(CrashChecks.Run),
            "speech" => SpeechChecks.RunAsync(FfmpegPath, Scratch),
            "text" => TextChecks.RunAsync(Scratch),
            "delivery" => DeliveryChecks.RunAsync(FfmpegPath, Scratch),
            "audio" => AudioChecks.RunAsync(FfmpegPath, Scratch),
            _ => throw new ArgumentException($"There's no check group called {Only}.")
        };
        await Single;
        Console.WriteLine($"{Only} checks passed");
    }
    finally
    {
        Directory.Delete(Scratch, true);
    }

    return;
}

EditChecks.Run();
WorkflowChecks.Run();
await McpChecks.RunAsync();
await McpChecks.CheckBuiltInsAsync();
InterchangeChecks.Run();
CrashChecks.Run();
MotionChecks.Run();
ProjectState Defaults = new();
Check(Defaults.Tracks.Count == 2 && Defaults.Tracks[0].Name == "V1" && Defaults.Tracks[1].Name == "A1", "New projects should start with one video track and one audio track");
TimelineClip Faded = new() { OutPoint = 2, FadeInSeconds = 1, FadeOutSeconds = 1 };
Check(Faded.FadeLevelAt(0.5) == 0.5 && Faded.FadeLevelAt(1.5) == 0.5, "Clip fades should shape both ends of a clip");
Faded.FadeInSeconds = 9;
Check(Faded.FadeInSeconds == 2, "Clip fades should not run longer than the clip");
ProjectState CrossfadeProject = new();
Track CrossfadeOutTrack = CrossfadeProject.Tracks[1];
Track CrossfadeInTrack = new() { Name = "A2", Kind = TrackKind.Audio };
CrossfadeProject.Tracks.Add(CrossfadeInTrack);
TimelineClip CrossfadeOut = new() { Kind = MediaKind.Audio, Start = 0, OutPoint = 3 };
TimelineClip CrossfadeIn = new() { Kind = MediaKind.Audio, Start = 2, OutPoint = 3, CrossfadeSeconds = 1 };
CrossfadeOutTrack.Clips.Add(CrossfadeOut);
CrossfadeInTrack.Clips.Add(CrossfadeIn);
double EqualPower = Math.Sqrt(0.5);
Check(Math.Abs(AudioCrossfade.LevelAt(CrossfadeProject, CrossfadeOutTrack, CrossfadeOut, 2.5, false) - EqualPower) < 0.001
    && Math.Abs(AudioCrossfade.LevelAt(CrossfadeProject, CrossfadeInTrack, CrossfadeIn, 2.5, false) - EqualPower) < 0.001,
    "Overlapping audio tracks should use an equal-power crossfade");
CrossfadeIn.CrossfadeCurve = CrossfadeCurve.Linear;
Check(Math.Abs(AudioCrossfade.LevelAt(CrossfadeProject, CrossfadeOutTrack, CrossfadeOut, 2.5, false) - 0.5) < 0.001
    && Math.Abs(AudioCrossfade.LevelAt(CrossfadeProject, CrossfadeInTrack, CrossfadeIn, 2.5, false) - 0.5) < 0.001,
    "Linear crossfades should match on both sides");

Rect Wide = Reframe.Layout(1920, 1080, 1080, 1920, FitMode.Fill, 1, 0, 0.5);
Check(Wide.Width == 3414 && Wide.Height == 1920 && Wide.X == 0, "Fill should cover a vertical frame and clamp to the left edge");
Rect Centered = Reframe.Layout(1920, 1080, 1080, 1920, FitMode.Fit, 1, 0.5, 0.5);
Check(Centered.Width == 1080 && Centered.Y == 656, "Fit should letterbox in the middle");
TimelineClip Panned = new() { Keyframes = [new(1, 0, 0.5), new(3, 1, 0.5)] };
Check(Reframe.FocalAt(Panned, 2).X == 0.5 && Reframe.FocalAt(Panned, 0).X == 0 && Reframe.FocalAt(Panned, 9).X == 1, "Keyframes should ease between and hold outside");
float[] Peaks = MediaImportService.ComputePeaks([0, 0, 0, 64, 0, 0, 0, 192], 2);
Check(Peaks.Length == 2 && Peaks[0] == 0.5f && Peaks[1] == 0.5f, "Peaks should take the loudest sample per window");
PluginService Plugins = new();
Plugins.RegisterCommand(new SmokeCommand());
bool DuplicateRejected = false;
try
{
    Plugins.RegisterCommand(new SmokeCommand());
}
catch (InvalidOperationException)
{
    DuplicateRejected = true;
}

Check(Plugins.ApiVersion == new Version(1, 8) && DuplicateRejected, "Plugin API 1.8 should reject duplicate component ids");

string TestPath = Path.Combine(Path.GetTempPath(), $"SequenceSmoke-{Guid.NewGuid():N}");
Directory.CreateDirectory(TestPath);
try
{
    string FirstPath = Path.Combine(TestPath, "First.mp4");
    string SecondPath = Path.Combine(TestPath, "Second.mp4");
    string MusicPath = Path.Combine(TestPath, "Music.wav");
    string OutputPath = Path.Combine(TestPath, "Output.mp4");
    string FlatOutputPath = Path.Combine(TestPath, "Flat.mp4");
    string SmartOutputPath = Path.Combine(TestPath, "Smart.mp4");
    await Run(FfmpegPath, "-y", "-f", "lavfi", "-i", "testsrc=s=1280x720:r=30:d=3", "-f", "lavfi", "-i", "sine=frequency=440:duration=3", "-shortest", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", FirstPath);
    await Run(FfmpegPath, "-y", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=30:d=3", "-f", "lavfi", "-i", "sine=frequency=660:duration=3", "-shortest", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", SecondPath);
    await Run(FfmpegPath, "-y", "-f", "lavfi", "-i", "sine=frequency=220:duration=5", MusicPath);

    ProjectState Project = new() { ProjectName = "Smoke", CanvasWidth = 360, CanvasHeight = 640, FramesPerSecond = 30 };
    EngineChecks.Step("Probing media");
    MediaAsset First = await Probe(FirstPath, MediaKind.Video);
    MediaAsset Second = await Probe(SecondPath, MediaKind.Video);
    MediaAsset Music = await Probe(MusicPath, MediaKind.Audio);
    Check(First.Width == 1280 && First.HasAudio && First.VideoCodec == "h264" && Math.Abs(First.FramesPerSecond - 30) < 0.01 && Math.Abs(First.Duration - 3) < 0.1, "Probe should read video metadata, audio and duration");
    Check(First.Peaks is { Length: > 250 } && First.Peaks.Any(Peak => Peak > 0), "Waveform peaks should stream from audio sources");

    ProjectState SmartProject = new() { ProjectName = "Smart", CanvasWidth = 1280, CanvasHeight = 720, FramesPerSecond = 30 };
    SmartProject.Assets.Add(First);
    TimelineClip SmartVideo = Clip(First, MediaKind.Video, 0, First.Duration, _ => { });
    TimelineClip SmartAudio = Clip(First, MediaKind.Audio, 0, First.Duration, _ => { });
    SmartVideo.LinkId = SmartAudio.LinkId = Guid.NewGuid();
    SmartProject.Tracks[0].Clips.Add(SmartVideo);
    SmartProject.Tracks[1].Clips.Add(SmartAudio);
    Check(FfmpegExportService.CanSmartCopy(SmartProject, SmartOutputPath), "Unchanged source video should use smart copy");
    EngineChecks.Step("Smart copy export");
    FfmpegExportService SmartExporter = new();
    Stopwatch SmartExportTime = Stopwatch.StartNew();
    await SmartExporter.ExportAsync(SmartProject, SmartOutputPath, FfmpegExportService.Presets[4], new Progress<double>(), CancellationToken.None);
    SmartExportTime.Stop();
    Check(SmartExporter.ActiveEncoderName.StartsWith("Smart copy") && File.Exists(SmartOutputPath), "Smart copy should bypass video encoding");

    ProjectState FlatProject = new() { CanvasWidth = 1280, CanvasHeight = 720, FramesPerSecond = 30 };
    FlatProject.Tracks[0].Clips.Add(Clip(First, MediaKind.Video, 0, 1.5, _ => { }));
    FlatProject.Tracks[0].Clips.Add(Clip(First, MediaKind.Video, 1.5, 3, Clip => Clip.InPoint = 1.5));
    FlatProject.EncoderPreference = "CPU (libx264)";
    string FlatAudioPath = Path.ChangeExtension(FlatOutputPath, ".wav");
    EngineChecks.Step("Flat export");
    await new FfmpegExportService().ExportAsync(FlatProject, FlatOutputPath, FfmpegExportService.Presets[4], new Progress<double>(), CancellationToken.None, FlatAudioPath);
    Check(File.Exists(FlatOutputPath), "Flat timeline export should finish");
    Check(new FileInfo(FlatAudioPath).Length > 44, "A video export with a WAV copy should write the sound too");

    Track V1 = Project.Tracks[0];
    Track A1 = Project.Tracks[1];
    Track V2 = new() { Name = "V2", Kind = TrackKind.Video };
    Track A2 = new() { Name = "A2", Kind = TrackKind.Audio };
    Project.Tracks.Insert(0, V2);
    Project.Tracks.Add(A2);
    V1.Clips.Add(Clip(First, MediaKind.Video, 0, 2, Clip => { Clip.Fit = FitMode.Fill; Clip.Keyframes = [new(0, 0, 0.5), new(2, 1, 0.5)]; }));
    V1.Clips.Add(Clip(Second, MediaKind.Video, 2, 2, Clip => { Clip.Fit = FitMode.Blur; Clip.Transition = TransitionKind.SlideLeft; Clip.TransitionSeconds = 0.4; }));
    A1.Clips.Add(Clip(First, MediaKind.Audio, 0, 2, _ => { }));
    A1.Clips.Add(Clip(Second, MediaKind.Audio, 2, 2, Clip => Clip.Transition = TransitionKind.Dissolve));
    A2.Clips.Add(Clip(Music, MediaKind.Audio, 0.5, 3, Clip =>
    {
        Clip.CrossfadeSeconds = 0.5;
        Clip.CrossfadeCurve = CrossfadeCurve.Exponential;
        Clip.FadeOutSeconds = 1;
        Clip.HighPassHz = 80;
        Clip.LowPassHz = 16_000;
        Clip.NoiseGate = true;
        Clip.NoiseGateThresholdDb = -60;
        Clip.Compressor = true;
        Clip.CompressorMakeupDb = 3;
        Clip.Limiter = true;
        Clip.Room = 0.15;
    }));
    A2.Pan = -0.5;
    V2.Clips.Add(new TimelineClip
    {
        Kind = MediaKind.Text,
        Text = "Smoke: test's \"quotes\"\nline two",
        Start = 0.5,
        OutPoint = 2,
        FontSize = 32,
        PositionY = 0.8,
        TextBold = true,
        TextItalic = true,
        TextAlignment = TextAlignmentMode.Left,
        TextOpacity = 0.8,
        TextBackground = true,
        TextBackgroundColor = "#111111",
        TextBackgroundOpacity = 0.7,
        TextPadding = 10
    });
    Project.Markers.Add(new TimelineMarker { Time = 1, Name = "Review" });
    Project.RangeIn = 0.5;
    Project.RangeOut = 3.5;

    string ProjectPath = ProjectLibrary.UniquePath(TestPath, "Smoke: test?");
    Check(Path.GetFileName(ProjectPath) == "Smoke_ test_.sequence", "Project file names should replace characters Windows rejects");
    ProjectService Recovery = new(Path.Combine(TestPath, "Recovery"));
    await Recovery.CreateAsync(new ProjectState(), ProjectPath);
    Check(ProjectLibrary.UniquePath(TestPath, "Smoke: test?").EndsWith("Smoke_ test_ 2.sequence"), "New projects should not overwrite an existing file");
    string? KeptIn = Environment.GetEnvironmentVariable("SEQUENCE_PROJECTS_FOLDER");
    Environment.SetEnvironmentVariable("SEQUENCE_PROJECTS_FOLDER", null);
    string Usual = ProjectLibrary.DefaultFolder;
    Sequence.App.Engine.EngineSettings.Current.ProjectsFolder = TestPath;
    Check(ProjectLibrary.DefaultFolder == TestPath, "New projects should go in the folder that was chosen");
    Sequence.App.Engine.EngineSettings.Current.ProjectsFolder = Path.Combine(TestPath, "Unplugged");
    Check(ProjectLibrary.DefaultFolder == Usual, "New projects should go in the usual folder when the chosen one is gone");
    Sequence.App.Engine.EngineSettings.Current.ProjectsFolder = "";
    Environment.SetEnvironmentVariable("SEQUENCE_PROJECTS_FOLDER", KeptIn);
    Check(await Recovery.SaveRecoveryAsync(Project), "Changed projects should create a recovery copy");
    Check(!await Recovery.SaveRecoveryAsync(Project), "Unchanged projects should not rewrite the recovery copy");
    Check(Recovery.AutosaveTime(ProjectPath) is not null, "The library should see an autosave newer than the project file");
    ProjectState Recovered = await Recovery.OpenPathAsync(ProjectPath, true);
    Check(Recovery.IsDirty(Recovered), "A restored autosave should count as unsaved until it is saved");
    Check(Recovered.Markers.Count == 1 && Recovered.RangeIn == 0.5 && Recovered.RangeOut == 3.5, "Recovery should preserve markers and the selected range");
    TimelineClip RecoveredText = Recovered.AllClips.First(Clip => Clip.Kind == MediaKind.Text);
    Check(RecoveredText.TextBold && RecoveredText.TextItalic && RecoveredText.TextBackground && RecoveredText.TextAlignment == TextAlignmentMode.Left,
        "Recovery should preserve text styling");
    Check(Recovered.AllClips.Any(Clip => Clip.CrossfadeSeconds == 0.5), "Recovery should preserve cross-track fades");
    Check(Recovered.AllClips.Any(Clip => Clip.Compressor && Clip.Limiter && Clip.HighPassHz == 80), "Recovery should preserve audio effects");
    Recovery.DiscardRecovery();
    Check(Recovery.AutosaveTime(ProjectPath) is null, "Discarding should remove the autosave");

    IReadOnlyList<string> Arguments = FfmpegExportService.BuildArguments(Project, OutputPath, FfmpegExportService.Presets[3]);
    Check(Arguments.Count(Argument => Argument == "-i") == 2 && Arguments.Contains("pipe:0"), "The export should read rendered frames from the engine and the mixed sound");
    Check(Arguments.Any(Argument => Argument.Contains("apad=whole_dur=4,", StringComparison.Ordinal)), "Audio padding should stop at the project length or FFmpeg can spin forever");
    Project.EncoderPreference = "CPU (libx264)";
    IReadOnlyList<string> CpuArguments = FfmpegExportService.BuildArguments(Project, OutputPath, FfmpegExportService.Presets[4]);
    Check(CpuArguments.Contains("libx264") && CpuArguments.Contains("ultrafast"), "The fastest CPU fallback should use libx264 ultrafast");
    Project.EncoderPreference = "Auto";

    FfmpegExportService Exporter = new();
    Stopwatch ExportTime = Stopwatch.StartNew();
    EngineChecks.Step("Main export");
    await Exporter.ExportAsync(Project, OutputPath, FfmpegExportService.Presets[3], new Progress<double>(), CancellationToken.None);
    ExportTime.Stop();

    MediaAsset Output = await Probe(OutputPath, MediaKind.Video);
    Check(Output.Width == 360 && Output.Height == 640 && Output.HasAudio, "Export should match the canvas and carry audio");
    Check(Math.Abs(Output.Duration - 4) < 0.15, $"Export should last 4 seconds, got {Output.Duration:0.00}");
    EngineChecks.Step("Project checks");
    await ProjectChecks.RunAsync(TestPath, First, Music);
    Stopwatch EngineTime = Stopwatch.StartNew();
    EngineChecks.Step("Engine checks");
    await EngineChecks.RunAsync(FfmpegPath, TestPath);
    Console.WriteLine($"Engine checks passed in {EngineTime.Elapsed.TotalSeconds:0.0}s");
    EngineChecks.Step("Look checks");
    await LookChecks.RunAsync(FfmpegPath, TestPath);
    await SpeechChecks.RunAsync(FfmpegPath, TestPath);
    EngineChecks.Step("Text checks");
    await TextChecks.RunAsync(TestPath);
    EngineChecks.Step("Delivery checks");
    await DeliveryChecks.RunAsync(FfmpegPath, TestPath);
    EngineChecks.Step("Audio checks");
    await AudioChecks.RunAsync(FfmpegPath, TestPath);
    Console.WriteLine($"Smoke test passed: {new FileInfo(OutputPath).Length:N0} bytes, {Output.Width}x{Output.Height}, {Output.Duration:0.00}s, smart copy {SmartExportTime.Elapsed.TotalSeconds:0.00}s, {Exporter.ActiveEncoderName} {ExportTime.Elapsed.TotalSeconds:0.00}s");
}
catch (Exception Error)
{
    Console.Error.WriteLine(Error);
    throw;
}
finally
{
    Directory.Delete(TestPath, true);
}

static TimelineClip Clip(MediaAsset Asset, MediaKind Kind, double Start, double Length, Action<TimelineClip> Configure)
{
    TimelineClip Result = new() { Asset = Asset, AssetId = Asset.Id, FilePath = Asset.FilePath, Name = Asset.Name, Kind = Kind, Start = Start, OutPoint = Length };
    Configure(Result);
    return Result;
}

static async Task<MediaAsset> Probe(string FilePath, MediaKind Kind)
{
    MediaAsset Asset = new() { FilePath = FilePath, Name = Path.GetFileName(FilePath), Kind = Kind };
    await MediaImportService.ProbeAsync(Asset);
    return Asset;
}

static void Check(bool Condition, string Message)
{
    if (!Condition)
    {
        throw new InvalidOperationException(Message);
    }
}

static async Task Run(string FfmpegPath, params string[] Arguments)
{
    ProcessStartInfo StartInfo = new(FfmpegPath) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
    foreach (string Argument in Arguments)
    {
        StartInfo.ArgumentList.Add(Argument);
    }

    using Process Process = Process.Start(StartInfo)!;
    string Error = await Process.StandardError.ReadToEndAsync();
    await Process.WaitForExitAsync();
    if (Process.ExitCode != 0)
    {
        throw new InvalidOperationException(Error);
    }
}

sealed class SmokeCommand : IEditorCommand
{
    public string Id => "smoke.command";
    public string DisplayName => "Smoke command";
    public string Category => "Tests";
    public Task ExecuteAsync(IReadOnlyDictionary<string, string> Context, CancellationToken CancellationToken) => Task.CompletedTask;
}
