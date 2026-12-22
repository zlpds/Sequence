using System.Runtime.InteropServices;
using System.Windows;
using Sequence.App.Services;

namespace Sequence.App;

public partial class App : Application
{
    static App()
    {
        if (Environment.ProcessPath is { } Program && System.IO.Path.GetFileNameWithoutExtension(Program) == "Sequence" && Environment.GetEnvironmentVariable("SEQUENCE_DATA_FOLDER") is null)
        {
            Engine.Gpu.PickCard(Program, Engine.EngineSettings.Current.GraphicsCard);
        }

        foreach (Type Field in new[] { typeof(System.Windows.Controls.Slider), typeof(System.Windows.Controls.TextBox), typeof(System.Windows.Controls.ComboBox) })
        {
            EventManager.RegisterClassHandler(Field, FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler(NameFromRow));
        }
    }

    private static void NameFromRow(object Sender, SizeChangedEventArgs Event)
    {
        if (Sender is FrameworkElement { Parent: System.Windows.Controls.Panel Row } Field
            && string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(Field))
            && Row.Children.Cast<UIElement>().TakeWhile(Child => Child != Field).OfType<System.Windows.Controls.TextBlock>().LastOrDefault() is { Text.Length: > 0 } Label)
        {
            System.Windows.Automation.AutomationProperties.SetName(Field, Label.Text);
        }
    }

    protected override void OnStartup(StartupEventArgs Event)
    {
        if (UpdateService.Installing && !Event.Args.Contains(Config.UpdatedFlag))
        {
            UpdateService.ShowInstaller();
            Shutdown();
            return;
        }

        if (McpBridge.IsRequested(Event.Args))
        {
            Shutdown(McpBridge.Run());
            return;
        }

        if (Event.Args.FirstOrDefault() == "--vst-host")
        {
            int Code;
            try
            {
                Code = Vst3Runner.Run(Event.Args);
            }
            catch (Exception Error)
            {
                Console.Error.WriteLine(Error.Message);
                Code = 1;
            }

            Shutdown(Code);
            return;
        }

        SetCurrentProcessExplicitAppUserModelID(Config.AppUserModelId);
        base.OnStartup(Event);
        if (BatchExport.IsRequested(Event.Args))
        {
            _ = RunBatchAsync(Event.Args);
            return;
        }

        if (ScriptHost.IsRequested(Event.Args))
        {
            _ = RunScriptAsync(Event.Args);
            return;
        }

        if (!SingleInstance.TryClaim() && SingleInstance.Forward(Event.Args))
        {
            Shutdown();
            return;
        }

        CrashReporter.Install(this);
        _ = Task.Run(Engine.Gpu.Start);
        ThemeService.LoadSaved();
        _ = Task.Run(() => Engine.ProxyService.Trim(Engine.EngineSettings.Current.CacheDiskBytes));
        MainWindow Main = new();
        MainWindow = Main;
        Place(Main);
        MainWindow.Show();
        _ = SingleInstance.ListenAsync(Main.Bring);
        ProjectLibrary.ShowInJumpList();
        _ = WelcomeAsync();
    }

    private static void Place(Window Main)
    {
        Engine.EngineSettings Settings = Engine.EngineSettings.Current;
        Rect Screens = new(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (Settings.WindowBounds is [double Left, double Top, double Width, double Height] && Screens.Contains(new Point(Left + Width / 2, Top + 20)))
        {
            Main.WindowStartupLocation = WindowStartupLocation.Manual;
            (Main.Left, Main.Top, Main.Width, Main.Height) = (Left, Top, Width, Height);
        }

        if (Settings.WindowMaximized)
        {
            Main.WindowState = WindowState.Maximized;
        }

        Main.Closing += (_, Closing) =>
        {
            if (!Closing.Cancel && Main.WindowState != WindowState.Minimized && !Main.RestoreBounds.IsEmpty)
            {
                Rect Bounds = Main.RestoreBounds;
                Settings.WindowBounds = [Bounds.Left, Bounds.Top, Bounds.Width, Bounds.Height];
                Settings.WindowMaximized = Main.WindowState == WindowState.Maximized;
                Settings.Save();
            }
        };
    }

    private async Task WelcomeAsync()
    {
        if (await CrashReporter.Pending is { } Log)
        {
            CrashWindow.Open(MainWindow, Log, "Sequence closed unexpectedly last time", CrashWindow.ClosedLastTime);
        }

        string Fresh = Path.Combine(Config.DataFolder, "welcome");
        if (File.Exists(Fresh) && MainWindow is MainWindow { IsVisible: true } Main)
        {
            File.Delete(Fresh);
            if (!Engine.EngineSettings.Current.Welcomed)
            {
                new WelcomeWindow(Main.Commands) { Owner = Main }.ShowDialog();
            }
        }
    }

    private async Task RunBatchAsync(string[] Arguments)
    {
        int ExitCode = await BatchExport.RunAsync(Arguments, BatchExport.OpenConsole());
        Shutdown(ExitCode);
    }

    private async Task RunScriptAsync(string[] Arguments)
    {
        int ExitCode = await ScriptHost.RunAsync(Arguments, BatchExport.OpenConsole());
        Shutdown(ExitCode);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string AppId);
}
