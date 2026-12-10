using System.Windows;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class FormatWindow : Window
{
    private readonly MainViewModel ViewModel;

    public FormatWindow(MainViewModel ViewModel)
    {
        InitializeComponent();
        this.ViewModel = ViewModel;
        DataContext = ViewModel;
        ProjectState Project = ViewModel.Project;
        Presets.SelectedItem = ViewModel.PlatformPresets.FirstOrDefault(Preset => Preset.Width == Project.CanvasWidth && Preset.Height == Project.CanvasHeight)
            ?? ViewModel.PlatformPresets[1];
    }

    private void ApplyClick(object Sender, RoutedEventArgs Event)
    {
        if (Presets.SelectedItem is not PlatformPreset Preset)
        {
            return;
        }

        FitMode? Mode = FillOption.IsChecked == true ? FitMode.Fill
            : BlurOption.IsChecked == true ? FitMode.Blur
            : FitOption.IsChecked == true ? FitMode.Fit
            : null;
        ViewModel.ApplyFormat(Preset, Mode);
        DialogResult = true;
    }
}
