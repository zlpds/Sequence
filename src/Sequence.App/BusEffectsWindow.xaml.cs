using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class BusEffectsWindow : Window
{
    private readonly MainViewModel ViewModel;
    private readonly ObservableCollection<ClipEffect> Effects;

    public BusEffectsWindow(MainViewModel ViewModel, ObservableCollection<ClipEffect> Effects, string Name)
    {
        InitializeComponent();
        this.ViewModel = ViewModel;
        this.Effects = Effects;
        Heading.Text = $"{Name} effects";
        Refresh();
    }

    private void Refresh()
    {
        List.ItemsSource = Effects.Select(Effect => new BusEffectView(ViewModel, Effect)).ToList();
        Empty.Visibility = Effects.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddClick(object Sender, RoutedEventArgs Event)
    {
        Choices.Items.Clear();
        foreach (EffectDefinition Definition in ViewModel.AudioEffectChoices.Where(Definition => Definition.Sound < 11))
        {
            MenuItem Item = new() { Header = Definition.Name, ToolTip = Definition.Description };
            Item.Click += (_, _) =>
            {
                ViewModel.AddEffectTo(Effects, Definition.Kind);
                Refresh();
            };
            Choices.Items.Add(Item);
        }

        Choices.PlacementTarget = (Button)Sender;
        Choices.IsOpen = true;
    }

    private void RemoveClick(object Sender, RoutedEventArgs Event)
    {
        ViewModel.RemoveEffectFrom(Effects, (ClipEffect)((FrameworkElement)Sender).Tag);
        Refresh();
    }

    private void PressDown(object Sender, MouseButtonEventArgs Event) => ViewModel.BeginGesture();

    private void PressUp(object Sender, MouseButtonEventArgs Event) => ViewModel.EndGesture();

    private void CloseClick(object Sender, RoutedEventArgs Event) => Close();
}
