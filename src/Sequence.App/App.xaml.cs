using System.Runtime.InteropServices;
using System.Windows;
using Sequence.App.Services;

namespace Sequence.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs Event)
    {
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

    private async Task RunScriptAsync(string[] Arguments)
    {
        int ExitCode = await ScriptHost.RunAsync(Arguments, BatchExport.OpenConsole());
        Shutdown(ExitCode);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string AppId);
}
