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
using Sequence.App.Services;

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
        FieldInfo VideoField = typeof(PlaybackEngine).GetField("Video", Private)!;
        Func<double> Shown = () => ((IVideoPlayback)VideoField.GetValue(Engine)!).Position.TotalSeconds;

        Window.ShowEditor();
        IReadOnlyList<MediaAsset> Assets = MediaImportService.CreateAssets([Fixture]);
        Wait(Window.Editor.ImportAsync(Assets));
        for (int Copy = 0; Copy < 3; Copy++)
        {
            Window.Editor.AppendAsset(Assets[0]);
        }

        Dictionary<string, double> Results = [];
        string Player = VideoField.GetValue(Engine)!.GetType().Name;
        Pump(2000);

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

        if (Window.VideoFrame.Source is D3DImage && Window.StandbyFrame.Source is D3DImage)
        {
            foreach ((string Name, double From, double Step) in new[] { ("Forward", ClipSeconds + 10, 0.04), ("Backward", ClipSeconds + 11, -0.04) })
            {
                List<(double Missed, double SettleMs)> Runs = Enumerable.Range(0, Repeats).Select(_ => Scrub(Window, From, Step)).ToList();
                Results[$"scrub{Name}MissedFrames"] = Median(Runs.Select(Run => Run.Missed));
                Results[$"scrub{Name}SettleMs"] = Median(Runs.Select(Run => Run.SettleMs));
            }
        }

        Results["scrollStepMs"] = ScrollStep(Window, Assets[0]);
        Results["idleCpuPercent"] = IdleCpu();
        typeof(MainWindow).GetField("CloseConfirmed", Private)!.SetValue(Window, true);
        Window.Close();
        Application.Shutdown();

        File.WriteAllText(Output, JsonSerializer.Serialize(new { Player, Machine = Environment.MachineName, Cores = Environment.ProcessorCount, Date = DateTime.Now, Results }, new JsonSerializerOptions { WriteIndented = true }));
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

    private static (double Missed, double SettleMs) Scrub(MainWindow Window, double From, double Step)
    {
        const int Steps = 26;
        Window.Editor.PlayheadSeconds = From;
        Pump(1500);
        List<double> Frames = [];
        Stopwatch Wall = Stopwatch.StartNew();
        EventHandler Changed = (_, _) => Frames.Add(Wall.Elapsed.TotalMilliseconds);
        D3DImage[] Images = [(D3DImage)Window.VideoFrame.Source, (D3DImage)Window.StandbyFrame.Source];
        foreach (D3DImage Image in Images)
        {
            Image.Changed += Changed;
        }

        for (int Index = 1; Index <= Steps; Index++)
        {
            Window.Editor.PlayheadSeconds = From + Index * Step;
            Pump(40);
        }

        double Released = Wall.Elapsed.TotalMilliseconds;
        int During = Frames.Count;
        Pump(2000);
        foreach (D3DImage Image in Images)
        {
            Image.Changed -= Changed;
        }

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
        foreach (string Argument in new[] { "-v", "error", "-y", "-f", "lavfi", "-i", $"testsrc2=size=1920x1080:rate=60:duration={ClipSeconds}", "-f", "lavfi", "-i", $"anullsrc=r=48000:cl=stereo:d={ClipSeconds}",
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
