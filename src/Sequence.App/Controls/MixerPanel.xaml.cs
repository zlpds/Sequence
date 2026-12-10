using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Models;

namespace Sequence.App.Controls;

public partial class MixerPanel : UserControl
{
    public MixerPanel()
    {
        InitializeComponent();
    }

    private void FaderReset(object Sender, MouseButtonEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is Track Track)
        {
            Track.VolumeDb = 0;
        }
    }

    private void PanReset(object Sender, MouseButtonEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is Track Track)
        {
            Track.Pan = 0;
        }
    }

    private void MasterReset(object Sender, MouseButtonEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is ProjectState Project)
        {
            Project.MasterVolumeDb = 0;
        }
    }
}
