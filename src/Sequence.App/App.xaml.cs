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
        ThemeService.LoadSaved();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string AppId);
}
