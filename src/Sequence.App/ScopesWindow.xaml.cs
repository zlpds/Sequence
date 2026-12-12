using System.Windows;
using Sequence.App.Engine;
using Sequence.App.Services;

namespace Sequence.App;

public partial class ScopesWindow : Window
{
    private readonly PlaybackEngine Engine;

    public ScopesWindow(PlaybackEngine Engine)
    {
        InitializeComponent();
        this.Engine = Engine;
        Picture.Source = Engine.ShowScopes();
        Closed += (_, _) => Engine.HideScopes();
    }

    private void KindClick(object Sender, RoutedEventArgs Event)
    {
        Engine.ScopeKind = Enum.Parse<ScopeKind>((string)((FrameworkElement)Sender).Tag);
        Engine.DrawScopes();
    }

    private void CloseClick(object Sender, RoutedEventArgs Event) => Close();
}
