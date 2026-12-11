using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Services;

namespace Sequence.App;

public partial class CommandPaletteWindow : Window
{
    private readonly List<EditorCommand> Available;
    private bool Leaving;

    public CommandPaletteWindow(CommandTable Commands, bool Editing)
    {
        InitializeComponent();
        Available = Commands.Commands.Where(Command => Command.Id != "palette" && (Editing || Command.Anywhere)).ToList();
        Filter();
        Loaded += (_, _) => Query.Focus();
        Closing += (_, _) => Leaving = true;
    }

    public EditorCommand? Chosen { get; private set; }

    public static IEnumerable<EditorCommand> Match(IEnumerable<EditorCommand> Commands, string Text)
    {
        string[] Words = Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Commands
            .Where(Command => Words.All(Word => $"{Command.Category} {Command.Name}".Contains(Word, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(Command => Words.Length > 0 && Command.Name.StartsWith(Words[0], StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(Command => Command.Category)
            .ThenBy(Command => Command.Name);
    }

    private void Filter()
    {
        List<EditorCommand> Found = Match(Available, Query.Text).ToList();
        Results.ItemsSource = Found;
        Results.SelectedIndex = Found.Count > 0 ? 0 : -1;
        Nothing.Visibility = Found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void QueryChanged(object Sender, TextChangedEventArgs Event) => Filter();

    private void QueryKeyDown(object Sender, KeyEventArgs Event)
    {
        int Count = Results.Items.Count;
        switch (Event.Key)
        {
            case Key.Down when Count > 0:
                Results.SelectedIndex = (Results.SelectedIndex + 1) % Count;
                Results.ScrollIntoView(Results.SelectedItem);
                break;
            case Key.Up when Count > 0:
                Results.SelectedIndex = (Results.SelectedIndex + Count - 1) % Count;
                Results.ScrollIntoView(Results.SelectedItem);
                break;
            case Key.Enter:
                Run();
                break;
            case Key.Escape:
                Leave();
                break;
            default:
                return;
        }

        Event.Handled = true;
    }

    private void ResultsDoubleClick(object Sender, MouseButtonEventArgs Event) => Run();

    private void Run()
    {
        if (Results.SelectedItem is not EditorCommand Command)
        {
            return;
        }

        Chosen = Command;
        Leave();
        if (Command.CanRun?.Invoke() != false)
        {
            Owner?.Dispatcher.BeginInvoke(Command.Run);
        }
    }

    private void Leave()
    {
        if (!Leaving)
        {
            Leaving = true;
            Close();
        }
    }

    private void WindowDeactivated(object? Sender, EventArgs Event) => Leave();
}
