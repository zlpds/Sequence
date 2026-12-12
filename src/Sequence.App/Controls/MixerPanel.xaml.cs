using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Models;
using Sequence.App.ViewModels;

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

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private void AddBusClick(object Sender, RoutedEventArgs Event) => ViewModel.AddBus();

    private void RemoveBusClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is AudioBus Bus)
        {
            ViewModel.RemoveBus(Bus);
        }
    }

    private void BusEffectsClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is AudioBus Bus)
        {
            new BusEffectsWindow(ViewModel, Bus.Effects, Bus.Name) { Owner = Window.GetWindow(this) }.Show();
        }
    }

    private void MasterEffectsClick(object Sender, RoutedEventArgs Event) =>
        new BusEffectsWindow(ViewModel, ViewModel.Project.MasterEffects, "Master") { Owner = Window.GetWindow(this) }.Show();

    private void RecordClick(object Sender, RoutedEventArgs Event) => _ = ((MainWindow)Window.GetWindow(this)).ToggleVoiceoverAsync();

    private void RouteClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is not Track Track)
        {
            return;
        }

        ContextMenu Menu = new() { PlacementTarget = (UIElement)Sender };
        MenuItem Output = new() { Header = "Output" };
        foreach (Route Route in ViewModel.Routes)
        {
            MenuItem Choice = new() { Header = Route.Name, IsCheckable = true, IsChecked = Track.OutputBus == Route.Id };
            Choice.Click += (_, _) => ViewModel.SetOutput(Track, Route.Id);
            Output.Items.Add(Choice);
        }

        Menu.Items.Add(Output);
        if (ViewModel.Project.Buses.Count == 0)
        {
            Menu.Items.Add(new MenuItem { Header = "Add a bus to send to it", IsEnabled = false });
        }

        foreach (AudioBus Bus in ViewModel.Project.Buses)
        {
            MenuItem Send = new() { Header = $"Send to {Bus.Name}", IsCheckable = true, IsChecked = Track.Sends.Any(Item => Item.BusId == Bus.Id) };
            Send.Click += (_, _) => ViewModel.ToggleSend(Track, Bus);
            Menu.Items.Add(Send);
        }

        Menu.IsOpen = true;
    }

    private void MasterReset(object Sender, MouseButtonEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is ProjectState Project)
        {
            Project.MasterVolumeDb = 0;
        }
    }
}
