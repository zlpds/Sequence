using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Sequence.App;
using Sequence.App.Models;
using Sequence.App.Engine;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.Bench;

public static class Program
{
    private const double ClipSeconds = 60;
    private const double Tolerance = 1.1;
    private const double FrameMs = 1000 / 60.0;
    private const int Repeats = 3;
    private const int TimelineClips = 600;

    [STAThread]
    public static int Main(string[] Arguments)
    {
        Environment.SetEnvironmentVariable("SEQUENCE_DATA_FOLDER", Path.Combine(Path.GetTempPath(), "SequenceBench", "Data"));
        Environment.SetEnvironmentVariable("SEQUENCE_PROJECTS_FOLDER", Path.Combine(Path.GetTempPath(), "SequenceBench", "Projects"));
        Sequence.App.Engine.AudioPlayer.Silent = true;
        string Output = Value(Arguments, "--out") ?? "bench-results.json";
        string? Baseline = Value(Arguments, "--baseline");
        string Fixture = MakeFixture(Value(Arguments, "--ffmpeg") ?? "ffmpeg");

        Sequence.App.App Application = new();
        Application.InitializeComponent();
        MainWindow Window = new() { Width = 1600, Height = 960, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10_000, Top = 0, ShowInTaskbar = false };
        Window.Show();
        BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        ((DispatcherTimer)typeof(MainWindow).GetField("AutosaveTimer", Private)!.GetValue(Window)!).Stop();
        PlaybackEngine Engine = (PlaybackEngine)typeof(MainWindow).GetField("Engine", Private)!.GetValue(Window)!;
        Func<double> Shown = () => Engine.ShownSeconds;

        Window.ShowEditor();
        IReadOnlyList<MediaAsset> Assets = MediaImportService.CreateAssets([Fixture]);
        Wait(Window.Editor.ImportAsync(Assets));
        for (int Copy = 0; Copy < 3; Copy++)
        {
            Window.Editor.AppendAsset(Assets[0]);
        }

        Dictionary<string, double> Results = [];
        string Player = Engine.HasVideo ? "Compositor" : "None";
        Pump(2000);
        Console.WriteLine($"gpu {Gpu.AdapterName}");
        switch (Value(Arguments, "--only"))
        {
            case "transitions":
                (double Stall, double Freeze) = Transitions(Window, Engine, Value(Arguments, "--ffmpeg") ?? "ffmpeg", Assets[0]);
                Console.WriteLine($"transitionsLongestStallMs {Stall:F2}\ntransitionsLongestFreezeMs {Freeze:F2}");
                break;
            case "idle":
                Pump(3000);
                for (int Sample = 0; Sample < 3; Sample++)
                {
                    TimeSpan Before = Process.GetCurrentProcess().TotalProcessorTime;
                    Stopwatch Wall = Stopwatch.StartNew();
                    Pump(10_000);
                    Console.WriteLine($"idleCpuPercent {(Process.GetCurrentProcess().TotalProcessorTime - Before).TotalMilliseconds / Wall.Elapsed.TotalMilliseconds * 100:F2}");
                }

                break;
            case "edit":
                ScrollStep(Window, Assets[0]);
                Console.WriteLine($"editActionMs {EditAction(Window):F2}");
                (double Scroll, double Zoom) = LargeTimeline(Window, Assets[0]);
                Console.WriteLine($"scroll10kStepMs {Scroll:F2}\nzoom10kStepMs {Zoom:F2}");
                break;
            case "export":
                typeof(MainWindow).GetField("CloseConfirmed", Private)!.SetValue(Window, true);
                Window.Close();
                (double Cuts, double Layers, double Hardware) = ExportTimes(Assets[0]);
                Console.WriteLine($"exportCutsSeconds {Cuts:F2}\nexportLayersSeconds {Layers:F2}\nexportHardwareSeconds {Hardware:F2} ({HardwareEncoder})\nexportSmartSeconds {SmartExportTime(Assets[0]):F2}\nlookFrameMs {LookFrame():F2}\nmixMinuteMs {MixMinute(Assets[0]):F2}");
                Application.Shutdown();
                return 0;
        }

        if (Value(Arguments, "--only") is not null)
        {
            typeof(MainWindow).GetField("CloseConfirmed", Private)!.SetValue(Window, true);
            Window.Close();
            Application.Shutdown();
            return 0;
        }

        foreach (double Cut in new[] { ClipSeconds, ClipSeconds * 2 })
        {
            List<(double Start, double Error, double Freeze)> Runs = [];
            for (int Run = 0; Run < Repeats; Run++)
            {
                List<(double Wall, double Playhead, double Shown)> Samples = Play(Window, Engine, Shown, Cut - 2, 4500);
                Runs.Add((
                    Samples.First(Sample => Sample.Playhead > Cut - 2 + 0.001).Wall,
                    Samples.Where(Sample => Sample.Playhead >= Cut + 0.05 && Sample.Playhead < Cut + 0.5).Max(Sample => Math.Abs(Sample.Shown - Expected(Sample.Playhead)) * 1000),
                    LongestFreeze(Samples.Where(Sample => Sample.Wall > 300).ToList())));
            }

            string Name = $"cut{Cut:0}";
            Results[$"{Name}StartMs"] = Median(Runs.Select(Run => Run.Start));
            Results[$"{Name}PictureErrorMs"] = Median(Runs.Select(Run => Run.Error));
            Results[$"{Name}LongestFreezeMs"] = Median(Runs.Select(Run => Run.Freeze));
        }

        (Results["transitionsLongestStallMs"], Results["transitionsLongestFreezeMs"]) = Transitions(Window, Engine, Value(Arguments, "--ffmpeg") ?? "ffmpeg", Assets[0]);
        Results["importPlaybackLongestFreezeMs"] = ImportWhilePlaying(Window, Engine, Shown, Value(Arguments, "--ffmpeg") ?? "ffmpeg");
        (Results["play4kLongestFreezeMs"], Results["play4kReadbacks"]) = Play4k(Window, Engine, Shown, Value(Arguments, "--ffmpeg") ?? "ffmpeg");

        if (Engine.HasVideo)
        {
            foreach ((string Name, double From, double Step) in new[] { ("Forward", ClipSeconds + 10, 0.04), ("Backward", ClipSeconds + 11, -0.04) })
            {
                List<(double Missed, double SettleMs)> Runs = Enumerable.Range(0, Repeats).Select(_ => Scrub(Window, Engine, From, Step)).ToList();
                Results[$"scrub{Name}MissedFrames"] = Median(Runs.Select(Run => Run.Missed));
                Results[$"scrub{Name}SettleMs"] = Median(Runs.Select(Run => Run.SettleMs));
            }
        }

        Results["scrollStepMs"] = ScrollStep(Window, Assets[0]);
        Results["dragStepMs"] = DragStep(Window);
        Results["editActionMs"] = EditAction(Window);
        (Results["scroll10kStepMs"], Results["zoom10kStepMs"]) = LargeTimeline(Window, Assets[0]);
        Results["idleCpuPercent"] = IdleCpu();
        typeof(MainWindow).GetField("CloseConfirmed", Private)!.SetValue(Window, true);
        Window.Close();
        (Results["exportCutsSeconds"], Results["exportLayersSeconds"], Results["exportHardwareSeconds"]) = ExportTimes(Assets[0]);
        Results["exportSmartSeconds"] = SmartExportTime(Assets[0]);
        Results["lookFrameMs"] = LookFrame();
        Results["mixMinuteMs"] = MixMinute(Assets[0]);
        Application.Shutdown();

        File.WriteAllText(Output, JsonSerializer.Serialize(new { Player, Gpu = Sequence.App.Engine.Gpu.IsHardware ? "Hardware" : "WARP", Machine = Environment.MachineName, Cores = Environment.ProcessorCount, Date = DateTime.Now, Results }, new JsonSerializerOptions { WriteIndented = true }));
        foreach ((string Key, double Value) in Results)
        {
            Console.WriteLine($"{Key,-28} {Value,10:F2}");
        }

        return Baseline is null ? 0 : Compare(Results, Baseline);
    }

    private static double Median(IEnumerable<double> Values) => Values.Order().ElementAt(Repeats / 2);

    private static double Expected(double Playhead) => Playhead - Math.Floor(Playhead / ClipSeconds) * ClipSeconds;

    private static List<(double Wall, double Playhead, double Shown)> Play(MainWindow Window, PlaybackEngine Engine, Func<double> Shown, double From, int Milliseconds)
    {
        Window.Editor.PlayheadSeconds = From;
        Pump(1500);
        List<(double, double, double)> Samples = [];
        Stopwatch Wall = Stopwatch.StartNew();
        EventHandler Record = (_, _) => Samples.Add((Wall.Elapsed.TotalMilliseconds, Window.Editor.PlayheadSeconds, Shown()));
        Engine.Play();
        CompositionTarget.Rendering += Record;
        Pump(Milliseconds);
        CompositionTarget.Rendering -= Record;
        Engine.Pause();
        return Samples;
    }

    private static (double Stall, double Freeze) Transitions(MainWindow Window, PlaybackEngine Engine, string Ffmpeg, MediaAsset First)
    {
        string Folder = Path.Combine(Path.GetTempPath(), "SequenceBench");
        string SecondPath = Path.Combine(Folder, "fixture-b-1080p30.mp4");
        string StillPath = Path.Combine(Folder, "fixture-still-4000.jpg");
        if (!File.Exists(SecondPath))
        {
            Encode(Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=30:duration=20", "-f", "lavfi", "-i", "sine=frequency=550:duration=20",
                "-vf", "hue=h=120", "-c:v", "libx264", "-preset", "veryfast", "-g", "60", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", SecondPath]);
        }

        if (!File.Exists(StillPath))
        {
            Encode(Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "mandelbrot=size=4000x3000", "-frames:v", "1", "-q:v", "3", StillPath]);
        }

        IReadOnlyList<MediaAsset> Added = MediaImportService.CreateAssets([SecondPath, StillPath]);
        Wait(Task.WhenAll(Added.Select(MediaImportService.ProbeAsync)));
        MediaAsset Second = Added[0];
        MediaAsset Still = Added[1];
        ProjectState Saved = Window.Editor.Project;
        ProjectState Mixed = new() { CanvasWidth = 1920, CanvasHeight = 1080, FramesPerSecond = 30, PreviewQuality = "Full" };
        Mixed.Assets.Add(First);
        Mixed.Assets.Add(Second);
        Mixed.Assets.Add(Still);
        TimelineClip Piece(MediaAsset Asset, MediaKind Kind, double Start, double In, double Length) =>
            new() { Asset = Asset, AssetId = Asset.Id, FilePath = Asset.FilePath, Name = Asset.Name, Kind = Kind, Start = Start, InPoint = In, OutPoint = In + Length };
        Track Pictures = Mixed.Tracks[0];
        Track Sound = Mixed.Tracks[1];
        Pictures.Clips.Add(Piece(First, MediaKind.Video, 0, 5, 3));
        Pictures.Clips.Add(Piece(Second, MediaKind.Video, 3, 2, 3));
        Pictures.Clips[1].Transition = TransitionKind.Dissolve;
        Pictures.Clips[1].TransitionSeconds = 1;
        Pictures.Clips.Add(Piece(Still, MediaKind.Image, 6, 0, 3));
        TimelineClip Slid = Piece(First, MediaKind.Video, 9, 20, 3);
        Slid.Transition = TransitionKind.SlideLeft;
        Slid.TransitionSeconds = 0.5;
        Pictures.Clips.Add(Slid);
        TimelineClip Graded = Piece(Second, MediaKind.Video, 12, 9, 3);
        foreach (string Kind in new[] { "Color", "Blur", "Glow" })
        {
            Graded.Effects.Add(new ClipEffect { Kind = Kind });
        }

        Graded.Masks.Add(new ClipMask { Points = ClipMask.Ellipse(0.5, 0.5, 0.35, 0.35), Feather = 30 });
        Pictures.Clips.Add(Graded);
        Pictures.Clips.Add(Piece(First, MediaKind.Video, 15, 40, 3));
        Track Titles = new() { Name = "V2", Kind = TrackKind.Video };
        Mixed.Tracks.Insert(0, Titles);
        Titles.Clips.Add(new TimelineClip { Kind = MediaKind.Text, Text = "Every cut should be smooth", Start = 4, OutPoint = 4, FontSize = 90, TextReveal = TextReveal.Typewriter, TextRevealSeconds = 1.5 });
        Titles.Clips.Add(new TimelineClip { Kind = MediaKind.Shape, Start = 10, OutPoint = 3, Shape = new ShapeStyle { Width = 600, Height = 300, Fill = "#FF5A5F" } });
        Titles.Clips.Add(new TimelineClip { Kind = MediaKind.Text, Text = "Second title", Start = 14, OutPoint = 3, FontSize = 70, TextShadow = true });
        foreach ((MediaAsset Asset, double Start, double In) in new[] { (First, 0.0, 5.0), (Second, 3.0, 2.0), (First, 9.0, 20.0), (Second, 12.0, 9.0), (First, 15.0, 40.0) })
        {
            Sound.Clips.Add(Piece(Asset, MediaKind.Audio, Start, In, 3));
        }

        Window.Editor.LoadProject(Mixed);
        Window.Editor.PlayheadSeconds = 0;
        Pump(2000);
        List<(double Wall, double Playhead, long Presented)> Samples = [];
        Stopwatch Wall = Stopwatch.StartNew();
        EventHandler Record = (_, _) => Samples.Add((Wall.Elapsed.TotalMilliseconds, Window.Editor.PlayheadSeconds, Engine.PresentedFrames));
        Engine.SlowTicks.Clear();
        Engine.Misses.Clear();
        Engine.GpuTimes.Clear();
        Dictionary<DispatcherOperation, long> Running = [];
        List<(double Milliseconds, double Playhead, string Name)> Busy = [];
        FieldInfo? MethodField = typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic);
        DispatcherHookEventHandler Started = (_, Event) => Running[Event.Operation] = Stopwatch.GetTimestamp();
        DispatcherHookEventHandler Completed = (_, Event) =>
        {
            if (Running.Remove(Event.Operation, out long Begun) && Stopwatch.GetElapsedTime(Begun).TotalMilliseconds is double Spent && Spent > 8)
            {
                Delegate? Method = MethodField?.GetValue(Event.Operation) as Delegate;
                Busy.Add((Spent, Window.Editor.PlayheadSeconds, $"{Event.Operation.Priority} {Method?.Method.DeclaringType?.Name}.{Method?.Method.Name}"));
            }
        };
        TimeSpan PausedBefore = GC.GetTotalPauseDuration();
        int[] CollectionsBefore = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        long AllocatedBefore = GC.GetTotalAllocatedBytes();
        Window.Dispatcher.Hooks.OperationStarted += Started;
        Window.Dispatcher.Hooks.OperationCompleted += Completed;
        Engine.Play();
        CompositionTarget.Rendering += Record;
        Pump(18_500);
        CompositionTarget.Rendering -= Record;
        Window.Dispatcher.Hooks.OperationStarted -= Started;
        Console.WriteLine($"  gc during playback: {(GC.GetTotalPauseDuration() - PausedBefore).TotalMilliseconds:F1} ms paused, collections {GC.CollectionCount(0) - CollectionsBefore[0]}/{GC.CollectionCount(1) - CollectionsBefore[1]}/{GC.CollectionCount(2) - CollectionsBefore[2]}, {(GC.GetTotalAllocatedBytes() - AllocatedBefore) / 1048576.0:F0} MB allocated");
        foreach (GCKind Kind in new[] { GCKind.FullBlocking, GCKind.Background, GCKind.Ephemeral })
        {
            GCMemoryInfo Info = GC.GetGCMemoryInfo(Kind);
            Console.WriteLine($"  last {Kind} gc: index {Info.Index}, generation {Info.Generation}, pause {string.Join("+", Info.PauseDurations.ToArray().Select(Pause => Pause.TotalMilliseconds.ToString("F1")))} ms, heap {Info.HeapSizeBytes / 1048576} MB");
        }
        Window.Dispatcher.Hooks.OperationCompleted -= Completed;
        foreach (IGrouping<string, (double Milliseconds, double Playhead, string Name)> Group in Busy.GroupBy(Item => Item.Name).OrderByDescending(Group => Group.Max(Item => Item.Milliseconds)))
        {
            Console.WriteLine($"  slow operation {Group.Key}: {Group.Count()} times, worst {Group.Max(Item => Item.Milliseconds):F1} ms at {Group.MaxBy(Item => Item.Milliseconds).Playhead:F2} s");
        }
        Engine.Pause();
        Window.Editor.LoadProject(Saved);
        Pump(500);

        List<(double Gap, double At)> Gaps = [];
        double Freeze = 0;
        double FreezeAt = 0;
        int Since = 0;
        for (int Index = 1; Index < Samples.Count; Index++)
        {
            Gaps.Add((Samples[Index].Wall - Samples[Index - 1].Wall, Samples[Index].Playhead));
            if (Samples[Index].Presented != Samples[Since].Presented)
            {
                if (Samples[Index].Playhead > 0.3 && Samples[Index].Playhead < 17.8 && Samples[Index].Wall - Samples[Since].Wall > Freeze)
                {
                    Freeze = Samples[Index].Wall - Samples[Since].Wall;
                    FreezeAt = Samples[Since].Playhead;
                }

                Since = Index;
            }
        }

        if (Samples.Count > 0 && Samples[^1].Wall - Samples[Since].Wall > Freeze && Samples[Since].Playhead < 17.8)
        {
            Freeze = Samples[^1].Wall - Samples[Since].Wall;
            FreezeAt = Samples[Since].Playhead;
        }

        Console.WriteLine($"  longest freeze {Freeze:F1} ms from {FreezeAt:F2} s");
        Console.WriteLine($"  refreshes: {Gaps.Count}, skipped (gap over 24 ms): {Gaps.Count(Gap => Gap.Gap > 24)}");
        if (Engine.GpuTimes.Count > 0)
        {
            Console.WriteLine($"  gpu per frame: median {Engine.GpuTimes.Order().ElementAt(Engine.GpuTimes.Count / 2):F2} ms, 95th {Engine.GpuTimes.Order().ElementAt(Engine.GpuTimes.Count * 95 / 100):F2} ms, max {Engine.GpuTimes.Max():F2} ms");
        }

        foreach (IGrouping<string, (double Playhead, string Reason)> Group in Engine.Misses.GroupBy(Miss => Miss.Reason.Split(' ')[0]))
        {
            Console.WriteLine($"  {Group.Key}: {Group.Count()} times, {string.Join("; ", Group.Take(12).Select(Miss => $"{Miss.Playhead:F2} {Miss.Reason}"))}");
        }

        foreach ((double Gap, double At) in Gaps.Where(Gap => Gap.At > 0.3).OrderByDescending(Gap => Gap.Gap).Take(8))
        {
            Console.WriteLine($"  stall {Gap,6:F1} ms at {At:F2} s");
        }

        foreach (PlaybackEngine.SlowTick Slow in Engine.SlowTicks.OrderByDescending(Tick => Tick.Total).Take(10))
        {
            Console.WriteLine($"  slow tick {Slow.Total,6:F1} ms at {Slow.Playhead:F2} s: poll {Slow.Poll:F1} (lock {Slow.Lock:F1}), plan {Slow.Plan:F1} (want {Slow.Want:F1}), gc {Slow.Collections}, compose {Slow.Compose:F1} (fetch {Slow.Fetch:F1}), audio {Slow.Audio:F1}");
        }

        return (Gaps.Where(Gap => Gap.At > 0.3).Select(Gap => Gap.Gap).DefaultIfEmpty(0).Max(), Freeze);
    }

    private static double ImportWhilePlaying(MainWindow Window, PlaybackEngine Engine, Func<double> Shown, string Ffmpeg)
    {
        string Folder = Path.Combine(Path.GetTempPath(), "SequenceBench", $"import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Folder);
        string Source = Path.Combine(Folder, "source.mp4");
        Encode(Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30:duration=10", "-f", "lavfi", "-i", "sine=frequency=330:duration=10",
            "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", Source]);
        List<string> Copies = Enumerable.Range(0, 50).Select(Index => Path.Combine(Folder, $"clip{Index:00}.mp4")).ToList();
        foreach (string Copy in Copies)
        {
            File.Copy(Source, Copy);
        }

        IReadOnlyList<MediaAsset> Assets = MediaImportService.CreateAssets(Copies);
        Task Import = Window.Editor.ImportAsync(Assets);
        List<(double Wall, double Playhead, double Shown)> Samples = Play(Window, Engine, Shown, ClipSeconds + 5, 4500);
        Wait(Import);
        foreach (MediaAsset Asset in Assets)
        {
            Window.Editor.Project.Assets.Remove(Asset);
        }

        Pump(500);
        foreach (string Leftover in Copies.SelectMany(Copy => new[] { MediaImportService.ThumbnailFor(Copy), MediaImportService.CachePathFor(Copy, MediaImportService.AudioFolder, ".m4a"), Copy }).Append(Source))
        {
            try
            {
                File.Delete(Leftover);
            }
            catch (IOException)
            {
            }
        }
        return LongestFreeze(Samples.Where(Sample => Sample.Wall > 300).ToList());
    }

    private static (double Freeze, double Readbacks) Play4k(MainWindow Window, PlaybackEngine Engine, Func<double> Shown, string Ffmpeg)
    {
        string FilePath = Path.Combine(Path.GetTempPath(), "SequenceBench", "fixture-2160p30.mp4");
        if (!File.Exists(FilePath))
        {
            Encode(Ffmpeg, ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=3840x2160:rate=30:duration=10", "-c:v", "libx264", "-preset", "ultrafast", "-g", "60", "-pix_fmt", "yuv420p", FilePath]);
        }

        ProjectState Saved = Window.Editor.Project;
        ProjectState Uhd = new() { CanvasWidth = 3840, CanvasHeight = 2160, FramesPerSecond = 30, PreviewQuality = "Full" };
        MediaAsset Asset = MediaImportService.CreateAssets([FilePath])[0];
        Wait(MediaImportService.ProbeAsync(Asset));
        Uhd.Assets.Add(Asset);
        Uhd.Tracks[0].Clips.Add(new TimelineClip { Asset = Asset, AssetId = Asset.Id, FilePath = FilePath, Kind = MediaKind.Video, OutPoint = Asset.Duration });
        Window.Editor.LoadProject(Uhd);
        long Readbacks = Sequence.App.Engine.Gpu.Readbacks;
        List<(double Wall, double Playhead, double Shown)> Samples = Play(Window, Engine, Shown, 1, 4000);
        double Copies = Sequence.App.Engine.Gpu.Readbacks - Readbacks;
        Window.Editor.LoadProject(Saved);
        return (LongestFreeze(Samples.Where(Sample => Sample.Wall > 300).ToList()), Copies);
    }

    private static void Encode(string Ffmpeg, IEnumerable<string> Arguments)
    {
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string Argument in Arguments)
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Encoder = Process.Start(Start)!;
        string Errors = Encoder.StandardError.ReadToEnd();
        Encoder.WaitForExit();
        if (Encoder.ExitCode != 0)
        {
            throw new InvalidOperationException(Errors);
        }
    }

    private static double LongestFreeze(List<(double Wall, double Playhead, double Shown)> Samples)
    {
        double Longest = 0;
        int Start = 0;
        for (int Index = 1; Index < Samples.Count; Index++)
        {
            if (Samples[Index].Shown != Samples[Start].Shown)
            {
                Start = Index;
            }

            Longest = Math.Max(Longest, Samples[Index].Wall - Samples[Start].Wall);
        }

        return Longest;
    }

    private static (double Missed, double SettleMs) Scrub(MainWindow Window, PlaybackEngine Engine, double From, double Step)
    {
        const int Steps = 26;
        Window.Editor.PlayheadSeconds = From;
        Pump(1500);
        List<double> Frames = [];
        Stopwatch Wall = Stopwatch.StartNew();
        Action Changed = () => Frames.Add(Wall.Elapsed.TotalMilliseconds);
        Engine.FramePresented += Changed;

        for (int Index = 1; Index <= Steps; Index++)
        {
            Window.Editor.PlayheadSeconds = From + Index * Step;
            Pump(40);
        }

        double Released = Wall.Elapsed.TotalMilliseconds;
        int During = Frames.Count;
        Pump(2000);
        Engine.FramePresented -= Changed;

        return (Math.Max(0, Steps - During), Math.Max(0, Frames.DefaultIfEmpty(Released).Max() - Released));
    }

    private static double ScrollStep(MainWindow Window, MediaAsset Asset)
    {
        while (Window.Editor.Project.AllClips.Count() < TimelineClips)
        {
            Window.Editor.AppendAsset(Asset);
        }

        Pump(1000);
        List<double> Steps = [];
        for (int Index = 1; Index <= 200; Index++)
        {
            Stopwatch Step = Stopwatch.StartNew();
            Window.Timeline.TrackScroll.ScrollToHorizontalOffset(Index * 150);
            Window.UpdateLayout();
            Steps.Add(Step.Elapsed.TotalMilliseconds);
        }

        return Steps.Average();
    }

    private static double EditAction(MainWindow Window)
    {
        MainViewModel Editor = Window.Editor;
        List<double> Steps = [];
        for (int Index = 0; Index < 40; Index++)
        {
            TimelineClip Target = Editor.Project.Tracks[0].Clips[Index * 7 % Editor.Project.Tracks[0].Clips.Count];
            Editor.SelectedClip = Target;
            Editor.PlayheadSeconds = Target.Start + Target.Duration / 2;
            Window.UpdateLayout();
            foreach (Action Edit in new Action[] { () => Editor.Split(), () => Editor.DeleteSelected(true), Editor.DuplicateSelected })
            {
                Stopwatch Step = Stopwatch.StartNew();
                Edit();
                Window.UpdateLayout();
                Steps.Add(Step.Elapsed.TotalMilliseconds);
                Step.Restart();
                Editor.Undo();
                Window.UpdateLayout();
                Steps.Add(Step.Elapsed.TotalMilliseconds);
            }
        }

        List<double> Edits = Steps.Where((_, Index) => Index % 2 == 0).Order().ToList();
        List<double> Undos = Steps.Where((_, Index) => Index % 2 == 1).Order().ToList();
        Console.WriteLine($"  edits median {Edits[Edits.Count / 2]:F1} ms, 95th {Edits[Edits.Count * 95 / 100]:F1}; undos median {Undos[Undos.Count / 2]:F1} ms, 95th {Undos[Undos.Count * 95 / 100]:F1}");
        return Steps.Order().ElementAt(Steps.Count * 95 / 100);
    }

    private static double MixMinute(MediaAsset Source)
    {
        ProjectState Project = new();
        Project.Tracks.Clear();
        for (int Lane = 0; Lane < 4; Lane++)
        {
            Track Sound = new() { Name = $"A{Lane + 1}", Kind = TrackKind.Audio };
            for (double Start = 0; Start < 60; Start += 10)
            {
                Sound.Clips.Add(new TimelineClip { Asset = Source, AssetId = Source.Id, FilePath = Source.FilePath, Kind = MediaKind.Audio, Start = Start, InPoint = Lane, OutPoint = Lane + 10 });
            }

            Project.Tracks.Add(Sound);
        }

        string Output = Path.Combine(Path.GetTempPath(), "SequenceBench", "mix.wav");
        Wait(Sequence.App.Engine.AudioMixer.RenderFileAsync(Project, Output, CancellationToken.None));
        Stopwatch Clock = Stopwatch.StartNew();
        Wait(Sequence.App.Engine.AudioMixer.RenderFileAsync(Project, Output, CancellationToken.None));
        return Clock.Elapsed.TotalMilliseconds;
    }

    private static double LookFrame()
    {
        ProjectState Project = new() { CanvasWidth = 1920, CanvasHeight = 1080, FramesPerSecond = 30 };
        TimelineClip Card = new() { Kind = MediaKind.Shape, OutPoint = 10, Shape = new ShapeStyle { Width = 1920, Height = 1080, Fill = "#4DD6FF" } };
        foreach (string Kind in new[] { "Color", "Blur", "Glow", "Sharpen", "Grain", "Vignette" })
        {
            Card.Effects.Add(new ClipEffect { Kind = Kind });
        }

        Card.Masks.Add(new ClipMask { Points = ClipMask.Ellipse(0.5, 0.5, 0.4, 0.4), Feather = 40 });
        TimelineClip Over = new() { Kind = MediaKind.Shape, OutPoint = 10, Blend = BlendMode.Screen, Shape = new ShapeStyle { Width = 900, Height = 500, Fill = "#FF5A5F" } };
        Over.Effects.Add(new ClipEffect { Kind = "Blur" });
        Project.Tracks[0].Clips.Add(Card);
        Project.Tracks.Insert(0, new Track { Name = "V2", Kind = TrackKind.Video });
        Project.Tracks[0].Clips.Add(Over);
        using OffscreenRenderer Renderer = new(Project, new Dictionary<TimelineClip, GpuFrame?>());
        Renderer.RenderOne(0);
        Stopwatch Timer = Stopwatch.StartNew();
        for (int Frame = 1; Frame <= 60; Frame++)
        {
            Renderer.RenderOne(Frame / 30.0);
        }

        return Timer.Elapsed.TotalMilliseconds / 60;
    }

    private static (double Scroll, double Zoom) LargeTimeline(MainWindow Window, MediaAsset Asset)
    {
        ProjectState Saved = Window.Editor.Project;
        ProjectState Large = new();
        Large.Tracks.Clear();
        Large.Assets.Add(Asset);
        for (int Lane = 0; Lane < 20; Lane++)
        {
            TrackKind Kind = Lane < 10 ? TrackKind.Video : TrackKind.Audio;
            Track Track = new() { Name = $"{(Kind == TrackKind.Video ? "V" : "A")}{Lane % 10 + 1}", Kind = Kind };
            for (int Index = 0; Index < 500; Index++)
            {
                Track.Clips.Add(new TimelineClip { Asset = Asset, AssetId = Asset.Id, FilePath = Asset.FilePath, Name = Asset.Name, Kind = Kind == TrackKind.Video ? MediaKind.Video : MediaKind.Audio, Start = Index * 2, InPoint = Index % 50, OutPoint = Index % 50 + 2 });
            }

            Large.Tracks.Add(Track);
        }

        Window.Editor.LoadProject(Large);
        Window.Editor.PixelsPerSecond = 40;
        Pump(1500);
        List<double> Scrolls = [];
        for (int Index = 1; Index <= 200; Index++)
        {
            Stopwatch Step = Stopwatch.StartNew();
            Window.Timeline.TrackScroll.ScrollToHorizontalOffset(Index * 150);
            Window.UpdateLayout();
            Scrolls.Add(Step.Elapsed.TotalMilliseconds);
        }

        List<double> Zooms = [];
        for (int Index = 1; Index <= 60; Index++)
        {
            Stopwatch Step = Stopwatch.StartNew();
            Window.Timeline.ZoomBy(Index % 2 == 0 ? 1.25 : 0.8);
            Window.UpdateLayout();
            Zooms.Add(Step.Elapsed.TotalMilliseconds);
        }

        Window.Editor.LoadProject(Saved);
        Pump(500);
        return (Scrolls.Average(), Zooms.Average());
    }

    private static double DragStep(MainWindow Window)
    {
        List<TimelineClip> Clips = Window.Editor.Project.Tracks.First(Track => Track.Kind == TrackKind.Video).Clips.ToList();
        TimelineClip Clip = Clips[Clips.Count / 2];
        TimelineClip[] Moving = [Clip, .. Window.Editor.Partners(Clip)];
        double[] Starts = Moving.Select(Item => Item.Start).ToArray();
        List<double> Steps = [];
        for (int Index = 1; Index <= 200; Index++)
        {
            Stopwatch Step = Stopwatch.StartNew();
            double Delta = Window.Editor.Snap(Starts[0] + Index * 0.01, Moving) - Starts[0];
            for (int Item = 0; Item < Moving.Length; Item++)
            {
                Moving[Item].Start = Starts[Item] + Delta;
            }

            Window.Editor.NotifyTimelineChanged();
            Window.UpdateLayout();
            Steps.Add(Step.Elapsed.TotalMilliseconds);
        }

        for (int Item = 0; Item < Moving.Length; Item++)
        {
            Moving[Item].Start = Starts[Item];
        }

        Window.Editor.NotifyTimelineChanged();
        return Steps.Average();
    }

    private static string HardwareEncoder = "";

    private static (double Cuts, double Layers, double Hardware) ExportTimes(MediaAsset Source)
    {
        ProjectState Cuts = new() { CanvasWidth = 1920, CanvasHeight = 1080, FramesPerSecond = 30, EncoderPreference = "CPU (libx264)" };
        Cuts.Assets.Add(Source);
        for (int Index = 0; Index < 4; Index++)
        {
            Cuts.Tracks[0].Clips.Add(new TimelineClip { Asset = Source, AssetId = Source.Id, FilePath = Source.FilePath, Kind = MediaKind.Video, Start = Index * 6, InPoint = Index * 10, OutPoint = Index * 10 + 6 });
            Cuts.Tracks[1].Clips.Add(new TimelineClip { Asset = Source, AssetId = Source.Id, FilePath = Source.FilePath, Kind = MediaKind.Audio, Start = Index * 6, InPoint = Index * 10, OutPoint = Index * 10 + 6 });
        }

        ProjectState Layers = ProjectService.Deserialize(ProjectService.Serialize(Cuts));
        Layers.Assets.Clear();
        Layers.Assets.Add(Source);
        foreach (TimelineClip Clip in Layers.AllClips)
        {
            Clip.Asset = Source;
        }

        Layers.Tracks[0].Clips[2].Transition = TransitionKind.Dissolve;
        Layers.Tracks[0].Clips[2].TransitionSeconds = 1;
        Track Titles = new() { Name = "V2", Kind = TrackKind.Video };
        Layers.Tracks.Insert(0, Titles);
        Titles.Clips.Add(new TimelineClip { Kind = MediaKind.Text, Text = "Benchmark", Start = 2, OutPoint = 8 });
        double CutsSeconds = Median(Enumerable.Range(0, Repeats).Select(_ => ExportSeconds(Cuts)));
        Cuts.EncoderPreference = "Auto";
        return (CutsSeconds, Median(Enumerable.Range(0, Repeats).Select(_ => ExportSeconds(Layers))), Median(Enumerable.Range(0, Repeats).Select(_ => ExportSeconds(Cuts))));
    }

    private static double SmartExportTime(MediaAsset Source)
    {
        ProjectState Smart = new() { CanvasWidth = 1920, CanvasHeight = 1080, FramesPerSecond = 60 };
        Smart.Assets.Add(Source);
        for (int Index = 0; Index < 4; Index++)
        {
            double In = Index * 14 + 0.5;
            Smart.Tracks[0].Clips.Add(new TimelineClip { Asset = Source, AssetId = Source.Id, FilePath = Source.FilePath, Kind = MediaKind.Video, Start = Index * 12, InPoint = In, OutPoint = In + 12 });
            Smart.Tracks[1].Clips.Add(new TimelineClip { Asset = Source, AssetId = Source.Id, FilePath = Source.FilePath, Kind = MediaKind.Audio, Start = Index * 12, InPoint = In, OutPoint = In + 12 });
        }

        return Median(Enumerable.Range(0, Repeats).Select(_ => ExportSeconds(Smart, FfmpegExportService.Presets[4])));
    }

    private static double ExportSeconds(ProjectState Project) => ExportSeconds(Project, FfmpegExportService.Presets[3]);

    private static double ExportSeconds(ProjectState Project, ExportPreset Preset)
    {
        string Output = Path.Combine(Path.GetTempPath(), "SequenceBench", "export.mp4");
        FfmpegExportService Exporter = new();
        Stopwatch Clock = Stopwatch.StartNew();
        Wait(Exporter.ExportAsync(Project, Output, Preset, new Progress<double>(), CancellationToken.None));
        if (Preset.Speed == ExportSpeed.Fastest && !Exporter.ActiveEncoderName.StartsWith("Smart"))
        {
            throw new InvalidOperationException($"The smart export benchmark fell back to {Exporter.ActiveEncoderName}");
        }

        if (Project.EncoderPreference == "Auto" && Preset.Speed != ExportSpeed.Fastest)
        {
            HardwareEncoder = Exporter.ActiveEncoderName;
        }

        return Clock.Elapsed.TotalSeconds;
    }

    private static double IdleCpu()
    {
        Pump(1000);
        TimeSpan Before = Process.GetCurrentProcess().TotalProcessorTime;
        Stopwatch Wall = Stopwatch.StartNew();
        Pump(5000);
        return (Process.GetCurrentProcess().TotalProcessorTime - Before).TotalMilliseconds / Wall.Elapsed.TotalMilliseconds * 100;
    }

    private static int Compare(Dictionary<string, double> Results, string BaselinePath)
    {
        using JsonDocument Document = JsonDocument.Parse(File.ReadAllText(BaselinePath));
        int Failures = 0;
        foreach (JsonProperty Entry in Document.RootElement.GetProperty("Results").EnumerateObject())
        {
            if (Results.TryGetValue(Entry.Name, out double Current) && Current > Entry.Value.GetDouble() * Tolerance + (Entry.Name.EndsWith("Ms") ? FrameMs : 2))
            {
                Console.WriteLine($"Regression: {Entry.Name} went from {Entry.Value.GetDouble():F1} to {Current:F1}");
                Failures++;
            }
        }

        return Failures == 0 ? 0 : 1;
    }

    private static string MakeFixture(string Ffmpeg)
    {
        string Folder = Path.Combine(Path.GetTempPath(), "SequenceBench");
        string FilePath = Path.Combine(Folder, "fixture-1080p60.mp4");
        if (File.Exists(FilePath))
        {
            return FilePath;
        }

        Directory.CreateDirectory(Folder);
        string Partial = Path.Combine(Folder, "fixture.part.mp4");
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string Argument in new[] { "-v", "error", "-y", "-f", "lavfi", "-i", $"testsrc2=size=1920x1080:rate=60:duration={ClipSeconds}", "-f", "lavfi", "-i", $"sine=frequency=440:duration={ClipSeconds}",
            "-c:v", "libx264", "-preset", "veryfast", "-g", "120", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest", Partial })
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Encoder = Process.Start(Start)!;
        string Errors = Encoder.StandardError.ReadToEnd();
        Encoder.WaitForExit();
        if (Encoder.ExitCode != 0)
        {
            throw new InvalidOperationException($"Couldn't make the benchmark video: {Errors}");
        }

        File.Move(Partial, FilePath, true);
        return FilePath;
    }

    private static string? Value(string[] Arguments, string Name)
    {
        int Index = Array.IndexOf(Arguments, Name);
        return Index >= 0 && Index + 1 < Arguments.Length ? Arguments[Index + 1] : null;
    }

    private static void Wait(Task Work)
    {
        DispatcherFrame Frame = new();
        Work.ContinueWith(_ => Frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(Frame);
        Work.GetAwaiter().GetResult();
    }

    private static void Pump(int Milliseconds)
    {
        DispatcherFrame Frame = new();
        DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(Milliseconds) };
        Timer.Tick += (_, _) =>
        {
            Timer.Stop();
            Frame.Continue = false;
        };
        Timer.Start();
        Dispatcher.PushFrame(Frame);
    }
}
