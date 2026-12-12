using System.Windows;
using Sequence.App.Engine;
using Sequence.App.Services;

namespace Sequence.App;

public partial class ScopesWindow : Window
{
    private readonly PlaybackEngine Engine;
    private readonly System.Windows.Threading.DispatcherTimer Listener;

    public ScopesWindow(PlaybackEngine Engine)
    {
        InitializeComponent();
        this.Engine = Engine;
        Picture.Source = Engine.ShowScopes();
        Listener = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(40), System.Windows.Threading.DispatcherPriority.Background, (_, _) => Sound.Show(Engine.Spectrum()), Dispatcher);
        Closed += (_, _) =>
        {
            Listener.Stop();
            Engine.HideScopes();
        };
    }

    private void KindClick(object Sender, RoutedEventArgs Event)
    {
        string Kind = (string)((FrameworkElement)Sender).Tag;
        bool Listening = Kind == "Spectrum";
        Sound.Visibility = Listening ? Visibility.Visible : Visibility.Collapsed;
        Picture.Visibility = Listening ? Visibility.Collapsed : Visibility.Visible;
        Listener.IsEnabled = Listening;
        if (!Listening)
        {
            Engine.ScopeKind = Enum.Parse<ScopeKind>(Kind);
            Engine.DrawScopes();
        }
    }

    private void CloseClick(object Sender, RoutedEventArgs Event) => Close();
}
