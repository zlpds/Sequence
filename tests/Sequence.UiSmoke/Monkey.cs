using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Sequence.App;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.UiSmoke;

public static partial class Program
{
    // Commands that leave the app or open a browser.
    private static readonly HashSet<string> MonkeySkips = ["exit", "releases", "report", "updates"];

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint Thread, EnumWindows Callback, nint Parameter);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint Window, uint Message, nint WParam, nint LParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint Window);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private delegate bool EnumWindows(nint Window, nint Parameter);

    private static void RunMonkey(string Video, int Seed, int Steps)
    {
        Random Dice = new(Seed);
        List<string> Failures = [];
        Dispatcher.CurrentDispatcher.UnhandledException += (_, Event) =>
        {
            Failures.Add($"{Event.Exception.GetType().Name}: {Event.Exception.Message}\n{Event.Exception.StackTrace}");
            Event.Handled = true;
        };

        MainWindow Window = new() { Width = 1600, Height = 960, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10_000, Top = -10_000, ShowInTaskbar = false };
        Window.Show();
        Pump(300);
        nint Main = new System.Windows.Interop.WindowInteropHelper(Window).Handle;
        uint Thread = GetCurrentThreadId();
        DispatcherTimer Closer = new() { Interval = TimeSpan.FromMilliseconds(60) };
        Closer.Tick += (_, _) =>
        {
            foreach (Window Other in Application.Current.Windows.OfType<Window>().Where(Other => Other != Window && Other.IsLoaded).ToList())
            {
                Other.Close();
            }

            EnumThreadWindows(Thread, (Handle, _) =>
            {
                if (Handle != Main && IsWindowVisible(Handle))
                {
                    PostMessage(Handle, 0x0010, 0, 0);
                }

                return true;
            }, 0);
        };
        Closer.Start();

        Window.ShowEditor();
        MainViewModel Editor = Window.Editor;
        MediaAsset Asset = MediaImportService.CreateAssets([Video])[0];
        Wait(Editor.ImportAsync([Asset]));
        for (int Index = 0; Index < 4; Index++)
        {
            Editor.AppendAsset(Asset);
        }

        List<EditorCommand> Pool = Window.Commands.Commands.Where(Command => !MonkeySkips.Contains(Command.Id)).ToList();
        if (Steps == 0)
        {
            List<string> Silent = [];
            int Opened = 0;
            Closer.Stop();
            DispatcherTimer Counter = new() { Interval = TimeSpan.FromMilliseconds(60) };
            Counter.Tick += (_, _) =>
            {
                foreach (Window Other in Application.Current.Windows.OfType<Window>().Where(Other => Other != Window && Other.IsLoaded).ToList())
                {
                    Opened++;
                    Other.Close();
                }

                EnumThreadWindows(Thread, (Handle, _) =>
                {
                    if (Handle != Main && IsWindowVisible(Handle))
                    {
                        Opened++;
                        PostMessage(Handle, 0x0010, 0, 0);
                    }

                    return true;
                }, 0);
            };
            Counter.Start();
            foreach (EditorCommand Command in Pool.Where(Command => Command.Id is not ("home" or "new" or "open" or "pause")))
            {
                Editor.SelectedClip = null;
                Editor.PlayheadSeconds = 1;
                Pump(30);
                int Changes = 0;
                Opened = 0;
                Editor.Status = "";
                System.ComponentModel.PropertyChangedEventHandler Count = (_, Event) => Changes++;
                Editor.PropertyChanged += Count;
                bool Allowed = Command.CanRun?.Invoke() != false;
                if (Allowed)
                {
                    Command.Run();
                }

                Pump(150);
                Editor.PropertyChanged -= Count;
                if (Allowed && Changes == 0 && Opened == 0 && Editor.Status.Length == 0)
                {
                    Silent.Add($"{Command.Id} ({Command.Name})");
                }

            }

            Counter.Stop();
            Console.WriteLine($"Silent with nothing selected: {string.Join(", ", Silent)}");
            return;
        }

        string Last = "";
        for (int Step = 0; Step < Steps; Step++)
        {
            List<TimelineClip> Clips = Editor.Project.AllClips.ToList();
            switch (Dice.Next(6))
            {
                case 0 when Clips.Count > 0:
                    Editor.SelectedClip = Clips[Dice.Next(Clips.Count)];
                    break;
                case 1:
                    Editor.PlayheadSeconds = Dice.NextDouble() * Math.Max(1, Editor.Project.Duration + 2) - 1;
                    break;
                case 2 when Clips.Count < 3:
                    Editor.AppendAsset(Asset);
                    break;
            }

            if (Step % 100 == 0)
            {
                Console.WriteLine($"step {Step}");
            }

            EditorCommand Command = Pool[Dice.Next(Pool.Count)];
            Last = Command.Id;
            int Before = Failures.Count;
            try
            {
                if (Command.CanRun?.Invoke() != false)
                {
                    Command.Run();
                }
            }
            catch (Exception Error)
            {
                Failures.Add($"{Error.GetType().Name}: {Error.Message}\n{Error.StackTrace}");
            }

            Pump(Dice.Next(5, 40));
            for (int Index = Before; Index < Failures.Count; Index++)
            {
                Failures[Index] = $"step {Step} ({Last}): {Failures[Index]}";
                Console.WriteLine(Failures[Index]);
            }

            if (!Window.IsVisible)
            {
                Failures.Add($"step {Step} ({Last}): the main window closed");
                break;
            }
        }

        Closer.Stop();
        Console.WriteLine($"Monkey seed {Seed}: {Steps} steps, {Failures.Count} failures, {Editor.Project.AllClips.Count()} clips left");
        Check(Failures.Count == 0, $"The monkey found {Failures.Count} failures");
    }
}
