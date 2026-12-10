using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class ProjectSettingsWindow : Window
{
    private readonly ProjectState Project;
    private readonly MainViewModel? ViewModel;

    public ProjectSettingsWindow(ProjectState Project)
    {
        InitializeComponent();
        this.Project = Project;
        DataContext = Project;
        ExportSection.Visibility = Visibility.Collapsed;
    }

    public ProjectSettingsWindow(MainViewModel ViewModel, bool ForExport) : this(ViewModel.Project)
    {
        this.ViewModel = ViewModel;
        ExportSection.DataContext = ViewModel;
        if (ForExport)
        {
            Heading.Text = "Export settings";
            ConfirmButton.Content = "Choose where to save…";
            GeneralSection.Visibility = Visibility.Collapsed;
            ExportSection.Visibility = Visibility.Visible;
            UpdateEstimate();
        }
        else
        {
            CancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private void PresetChanged(object Sender, SelectionChangedEventArgs Event) => UpdateEstimate();

    private void UpdateEstimate()
    {
        if (ViewModel is null)
        {
            return;
        }

        if (ViewModel.SelectedPreset.Speed == ExportSpeed.Fastest
            && FfmpegExportService.CanSmartCopy(Project, Path.Combine(Path.GetTempPath(), "SequenceSmartCopy.mp4")))
        {
            Estimate.Text = "Smart copy available · no video re-encode";
            return;
        }

        uint Video = (uint)Math.Max(0, Project.VideoBitrateKbps * ViewModel.SelectedPreset.BitrateScale);
        ulong Bytes = new NativeMediaCore().EstimateOutputBytes(Project.Duration, Video, (uint)Math.Max(0, Project.AudioBitrateKbps));
        Estimate.Text = $"About {Bytes / 1_048_576.0:0} MB for {Timecode.Short(Project.Duration)}";
    }

    private void ChooseCoverClick(object Sender, RoutedEventArgs Event)
    {
        OpenFileDialog Dialog = new()
        {
            Title = "Choose a cover image",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif"
        };
        if (Dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            Project.CoverImagePath = ProjectLibrary.ImportCover(Dialog.FileName);
        }
        catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException)
        {
            PromptWindow.Ask(this, "Couldn't use that image", Exception.Message, "OK", Cancel: null);
        }
    }

    private void RemoveCoverClick(object Sender, RoutedEventArgs Event) => Project.CoverImagePath = null;

    private void ConfirmClick(object Sender, RoutedEventArgs Event)
    {
        DialogResult = true;
    }
}
