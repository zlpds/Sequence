using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using Sequence.App.Engine;
using Vortice.DXGI;

namespace Sequence.App.Services;

public static class CrashReporter
{
    private static readonly Queue<string> Recent = new();
    private static readonly Queue<DateTime> Caught = new();
    private static DateTime LastShown = DateTime.MinValue;
    private static bool Installed;

    public static string Folder => Path.Combine(Config.DataFolder, "Crashes");
    private static string RunningPath => Path.Combine(Folder, "running");

    public static Action? Rescue { get; set; }
    public static Func<string>? Plugins { get; set; }
    public static Task<string?> Pending { get; private set; } = Task.FromResult<string?>(null);

    public static void Install(Application App)
    {
        if (Installed)
        {
            return;
        }

        Installed = true;
        Pending = Task.Run(() => Leftover(DateTime.UtcNow));
        App.Exit += (_, _) => Quietly(() => File.Delete(RunningPath));
        App.DispatcherUnhandledException += (_, Event) =>
        {
            Caught.Enqueue(DateTime.UtcNow);
            while (Caught.Peek() < DateTime.UtcNow.AddSeconds(-10))
            {
                Caught.Dequeue();
            }

            bool Looping = Caught.Count > 20;
            string Log = Write(Event.Exception, Looping ? "crash" : "error", Looping ? "Sequence closed because this error kept happening." : "Sequence caught this error and kept running.");
            Quietly(() => Rescue?.Invoke());
            Event.Handled = !Looping;
            if (!Looping && DateTime.UtcNow - LastShown > TimeSpan.FromSeconds(30))
            {
                LastShown = DateTime.UtcNow;
                App.Dispatcher.BeginInvoke(() => CrashWindow.Open(App.MainWindow, Log, "Something went wrong", CrashWindow.KeptRunning));
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, Event) =>
        {
            Write(Event.ExceptionObject as Exception, "crash", "Sequence closed because of this error.");
            if (!App.Dispatcher.CheckAccess())
            {
                Quietly(() => App.Dispatcher.Invoke(() => Rescue?.Invoke(), TimeSpan.FromSeconds(3)));
            }
        };
        TaskScheduler.UnobservedTaskException += (_, Event) =>
        {
            Write(Event.Exception, "error", "A background task failed and Sequence kept running.");
            Event.SetObserved();
        };
    }

    public static void Note(string Action)
    {
        lock (Recent)
        {
            Recent.Enqueue($"{DateTime.Now:HH:mm:ss} {Action}");
            if (Recent.Count > 25)
            {
                Recent.Dequeue();
            }
        }
    }

    public static string Latest() =>
        Directory.Exists(Folder) && Directory.GetFiles(Folder, "*.txt").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() is { } Log
            ? File.ReadAllText(Log)
            : $"No error was logged.\nSequence {UpdateService.CurrentVersionText}\n";

    internal static string Write(Exception? Error, string Kind, string Heading)
    {
        string Text;
        lock (Recent)
        {
            Text = $"{Heading}\nSequence {UpdateService.CurrentVersionText}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n\n{Error}\n\nWhat happened just before:\n{string.Join('\n', Recent)}\n";
        }

        Quietly(() =>
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder, $"{Kind}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt"), Text);
            foreach (string Old in Directory.GetFiles(Folder, "*.txt").OrderDescending().Skip(30))
            {
                File.Delete(Old);
            }
        });
        return Text;
    }

    internal static string? Leftover(DateTime Now)
    {
        string? Found = null;
        if (File.Exists(RunningPath))
        {
            DateTime Started = File.GetLastWriteTimeUtc(RunningPath);
            Found = Directory.GetFiles(Folder, "crash-*.txt").Where(Log => File.GetLastWriteTimeUtc(Log) >= Started).OrderDescending().Select(File.ReadAllText).FirstOrDefault()
                ?? (WindowsLog(Started) is { } Event ? Write(null, "crash", $"Sequence closed without warning. Windows logged this:\n\n{Event}") : null);
        }

        Quietly(() =>
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(RunningPath, "");
            File.SetLastWriteTimeUtc(RunningPath, Now);
        });
        return Found;
    }

    private static string? WindowsLog(DateTime Since)
    {
        try
        {
            string Query = "*[System[(Provider[@Name='Application Error'] or Provider[@Name='.NET Runtime']) and TimeCreated[timediff(@SystemTime) <= 1209600000]]]";
            ProcessStartInfo Start = new("wevtutil", ["qe", "Application", "/rd:true", "/c:20", "/f:text", $"/q:{Query}"])
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using Process Running = Process.Start(Start)!;
            Task<string> Output = Running.StandardOutput.ReadToEndAsync();
            if (!Running.WaitForExit(5000))
            {
                Running.Kill();
                return null;
            }

            string Exe = Path.GetFileName(Environment.ProcessPath) ?? "Sequence.exe";
            return Output.Result.Split("Event[", StringSplitOptions.RemoveEmptyEntries)
                .Where(Event => Event.Contains(Exe, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault(Event => Event.Split('\n').FirstOrDefault(Line => Line.TrimStart().StartsWith("Date:", StringComparison.Ordinal)) is { } Line
                    && DateTime.TryParse(Line.Trim()[5..].Trim(), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTime When) && When >= Since)?
                .Trim();
        }
        catch (Exception Error) when (Error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    public static string Hardware()
    {
        StringBuilder Text = new();
        using (RegistryKey? Windows = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
        {
            int Build = Environment.OSVersion.Version.Build;
            Text.AppendLine($"- Windows {(Build >= 22000 ? "11" : "10")} {Windows?.GetValue("DisplayVersion")} (build {Build}.{Windows?.GetValue("UBR")}, {RuntimeInformation.OSArchitecture})");
        }

        using (RegistryKey? Processor = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
        {
            Text.AppendLine($"- Processor: {Processor?.GetValue("ProcessorNameString")?.ToString()?.Trim()} ({Environment.ProcessorCount} threads)");
        }

        Text.AppendLine($"- Memory: {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024):0} GB");
        foreach (string Card in Graphics())
        {
            Text.AppendLine($"- Graphics: {Card}");
        }

        EngineSettings Settings = EngineSettings.Current;
        string Engine = Gpu.IsHardware ? "GPU" : Gpu.IsReady ? "software (WARP)" : "not started";
        Text.AppendLine($"- Video engine: {Engine}{(Settings.CompatibilityMode ? ", compatibility mode" : "")}{(Settings.HardwareDecoding ? "" : ", hardware decoding off")}");
        Text.AppendLine($"- Screen: {SystemParameters.PrimaryScreenWidth:0}×{SystemParameters.PrimaryScreenHeight:0} logical pixels, {GetSystemMetrics(80)} screen(s)");
        if (Plugins?.Invoke() is { Length: > 0 } Loaded)
        {
            Text.AppendLine($"- Plugins: {Loaded}");
        }

        return Text.ToString();
    }

    private static List<string> Graphics()
    {
        List<string> Cards = [];
        try
        {
            using IDXGIFactory1 Factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint Index = 0; Factory.EnumAdapters1(Index, out IDXGIAdapter1? Adapter).Success; Index++)
            {
                using (Adapter)
                {
                    AdapterDescription1 Info = Adapter.Description1;
                    if (Info.Flags.HasFlag(AdapterFlags.Software))
                    {
                        continue;
                    }

                    string Driver = Adapter.CheckInterfaceSupport<IDXGIDevice>(out long Version)
                        ? $"{(Version >> 48) & 0xFFFF}.{(Version >> 32) & 0xFFFF}.{(Version >> 16) & 0xFFFF}.{Version & 0xFFFF}"
                        : "unknown";
                    Cards.Add($"{Info.Description} ({Info.DedicatedVideoMemory / (1024.0 * 1024 * 1024):0.#} GB), driver {Driver}");
                }
            }
        }
        catch (Exception Error) when (Error is SharpGen.Runtime.SharpGenException or DllNotFoundException)
        {
            Cards.Add($"couldn't read ({Error.Message})");
        }

        return Cards;
    }

    public static string Scrub(string Text)
    {
        string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Text = Home.Length > 3 ? Text.Replace(Home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase) : Text;
        foreach (string Name in new[] { Environment.UserName, Environment.MachineName }.Where(Name => Name.Length >= 3))
        {
            Text = System.Text.RegularExpressions.Regex.Replace(Text, $@"\b{System.Text.RegularExpressions.Regex.Escape(Name)}\b", "(name removed)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        return Text;
    }

    public static (string Title, string Body) Report(string Log, string Comment, bool WithHardware)
    {
        string Problem = Log.Split('\n').Select(Line => Line.Trim()).FirstOrDefault(Line => System.Text.RegularExpressions.Regex.IsMatch(Line, @"^[\w.]+(Exception|Error)\b")) is { } Line
            ? Line.Length > 90 ? Line[..90] + "…" : Line
            : "Sequence closed unexpectedly";
        StringBuilder Body = new();
        Body.AppendLine("### What they were doing").AppendLine(Comment.Trim().Length > 0 ? Comment.Trim() : "_Not given_").AppendLine();
        if (WithHardware)
        {
            Body.AppendLine("### Computer").AppendLine(Hardware());
        }

        Body.AppendLine("### Log").AppendLine("```").AppendLine(Log.Trim()).AppendLine("```");
        return (Scrub($"Crash: {Problem}"), Scrub(Body.ToString()));
    }

    private sealed record Reply(string? Url);

    public static async Task<string?> SendAsync(string Title, string Body)
    {
        if (Config.CrashReportUrl.Length == 0)
        {
            return null;
        }

        try
        {
            using HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(20) };
            using HttpResponseMessage Response = await Client.PostAsJsonAsync(Config.CrashReportUrl, new { title = Title, body = Body, version = UpdateService.CurrentVersionText });
            return Response.IsSuccessStatusCode ? (await Response.Content.ReadFromJsonAsync<Reply>(new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)))?.Url ?? "" : null;
        }
        catch (Exception Error) when (Error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            return null;
        }
    }

    public static string IssueUrl(string Title, string Body)
    {
        string Start = $"{Config.RepositoryUrl}/issues/new?template=crash.yml&title={Uri.EscapeDataString(Title)}&details=";
        int Length = Body.Length;
        while (Uri.EscapeDataString(Body[..Length]).Length > 6000)
        {
            Length = Length * 3 / 4;
        }

        return Start + Uri.EscapeDataString(Length < Body.Length ? Body[..Length] + "\n…the rest is on the clipboard, paste it below." : Body);
    }

    private static void Quietly(Action Work)
    {
        try
        {
            Work();
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or TaskCanceledException)
        {
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int Index);
}
