using System.Diagnostics;
using System.Windows;
using Sequence.App.Services;

namespace Sequence.App;

public partial class CrashWindow : Window
{
    private readonly string Log;
    private (string Title, string Body) Report;

    public const string KeptRunning = "Sequence kept running and saved a recovery copy of your project. If anything looks off, save and restart Sequence.";
    public const string ClosedLastTime = "If you had unsaved work, open the project and Sequence will offer to restore it.";

    private CrashWindow(string Log, string Heading, string Message)
    {
        InitializeComponent();
        this.Log = Log;
        this.Heading.Text = Heading;
        this.Message.Text = Message;
        ReportChanged(this, new RoutedEventArgs());
    }

    public static void Open(Window? Owner, string Log, string Heading, string Message)
    {
        CrashWindow Window = new(Log, Heading, Message);
        if (Owner is { IsVisible: true })
        {
            Window.Owner = Owner;
        }
        else
        {
            Window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Window.ShowDialog();
    }

    private void ReportChanged(object Sender, RoutedEventArgs Event)
    {
        if (Preview is null)
        {
            return;
        }

        Report = CrashReporter.Report(Log, Comment.Text, WithHardware.IsChecked == true);
        Preview.Text = $"{Report.Title}\n\n{Report.Body}";
    }

    private async void SendClick(object Sender, RoutedEventArgs Event)
    {
        SendButton.IsEnabled = false;
        SendButton.Content = "Sending…";
        string? Sent = await CrashReporter.SendAsync(Report.Title, Report.Body);
        if (Sent is not null)
        {
            Show($"Sent, thank you.{(Sent.Length > 0 ? $" You can follow it at {Sent}" : "")}");
            return;
        }

        Clipboard.SetText(Preview.Text);
        MainWindow.OpenUrl(CrashReporter.IssueUrl(Report.Title, Report.Body));
        Show("The report couldn't be sent from here, so it opened on GitHub, ready to submit. It's on your clipboard as well.");
    }

    private void Show(string Text)
    {
        Result.Inlines.Clear();
        Result.Inlines.AddRange(PromptWindow.Format(Text));
        Result.Visibility = Visibility.Visible;
        SendButton.Visibility = Visibility.Collapsed;
        CloseButton.Content = "Close";
    }

    private void LogsClick(object Sender, RoutedEventArgs Event)
    {
        Directory.CreateDirectory(CrashReporter.Folder);
        Process.Start(new ProcessStartInfo(CrashReporter.Folder) { UseShellExecute = true });
    }
}
