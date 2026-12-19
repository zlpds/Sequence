using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Sequence.App.Services;

namespace Sequence.App;

public partial class PluginsWindow : Window
{
    private sealed record Row(PluginRecord Record)
    {
        public string Name => Record.Name;
        public string Version => Record.Version;
        public string Description => Record.Description;
        public bool Enabled => Record.Enabled;
        public string Detail => string.Join(" · ", new[] { Record.Author.Length > 0 ? $"By {Record.Author}" : "", Record.FileName, Record.Message }.Where(Part => Part.Length > 0));
    }

    public sealed class Extra(BuiltIn Item) : Models.ObservableObject
    {
        public BuiltIn Item { get; } = Item;
        public string Action => Item.Action;
        public string ActionName => $"{Item.Action} {Item.Name}";
        public bool Ready => !Item.Busy && (Item.Installed || Item.CanInstall);
        public Visibility ConnectVisibility => Item.Id == BuiltIns.Mcp && Item.Installed ? Visibility.Visible : Visibility.Collapsed;

        public void Refresh()
        {
            Item.Refresh();
            OnPropertyChanged(nameof(Action));
            OnPropertyChanged(nameof(ActionName));
            OnPropertyChanged(nameof(Ready));
            OnPropertyChanged(nameof(ConnectVisibility));
        }
    }

    private readonly PluginService Plugins;
    private readonly string Folder;
    private readonly BuiltIns Built;

    public PluginsWindow(PluginService Plugins, string Folder)
    {
        InitializeComponent();
        this.Plugins = Plugins;
        this.Folder = Folder;
        Built = new BuiltIns(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Folder))!, Plugins);
        BuiltList.ItemsSource = Built.Items.Select(Item => new Extra(Item)).ToList();
        ShowPlugins();
    }

    private void ShowPlugins()
    {
        List.ItemsSource = Plugins.Records.OrderBy(Record => Record.Name).Select(Record => new Row(Record)).ToList();
        Empty.Visibility = Plugins.Records.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int Loaded = Plugins.Records.Count(Record => Record.State == PluginState.Loaded);
        int Failed = Plugins.Records.Count(Record => Record.State == PluginState.Failed);
        Summary.Text = $"{Loaded} running, {Failed} failed, {Plugins.Records.Count - Loaded - Failed} turned off · plugin API {Plugins.ApiVersion}";
        ShowLog();
    }

    private async void BuiltClick(object Sender, RoutedEventArgs Event)
    {
        if (Sender is not FrameworkElement { DataContext: Extra Row })
        {
            return;
        }

        BuiltIn Item = Row.Item;
        if (Item.Installed)
        {
            if (Item.Id == BuiltIns.Speech && PromptWindow.Ask(this, "Remove speech to text?", $"This frees {Item.SizeLabel}. Transcripts you've already made stay, and you can download it again here.", "Remove") != PromptChoice.Primary)
            {
                return;
            }

            Built.Remove(Item);
            Item.Status = Item.Installed ? "Removed. It finishes clearing out the next time Sequence starts." : "";
        }
        else
        {
            Item.Busy = true;
            Row.Refresh();
            try
            {
                await Built.InstallAsync(Item, new Progress<string>(Text => Item.Status = Text), CancellationToken.None);
                Item.Status = "";
            }
            catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or InvalidDataException)
            {
                Item.Status = $"Couldn't install it: {Error.Message}";
            }
            finally
            {
                Item.Busy = false;
            }
        }

        Row.Refresh();
        ShowPlugins();
    }

    private async void ConnectClick(object Sender, RoutedEventArgs Event)
    {
        if (Plugins.Commands.FirstOrDefault(Command => Command.Id == "sequence.mcp.connect") is { } Connect)
        {
            await Connect.ExecuteAsync(new Dictionary<string, string>(), CancellationToken.None);
        }
    }

    private void ShowLog()
    {
        IReadOnlyList<string> Lines = Plugins.Log;
        LogSection.Visibility = Lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LogText.Text = string.Join(Environment.NewLine, Lines);
        LogText.ScrollToEnd();
    }

    private void EnabledChanged(object Sender, RoutedEventArgs Event)
    {
        if (Sender is CheckBox { DataContext: Row Row } Box)
        {
            Plugins.SetEnabled(Row.Record, Box.IsChecked == true);
            ShowLog();
        }
    }

    private void OpenFolderClick(object Sender, RoutedEventArgs Event)
    {
        Directory.CreateDirectory(Folder);
        Process.Start(new ProcessStartInfo(Folder) { UseShellExecute = true });
    }
}
