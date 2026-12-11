using System.Runtime.InteropServices;
using System.Windows;
using Sequence.App.Services;

namespace Sequence.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs Event)
    {
        SetCurrentProcessExplicitAppUserModelID(Config.AppUserModelId);
        base.OnStartup(Event);
        if (BatchExport.IsRequested(Event.Args))
        {
            _ = RunBatchAsync(Event.Args);
            return;
        }

        _ = Task.Run(Engine.Gpu.Start);
        ThemeService.LoadSaved();
        _ = Task.Run(() => Engine.ProxyService.Trim(Engine.EngineSettings.Current.CacheDiskBytes));
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    private async Task RunBatchAsync(string[] Arguments)
    {
        int ExitCode = await BatchExport.RunAsync(Arguments, BatchExport.OpenConsole());
        Shutdown(ExitCode);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string AppId);
}
