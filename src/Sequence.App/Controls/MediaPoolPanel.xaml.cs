using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public partial class MediaPoolPanel : UserControl
{
    private Point? PressPoint;

    public MediaPoolPanel()
    {
        InitializeComponent();
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private void ImportClick(object Sender, RoutedEventArgs Event) => ((MainWindow)Window.GetWindow(this)).ImportFromDialog();

    private void RelinkClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is MediaAsset Asset)
        {
            ViewModel.SelectedAsset = Asset;
        }

        ((MainWindow)Window.GetWindow(this)).RelinkSelectedMedia();
    }

    private void AssetsDoubleClick(object Sender, MouseButtonEventArgs Event)
    {
        if (ViewModel.SelectedAsset is { } Asset)
        {
            ViewModel.AppendAsset(Asset);
        }
    }

    private void AssetsMouseDown(object Sender, MouseButtonEventArgs Event)
    {
        PressPoint = Event.GetPosition(Assets);
    }

    private void AssetsMouseMove(object Sender, MouseEventArgs Event)
    {
        if (PressPoint is not { } Start || Event.LeftButton != MouseButtonState.Pressed)
        {
            PressPoint = null;
            return;
        }

        Vector Moved = Event.GetPosition(Assets) - Start;
        if (Math.Abs(Moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(Moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        PressPoint = null;
        if ((Event.OriginalSource as FrameworkElement)?.DataContext is MediaAsset Asset)
        {
            DragDrop.DoDragDrop(Assets, new DataObject(typeof(MediaAsset), Asset), DragDropEffects.Copy);
        }
    }
}
