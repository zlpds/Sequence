using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Controls;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class GraphEditorWindow : Window
{
    private readonly MainViewModel ViewModel;
    private bool Listing;

    public GraphEditorWindow(MainViewModel ViewModel)
    {
        InitializeComponent();
        this.ViewModel = ViewModel;
        DataContext = ViewModel;
        foreach ((KeyEasing Easing, string Name, string Hint) in GraphView.Easings)
        {
            if (Easing is KeyEasing.Overshoot or KeyEasing.Elastic or KeyEasing.Bounce)
            {
                MenuItem Item = new() { Header = Name, ToolTip = Hint };
                Item.Click += (_, _) => Graph.SetEasing(Easing);
                MoreEasing.Items.Add(Item);
                continue;
            }

            Button Choice = new() { Content = Name, ToolTip = $"{Hint}. Applies from the selected keys to the next ones.", Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 4, 0) };
            Choice.Click += (_, _) => Graph.SetEasing(Easing);
            EasingBar.Children.Add(Choice);
        }

        Graph.SelectionChanged += ShowSelection;
        ViewModel.PropertyChanged += Changed;
        Closed += (_, _) => ViewModel.PropertyChanged -= Changed;
        Loaded += (_, _) => Reload();
    }

    private void Changed(object? Sender, PropertyChangedEventArgs Event)
    {
        switch (Event.PropertyName)
        {
            case nameof(MainViewModel.SelectedClip) or nameof(MainViewModel.SelectedAnimation):
                Reload();
                break;
            case nameof(MainViewModel.PlayheadSeconds):
                Graph.MovePlayhead();
                break;
            case nameof(MainViewModel.TimelineVersion):
                Graph.InvalidateVisual();
                break;
        }
    }

    private void Reload()
    {
        TimelineClip? Clip = ViewModel.SelectedClip;
        HashSet<string> Before = [.. Channels.SelectedItems.OfType<GraphChannel>().Select(Channel => Channel.Property)];
        List<GraphChannel> Items = Clip is null ? [] : ChannelsOf(Clip);
        IEnumerable<GraphChannel> Wanted = Items.Any(Channel => Before.Contains(Channel.Property)) ? Items.Where(Channel => Before.Contains(Channel.Property))
            : Items.Any(Channel => Channel.IsAnimated) ? Items.Where(Channel => Channel.IsAnimated) : Items.Take(1);
        Listing = true;
        Channels.ItemsSource = Items;
        foreach (GraphChannel Channel in Wanted)
        {
            Channels.SelectedItems.Add(Channel);
        }

        Listing = false;
        ShowChannels();
        ClipName.Text = Clip?.Name ?? "";
    }

    private static List<GraphChannel> ChannelsOf(TimelineClip Clip)
    {
        HashSet<string> Animated = [.. Clip.Animation.Select(Key => Key.Property)];
        IEnumerable<string> Candidates = Animated
            .Concat(MainViewModel.AnimatableProperties.Where(Property => MainViewModel.Applies(Clip, Property)))
            .Concat(Clip.Effects.SelectMany(Effect => (Effect.Definition?.Parameters ?? []).Where(Parameter => !(Parameter.Format == "0" && Parameter.Minimum == 0 && Parameter.Maximum == 1)).Select(Parameter => Effect.Key(Parameter.Name))));
        return Candidates.Distinct()
            .Select(Property => new GraphChannel(Property, PropertyLabelConverter.Describe(Clip, Property), Animated.Contains(Property)))
            .OrderBy(Channel => !Channel.IsAnimated).ThenBy(Channel => Channel.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private void ChannelsChanged(object Sender, SelectionChangedEventArgs Event)
    {
        if (!Listing)
        {
            ShowChannels();
        }
    }

    private void ShowChannels()
    {
        List<GraphChannel> Items = Channels.ItemsSource as List<GraphChannel> ?? [];
        Graph.Show(Channels.SelectedItems.OfType<GraphChannel>().OrderBy(Items.IndexOf).ToList());
        ShowSelection();
    }

    private void ShowSelection()
    {
        IReadOnlyCollection<PropertyKeyframe> Keys = Graph.Selection;
        ViewModel.SelectedKeyframes.Clear();
        foreach (PropertyKeyframe Key in Keys)
        {
            ViewModel.SelectedKeyframes.Add(Key);
        }

        KeyTime.IsEnabled = KeyValue.IsEnabled = Keys.Count > 0 && !Graph.Velocity;
        if (!KeyTime.IsKeyboardFocusWithin)
        {
            KeyTime.Text = Keys.Count == 0 ? "" : Keys.Min(Key => Key.Time).ToString("0.###", CultureInfo.InvariantCulture);
        }

        if (!KeyValue.IsKeyboardFocusWithin)
        {
            KeyValue.Text = Keys.Select(Key => Key.Value.ToString("0.####", CultureInfo.InvariantCulture)).Distinct().Count() == 1 ? Keys.First().Value.ToString("0.####", CultureInfo.InvariantCulture) : "";
        }

        Picked.Text = Keys.Count switch
        {
            0 => "",
            1 => $"1 keyframe, {GraphView.Easings.First(Item => Item.Easing == Keys.First().Easing).Name.ToLowerInvariant()} to the next",
            _ => $"{Keys.Count} keyframes"
        };
    }

    private void NumberKeyDown(object Sender, KeyEventArgs Event)
    {
        if (Event.Key == Key.Enter)
        {
            Graph.Focus();
            Event.Handled = true;
        }
    }

    private void TimeCommit(object Sender, KeyboardFocusChangedEventArgs Event)
    {
        if (Graph.Selection.Count > 0 && double.TryParse(KeyTime.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double Time) && Time >= 0)
        {
            double First = Graph.Selection.Min(Key => Key.Time);
            Graph.Change(Key => Key with { Time = Key.Time - First + Time });
        }

        ShowSelection();
    }

    private void ValueCommit(object Sender, KeyboardFocusChangedEventArgs Event)
    {
        if (Graph.Selection.Count > 0 && double.TryParse(KeyValue.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double Value))
        {
            Graph.Change(Key => Key with { Value = Value });
        }

        ShowSelection();
    }

    protected override void OnKeyDown(KeyEventArgs Event)
    {
        base.OnKeyDown(Event);
        if (!Event.Handled && Keyboard.FocusedElement is not TextBox && Owner is MainWindow Main)
        {
            Event.Handled = Main.Commands.TryRun(Chord.From(Event), Main.IsEditing);
        }
    }

    private void ModeClick(object Sender, RoutedEventArgs Event) => Graph.Velocity = (string)((FrameworkElement)Sender).Tag == "Velocity";

    private void MoreEasingClick(object Sender, RoutedEventArgs Event)
    {
        Button Opener = (Button)Sender;
        Opener.ContextMenu.PlacementTarget = Opener;
        Opener.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        Opener.ContextMenu.IsOpen = true;
    }

    private void KeyHereClick(object Sender, RoutedEventArgs Event) => Graph.AddAtPlayhead();

    private void FitClick(object Sender, RoutedEventArgs Event) => Graph.Fit();

    private void CloseClick(object Sender, RoutedEventArgs Event) => Close();
}
