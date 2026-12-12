using System.Windows;
using Microsoft.Win32;
using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App;

public partial class NewProjectWindow : Window
{
    public NewProjectWindow()
    {
        InitializeComponent();
        Presets.ItemsSource = Config.PlatformPresets.Concat(ProjectPresets.All()).ToList();
        Presets.SelectedIndex = 0;
        Folder.Text = ProjectLibrary.DefaultFolder;
        ProjectName.Text = "Untitled project";
        Loaded += (_, _) =>
        {
            ProjectName.Focus();
            ProjectName.SelectAll();
        };
    }

    public ProjectState? Project { get; private set; }
    public string? FilePath { get; private set; }

    private void ChangeFolderClick(object Sender, RoutedEventArgs Event)
    {
        OpenFolderDialog Dialog = new() { Title = "Choose where to keep this project", InitialDirectory = Folder.Text };
        if (Dialog.ShowDialog(this) == true)
        {
            Folder.Text = Dialog.FolderName;
        }
    }

    private void CreateClick(object Sender, RoutedEventArgs Event)
    {
        PlatformPreset Preset = (PlatformPreset)Presets.SelectedItem;
        string Name = string.IsNullOrWhiteSpace(ProjectName.Text) ? "Untitled project" : ProjectName.Text.Trim();
        Project = Preset.FilePath is not null ? ProjectPresets.Start(Preset, Name) : new ProjectState
        {
            ProjectName = Name,
            CanvasWidth = Preset.Width,
            CanvasHeight = Preset.Height,
            FramesPerSecond = Preset.FramesPerSecond,
            VideoBitrateKbps = Preset.VideoBitrateKbps,
            AudioBitrateKbps = Preset.AudioBitrateKbps
        };
        if (Preset.FilePath is null && Preset.Height > Preset.Width)
        {
            Project.DefaultFit = FitMode.Fill;
        }

        FilePath = ProjectLibrary.UniquePath(Folder.Text, Name);
        DialogResult = true;
    }
}
