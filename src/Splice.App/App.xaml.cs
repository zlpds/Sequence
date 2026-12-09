using System.Windows;
using Splice.App.Services;

namespace Splice.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs Event)
    {
        base.OnStartup(Event);
        ThemeService.LoadSaved();
    }
}
