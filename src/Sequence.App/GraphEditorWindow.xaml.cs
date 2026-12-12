using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class GraphEditorWindow : Window
{
    private readonly MainViewModel ViewModel;

    public GraphEditorWindow(MainViewModel ViewModel)
    {
        InitializeComponent();
        this.ViewModel = ViewModel;
        DataContext = ViewModel;
        ViewModel.PropertyChanged += Changed;
        Closed += (_, _) => ViewModel.PropertyChanged -= Changed;
        Loaded += (_, _) => Reload();
    }

    private void Changed(object? Sender, PropertyChangedEventArgs Event)
    {
        if (Event.PropertyName is nameof(MainViewModel.SelectedClip) or nameof(MainViewModel.SelectedAnimation))
        {
            Reload();
        }
        else if (Event.PropertyName is nameof(MainViewModel.PlayheadSeconds) or nameof(MainViewModel.TimelineVersion))
        {
            Graph.InvalidateVisual();
        }
    }

    private void Reload()
    {
        string? Current = Properties.SelectedItem as string;
        List<string> Names = ViewModel.SelectedClip?.Animation.Select(Key => Key.Property).Distinct().Order().ToList() ?? [];
        Properties.ItemsSource = Names;
        Properties.SelectedItem = Current is not null && Names.Contains(Current) ? Current : Names.FirstOrDefault();
        ClipName.Text = ViewModel.SelectedClip?.Name ?? "";
        Graph.InvalidateVisual();
    }

    private void PropertyChanged(object Sender, SelectionChangedEventArgs Event)
    {
        Graph.Property = Properties.SelectedItem as string ?? "";
        Graph.Fit();
    }

    private void ModeClick(object Sender, RoutedEventArgs Event)
    {
        Graph.Velocity = (string)((FrameworkElement)Sender).Tag == "Velocity";
        Graph.Fit();
    }

    private void EasingClick(object Sender, RoutedEventArgs Event) => Graph.SetEasing(Enum.Parse<KeyEasing>((string)((FrameworkElement)Sender).Tag));

    private void FitClick(object Sender, RoutedEventArgs Event) => Graph.Fit();

    private void CloseClick(object Sender, RoutedEventArgs Event) => Close();
}
