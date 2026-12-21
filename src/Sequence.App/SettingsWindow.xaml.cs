using System.Windows;
using System.Windows.Controls;
using Sequence.App.Services;

namespace Sequence.App;

public partial class SettingsWindow : Window
{
    private readonly UpdateService Updates;
    private readonly CommandTable Commands;

    public SettingsWindow(UpdateService Updates, CommandTable Commands)
    {
        InitializeComponent();
        this.Updates = Updates;
        this.Commands = Commands;
        Theme.SelectedItem = ThemeService.Current;
        AutomaticUpdates.IsChecked = Updates.CheckAutomatically;
        CardHint.Text = $"For computers with two, such as most gaming laptops. {(Engine.Gpu.IsReady ? $"Sequence is on {Engine.Gpu.AdapterName} now. " : "")}Takes effect when Sequence restarts.";
        string Card = Engine.EngineSettings.Current.GraphicsCard;
        Closed += (_, _) =>
        {
            Engine.EngineSettings.Current.Save();
            if (Engine.EngineSettings.Current.GraphicsCard != Card && Environment.ProcessPath is { } Program)
            {
                Engine.Gpu.PickCard(Program, Engine.EngineSettings.Current.GraphicsCard, Changed: true);
            }
        };
    }

    private void ThemeChanged(object Sender, SelectionChangedEventArgs Event)
    {
        if (IsLoaded && Theme.SelectedItem is string Name)
        {
            ThemeService.Apply(Name);
        }
    }

    private void AutomaticUpdatesClick(object Sender, RoutedEventArgs Event) => Updates.SetCheckAutomatically(AutomaticUpdates.IsChecked == true);

    private void ShortcutsClick(object Sender, RoutedEventArgs Event) => new KeyboardShortcutsWindow(Commands) { Owner = this }.ShowDialog();

    private void DoneClick(object Sender, RoutedEventArgs Event) => Close();
}
