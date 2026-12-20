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
        Closed += (_, _) => Engine.EngineSettings.Current.Save();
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
            Settings.Playback.Visibility = Visibility.Collapsed;
            Settings.SafeZones.Visibility = Visibility.Collapsed;
            Project.PropertyChanged += SettingChanged;
            ViewModel.PropertyChanged += SettingChanged;
            Closed += (_, _) =>
            {
                Project.PropertyChanged -= SettingChanged;
                ViewModel.PropertyChanged -= SettingChanged;
            };
            UpdateEstimate();
        }
        else
        {
            CancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private void PresetChanged(object Sender, SelectionChangedEventArgs Event) => UpdateEstimate();

    private void SettingChanged(object? Sender, System.ComponentModel.PropertyChangedEventArgs Event) => UpdateEstimate();

    private void UpdateEstimate()
    {
        if (ViewModel is null)
        {
            return;
        }

        uint VideoKbps = (uint)Math.Max(500, Math.Round(Project.VideoBitrateKbps * ViewModel.SelectedPreset.BitrateScale));
        string Codec = Project.IsHdr && Project.VideoCodec == "H.264" ? "HEVC (HDR needs it)" : Project.VideoCodec;
        Summary.Text = string.Join("  ·  ", new[]
        {
            Project.ExportFrameRate > 0 ? Project.FormatLabel.Replace($"{Project.FramesPerSecond:0.###} fps", $"{Project.ExportFrameRate:0.###} fps") : Project.FormatLabel,
            $"{Codec}{(Project.CodecProfile != "Auto" && Codec == "H.264" ? $" {Project.CodecProfile}" : "")} ({Project.EncoderPreference}), VP9 for WebM",
            Project.IsHdr || Project.BitDepth == 10 || Codec.StartsWith("ProRes", StringComparison.Ordinal) ? "10-bit" : "8-bit",
            Codec.StartsWith("ProRes", StringComparison.Ordinal) || Codec == "DNxHR" ? "" : Project.RateControl == "Constant quality" ? $"constant quality {Project.Quality}" : $"{VideoKbps:N0} kb/s {Project.RateControl.ToLowerInvariant()}",
            $"{(Project.AudioCodec == "Auto" ? "AAC" : Project.AudioCodec)} {Project.AudioBitrateKbps} kb/s, {Project.AudioSampleRate / 1000.0:0.#} kHz {Project.ChannelLayout}",
            Project.ColorSpace,
            Project.ExportAlpha ? "with transparency" : "",
            Project.Tracks.Any(Track => Track.IsCaptions) ? $"captions {Project.CaptionExport.ToLowerInvariant()}" : "",
            ViewModel.ExportAudioCopy ? "plus a WAV of the sound" : ""
        }.Where(Part => Part.Length > 0));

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
