using System.Windows;
using Sequence.App.Services;

namespace Sequence.App;

public partial class UpdateWindow : Window
{
    private readonly CancellationTokenSource Cancel = new();
    private int Shown = -1;

    public UpdateWindow(UpdateRelease Release)
    {
        InitializeComponent();
        Heading.Text = $"Updating to Sequence {Release.Version}";
        Detail.Text = "Starting the download…";
        Total = Release.Installer?.Size ?? 0;
        Closed += (_, _) => Cancel.Cancel();
    }

    private long Total { get; }

    public CancellationToken Token => Cancel.Token;

    public IProgress<double> Progress => new Progress<double>(Fraction => Dispatcher.BeginInvoke(() => Show(Fraction)));

    public void Finish()
    {
        Bar.IsIndeterminate = true;
        CancelButton.IsEnabled = false;
        Detail.Text = "Sequence will close now. The installer shows its own progress, and Sequence opens again when it's done.";
    }

    private void Show(double Fraction)
    {
        int Percent = (int)(Fraction * 100);
        if (Percent == Shown)
        {
            return;
        }

        Shown = Percent;
        Bar.Value = Fraction;
        if (Fraction >= 1)
        {
            Bar.IsIndeterminate = true;
            Detail.Text = "Checking the download against GitHub's fingerprint…";
            return;
        }

        Detail.Text = Total > 0
            ? $"Downloading · {Percent}% · {Total * Fraction / 1048576:0.0} of {Total / 1048576.0:0.0} MB"
            : $"Downloading · {Percent}%";
    }

    private void CancelClick(object Sender, RoutedEventArgs Event) => Close();
}
