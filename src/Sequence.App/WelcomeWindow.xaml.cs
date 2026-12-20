using System.Windows;
using System.Windows.Controls;
using Sequence.App.Engine;
using Sequence.App.Services;

namespace Sequence.App;

public partial class WelcomeWindow : Window
{
    private readonly CommandTable Commands;
    private bool Finished;

    public WelcomeWindow(CommandTable Commands)
    {
        InitializeComponent();
        this.Commands = Commands;
        foreach (string Name in CommandTable.PresetNames)
        {
            Layouts.Children.Add(new RadioButton { Content = Name, GroupName = "Layout", Style = (Style)FindResource("Segment"), IsChecked = Name == Commands.Preset });
        }

        Closed += (_, _) =>
        {
            EngineSettings.Current.Welcomed = true;
            EngineSettings.Current.Save();
        };
    }

    public string Layout => Layouts.Children.OfType<RadioButton>().FirstOrDefault(Button => Button.IsChecked == true)?.Content as string ?? CommandTable.PresetNames[0];

    private async void StartClick(object Sender, RoutedEventArgs Event)
    {
        if (Finished)
        {
            Close();
            return;
        }

        if (Layout != Commands.Preset)
        {
            Commands.UsePreset(Layout);
        }

        if (Tune.IsChecked != true)
        {
            Close();
            return;
        }

        StartButton.IsEnabled = SkipButton.IsEnabled = false;
        Working.Visibility = Visibility.Visible;
        PlaybackTuner.Choice Picked = await PlaybackTuner.RunAsync();
        WorkingText.Text = PlaybackTuner.Describe(Picked);
        Spinner.Visibility = Visibility.Collapsed;
        StartButton.Content = "Done";
        StartButton.IsEnabled = true;
        Finished = true;
    }
}
