using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Services;

namespace Sequence.App;

public partial class KeyboardShortcutsWindow : Window
{
    private readonly CommandTable Commands;
    private EditorCommand? Capturing;
    private bool Loading = true;

    public KeyboardShortcutsWindow(CommandTable Commands)
    {
        InitializeComponent();
        this.Commands = Commands;
        Preset.ItemsSource = CommandTable.PresetNames;
        Preset.SelectedItem = Commands.Preset;
        Loading = false;
        Refresh();
    }

    public string? LastConflict { get; private set; }

    public void Assign(EditorCommand Command, Chord Chord)
    {
        EditorCommand? Previous = Commands.Bind(Command, Chord);
        LastConflict = Previous is null ? null : $"{Chord} was {Previous.Name}. It now runs {Command.Name}, and {Previous.Name} has {(Previous.Bindings.Count == 0 ? "no shortcut" : Previous.Shortcut)}.";
        Notice.Text = LastConflict ?? $"{Command.Name} is now {Chord}.";
        Refresh();
    }

    private void Refresh()
    {
        List.ItemsSource = null;
        List.ItemsSource = CommandPaletteWindow.Match(Commands.Commands, Search.Text).ToList();
    }

    private void WindowKeyDown(object Sender, KeyEventArgs Event)
    {
        if (Capturing is null)
        {
            return;
        }

        Event.Handled = true;
        Chord Pressed = Chord.From(Event);
        if (Pressed.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
        {
            return;
        }

        EditorCommand Command = Capturing;
        Capturing = null;
        if (Pressed == new Chord(Key.Escape, ModifierKeys.None))
        {
            Notice.Text = "Left as it was.";
            return;
        }

        Assign(Command, Pressed);
    }

    private void BindClick(object Sender, RoutedEventArgs Event)
    {
        Capturing = (EditorCommand)((FrameworkElement)Sender).DataContext;
        Notice.Text = $"Press the new shortcut for {Capturing.Name}. Esc cancels.";
        ((Button)Sender).Content = "Press keys…";
    }

    private void ClearClick(object Sender, RoutedEventArgs Event)
    {
        EditorCommand Command = (EditorCommand)((FrameworkElement)Sender).DataContext;
        Commands.Clear(Command);
        Notice.Text = $"{Command.Name} has no shortcut now.";
        Refresh();
    }

    private void PresetChanged(object Sender, SelectionChangedEventArgs Event)
    {
        if (!Loading && Preset.SelectedItem is string Name && Name != Commands.Preset)
        {
            Commands.UsePreset(Name);
            Notice.Text = $"Using the {Name} layout.";
            Refresh();
        }
    }

    private void ResetClick(object Sender, RoutedEventArgs Event)
    {
        Commands.UsePreset(Commands.Preset);
        Notice.Text = $"Back to the {Commands.Preset} layout.";
        Refresh();
    }

    private void SearchChanged(object Sender, TextChangedEventArgs Event) => Refresh();

    private void DoneClick(object Sender, RoutedEventArgs Event) => Close();
}
