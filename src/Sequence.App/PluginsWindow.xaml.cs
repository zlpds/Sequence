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

    private readonly PluginService Plugins;
    private readonly string Folder;

    public PluginsWindow(PluginService Plugins, string Folder)
    {
        InitializeComponent();
        this.Plugins = Plugins;
        this.Folder = Folder;
        List.ItemsSource = Plugins.Records.OrderBy(Record => Record.Name).Select(Record => new Row(Record)).ToList();
        Empty.Visibility = Plugins.Records.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int Loaded = Plugins.Records.Count(Record => Record.State == PluginState.Loaded);
        int Failed = Plugins.Records.Count(Record => Record.State == PluginState.Failed);
        Summary.Text = $"{Loaded} running, {Failed} failed, {Plugins.Records.Count - Loaded - Failed} turned off · plugin API {Plugins.ApiVersion}";
        ShowLog();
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
