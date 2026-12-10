using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public partial class InspectorPanel : UserControl
{
    public InspectorPanel()
    {
        InitializeComponent();
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private void AddKeyframeClick(object Sender, RoutedEventArgs Event) => ViewModel.AddKeyframe();

    private void RemoveKeyframeClick(object Sender, RoutedEventArgs Event) => ViewModel.RemoveKeyframe();

    private void ClearKeyframesClick(object Sender, RoutedEventArgs Event) => ViewModel.ClearKeyframes();

    private void NextKeyframeClick(object Sender, RoutedEventArgs Event) => ViewModel.JumpToKeyframe(1);

    private void PreviousKeyframeClick(object Sender, RoutedEventArgs Event) => ViewModel.JumpToKeyframe(-1);

    private void ResetFramingClick(object Sender, RoutedEventArgs Event) => ViewModel.ResetFocal();

    private void ChangeFormatClick(object Sender, RoutedEventArgs Event) => ((MainWindow)Window.GetWindow(this)).ShowFormatDialog();

    private void ProjectSettingsClick(object Sender, RoutedEventArgs Event) => ((MainWindow)Window.GetWindow(this)).ShowProjectSettings(false);

    private void ColorClick(object Sender, RoutedEventArgs Event)
    {
        if (ViewModel.SelectedClip is { } Clip)
        {
            ViewModel.Checkpoint(() => Clip.TextColor = (string)((FrameworkElement)Sender).Tag);
        }
    }

    private void BackgroundColorClick(object Sender, RoutedEventArgs Event)
    {
        if (ViewModel.SelectedClip is { } Clip)
        {
            ViewModel.Checkpoint(() => Clip.TextBackgroundColor = (string)((FrameworkElement)Sender).Tag);
        }
    }

    private void TextPlacementClick(object Sender, RoutedEventArgs Event)
    {
        if (ViewModel.SelectedClip is { } Clip)
        {
            ViewModel.Checkpoint(() =>
            {
                Clip.PositionX = 0.5;
                Clip.PositionY = double.Parse((string)((FrameworkElement)Sender).Tag, CultureInfo.InvariantCulture);
            });
        }
    }
}
