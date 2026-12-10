using System.Windows;
using Sequence.App.Services;

namespace Sequence.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs Event)
    {
        base.OnStartup(Event);
        ThemeService.LoadSaved();
    }
}
