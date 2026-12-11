using System.Windows;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class VersionsWindow : Window
{
    private readonly ProjectService Projects;
    private readonly MainViewModel ViewModel;

    public VersionsWindow(ProjectService Projects, MainViewModel ViewModel)
    {
        InitializeComponent();
        this.Projects = Projects;
        this.ViewModel = ViewModel;
        Refresh();
    }

    private void Refresh()
    {
        IReadOnlyList<ProjectService.Backup> Backups = Projects.ListBackups();
        List.ItemsSource = Backups;
        Empty.Visibility = Backups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void SaveVersionClick(object Sender, RoutedEventArgs Event)
    {
        try
        {
            await Projects.SaveVersionAsync(ViewModel.Project, "");
            Refresh();
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            PromptWindow.Ask(this, "Couldn't save a version", Error.Message, "OK", Cancel: null);
        }
    }

    private void RestoreClick(object Sender, RoutedEventArgs Event)
    {
        ProjectService.Backup Backup = (ProjectService.Backup)((FrameworkElement)Sender).DataContext;
        try
        {
            ViewModel.RestoreVersion(ProjectService.Deserialize(File.ReadAllText(Backup.FilePath)), $"{Backup.Title.ToLowerInvariant()} from {Backup.When:MMM d, h:mm tt}");
            Close();
        }
        catch (Exception Error) when (Error is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            PromptWindow.Ask(this, "Couldn't open that version", Error.Message, "OK", Cancel: null);
        }
    }
}
