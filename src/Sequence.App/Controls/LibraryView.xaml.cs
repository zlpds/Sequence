using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.Controls;

public partial class LibraryView : UserControl
{
    private readonly ObservableCollection<LibraryEntry> Entries = [];
    private readonly ICollectionView View;
    private ProjectService Projects = new();
    private int Refreshes;

    public LibraryView()
    {
        InitializeComponent();
        View = CollectionViewSource.GetDefaultView(Entries);
        View.Filter = Item => Item is LibraryEntry Entry && Entry.Name.Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase);
        Cards.ItemsSource = View;
    }

    public event Action<LibraryEntry>? OpenRequested;
    public event Action? NewRequested;
    public event Action? BrowseRequested;

    public async void Refresh(ProjectService Projects)
    {
        this.Projects = Projects;
        int Generation = ++Refreshes;
        List<LibraryEntry> Loaded = await Task.Run(() => ProjectLibrary.Load(Projects));
        if (Generation != Refreshes)
        {
            return;
        }

        Entries.Clear();
        foreach (LibraryEntry Entry in Loaded)
        {
            Entries.Add(Entry);
        }

        string Count = Entries.Count switch
        {
            0 => "",
            1 => "1 project · ",
            _ => $"{Entries.Count} projects · "
        };
        Summary.Text = $"{Count}New projects are kept in {ProjectLibrary.DefaultFolder}";
        UpdateEmptyState();
    }

    private void ChangeFolderClick(object Sender, RoutedEventArgs Event)
    {
        OpenFolderDialog Dialog = new() { Title = "Choose where to keep new projects", InitialDirectory = ProjectLibrary.DefaultFolder };
        if (Dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            ProjectLibrary.Keep(Entries.Select(Entry => Entry.FilePath));
            EngineSettings.Current.ProjectsFolder = Dialog.FolderName;
            EngineSettings.Current.Save();
            Refresh(Projects);
        }
    }

    private void UpdateEmptyState()
    {
        bool Empty = Entries.Count == 0;
        EmptyState.Visibility = Empty ? Visibility.Visible : Visibility.Collapsed;
        NoMatches.Visibility = !Empty && View.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchChanged(object Sender, TextChangedEventArgs Event)
    {
        View.Refresh();
        UpdateEmptyState();
    }

    private void NewClick(object Sender, RoutedEventArgs Event) => NewRequested?.Invoke();

    private void BrowseClick(object Sender, RoutedEventArgs Event) => BrowseRequested?.Invoke();

    private void CardClick(object Sender, MouseButtonEventArgs Event) => OpenRequested?.Invoke(EntryOf(Sender));

    private void OpenMenuClick(object Sender, RoutedEventArgs Event) => OpenRequested?.Invoke(EntryOf(Sender));

    private void SettingsClick(object Sender, RoutedEventArgs Event) => _ = EditSettingsAsync(EntryOf(Sender));

    private void SettingsMenuClick(object Sender, RoutedEventArgs Event) => _ = EditSettingsAsync(EntryOf(Sender));

    private void ShowInFolderClick(object Sender, RoutedEventArgs Event)
    {
        Process.Start("explorer.exe", $"/select,\"{EntryOf(Sender).FilePath}\"");
    }

    private void DiscardAutosaveClick(object Sender, RoutedEventArgs Event)
    {
        LibraryEntry Entry = EntryOf(Sender);
        if (PromptWindow.Ask(Window.GetWindow(this), $"Throw away the unsaved changes to {Entry.Name}?",
                "The project goes back to how it was when you last saved it.", "Discard changes") == PromptChoice.Primary)
        {
            Projects.DiscardRecovery(Entry.FilePath);
            Refresh(Projects);
        }
    }

    private void DeleteClick(object Sender, RoutedEventArgs Event)
    {
        LibraryEntry Entry = EntryOf(Sender);
        if (PromptWindow.Ask(Window.GetWindow(this), $"Move {Entry.Name} to the Recycle Bin?",
                "Only the project file goes. Your media stays where it is.", "Move to Recycle Bin") != PromptChoice.Primary)
        {
            return;
        }

        try
        {
            FileSystem.DeleteFile(Entry.FilePath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            Projects.DiscardRecovery(Entry.FilePath);
            ProjectLibrary.Remove(Entry.FilePath);
        }
        catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            PromptWindow.Ask(Window.GetWindow(this), "Couldn't delete that project", Exception.Message, "OK", Cancel: null);
        }

        Refresh(Projects);
    }

    private async Task EditSettingsAsync(LibraryEntry Entry)
    {
        try
        {
            ProjectState Project = ProjectService.Deserialize(await File.ReadAllTextAsync(Entry.FilePath));
            if (new ProjectSettingsWindow(Project) { Owner = Window.GetWindow(this) }.ShowDialog() != true)
            {
                return;
            }

            await ProjectService.WriteAtomicAsync(Entry.FilePath, ProjectService.Serialize(Project));
            if (Entry.HasAutosave)
            {
                string Recovery = Projects.RecoveryFor(Entry.FilePath);
                ProjectState Autosaved = ProjectService.Deserialize(await File.ReadAllTextAsync(Recovery));
                Project.CopySettingsTo(Autosaved);
                await ProjectService.WriteAtomicAsync(Recovery, ProjectService.Serialize(Autosaved));
            }
        }
        catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            PromptWindow.Ask(Window.GetWindow(this), "Couldn't change that project", Exception.Message, "OK", Cancel: null);
        }

        Refresh(Projects);
    }

    private static LibraryEntry EntryOf(object Sender) => (LibraryEntry)((FrameworkElement)Sender).DataContext;
}
