using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class QuickOpenWindow : Window
{
    private readonly MainViewModel Viewer = new();
    private readonly PlaybackEngine Engine;
    private readonly MainWindow? Host;

    public QuickOpenWindow(MediaAsset Asset, MainWindow? Host)
    {
        InitializeComponent();
        this.Host = Host;
        this.Asset = Asset;
        Viewer.Project.CanvasWidth = Math.Max(16, Asset.Width);
        Viewer.Project.CanvasHeight = Math.Max(16, Asset.Height);
        Viewer.Project.FramesPerSecond = Asset.FramesPerSecond > 0 ? Asset.FramesPerSecond : 30;
        Viewer.SelectedAsset = Asset;
        Viewer.SourceMode = true;
        DataContext = Viewer;
        Engine = new PlaybackEngine(Viewer, Screen);
        Screen.Width = Viewer.Project.CanvasWidth;
        Screen.Height = Viewer.Project.CanvasHeight;
        Heading.Text = Asset.Name;
        Facts.Text = $"{Asset.Width} × {Asset.Height}  ·  {Asset.FramesPerSecond:0.##} fps  ·  {Asset.VideoCodec.ToUpperInvariant()}  ·  {Timecode.Short(Asset.Duration)}";
        Scrubber.Maximum = Math.Max(0.01, Viewer.ViewerDuration);
        AddButton.Visibility = Host?.IsEditing == true ? Visibility.Visible : Visibility.Collapsed;
        Viewer.PropertyChanged += Changed;
        Marks.SizeChanged += (_, _) => ShowMarks();
        Closed += (_, _) =>
        {
            Viewer.PropertyChanged -= Changed;
            Engine.Dispose();
        };
        Loaded += (_, _) =>
        {
            Engine.Refresh();
            ShowMarks();
        };
    }

    public MediaAsset Asset { get; }

    public (double In, double Out) Marked => (Asset.MarkIn ?? 0, Asset.MarkOut ?? Asset.Duration);

    public void Mark(double In, double Out)
    {
        (Asset.MarkIn, Asset.MarkOut) = (In, Out);
        ShowMarks();
    }

    private void Changed(object? Sender, PropertyChangedEventArgs Event)
    {
        if (Event.PropertyName is nameof(MainViewModel.IsPlaying))
        {
            PlayButton.Content = Viewer.IsPlaying ? "\uE769" : "\uE768";
        }
    }

    private void ShowMarks()
    {
        (double In, double Out) = Marked;
        double Length = Math.Max(0.01, Asset.Duration);
        System.Windows.Controls.Canvas.SetLeft(MarkedSpan, Marks.ActualWidth * In / Length);
        MarkedSpan.Width = Math.Max(2, Marks.ActualWidth * (Out - In) / Length);
        Range.Text = $"{Timecode.Short(In)} – {Timecode.Short(Out)}  ({Out - In:0.0} s)";
    }

    private void WindowKeyDown(object Sender, KeyEventArgs Event)
    {
        double Frame = 1 / Math.Max(1, Viewer.Project.FramesPerSecond);
        switch (Event.Key)
        {
            case Key.Space: Engine.Toggle(); break;
            case Key.J: Engine.Shuttle(-1); break;
            case Key.K: Engine.Pause(); break;
            case Key.L: Engine.Shuttle(1); break;
            case Key.I: Viewer.MarkSource(true); ShowMarks(); break;
            case Key.O: Viewer.MarkSource(false); ShowMarks(); break;
            case Key.Left: Engine.Pause(); Viewer.ViewerTime -= Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : Frame; break;
            case Key.Right: Engine.Pause(); Viewer.ViewerTime += Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : Frame; break;
            case Key.Home: Viewer.ViewerTime = 0; break;
            case Key.End: Viewer.ViewerTime = Viewer.ViewerDuration; break;
            case Key.Escape: Close(); break;
            default: return;
        }

        Event.Handled = true;
    }

    private void PlayClick(object Sender, RoutedEventArgs Event) => Engine.Toggle();

    private async void SaveTrimClick(object Sender, RoutedEventArgs Event)
    {
        Engine.Pause();
        SaveFileDialog Dialog = new()
        {
            Title = "Save trimmed copy",
            FileName = $"{Path.GetFileNameWithoutExtension(Asset.FilePath)} trimmed{Path.GetExtension(Asset.FilePath)}",
            InitialDirectory = Path.GetDirectoryName(Asset.FilePath),
            Filter = $"Same as the original|*{Path.GetExtension(Asset.FilePath)}"
        };
        if (Dialog.ShowDialog(this) != true)
        {
            return;
        }

        (double In, double Out) = Marked;
        Status.Text = "Saving the trim…";
        try
        {
            System.Diagnostics.Stopwatch Timer = System.Diagnostics.Stopwatch.StartNew();
            string How = await QuickTrim.SaveAsync(Asset, In, Out, Dialog.FileName, new Progress<double>(Value => Status.Text = $"Saving the trim… {Value:P0}"), CancellationToken.None);
            Status.Text = $"Saved {Path.GetFileName(Dialog.FileName)} in {Timer.Elapsed.TotalSeconds:0.0} s · {How}";
        }
        catch (Exception Error) when (Error is InvalidOperationException or IOException or FileNotFoundException)
        {
            Status.Text = $"The trim wasn't saved: {Error.Message}";
        }
    }

    private async void NewProjectClick(object Sender, RoutedEventArgs Event)
    {
        Engine.Pause();
        if (Host is not null && await Host.StartProjectFromAsync(Asset, Marked.In, Marked.Out))
        {
            Close();
        }
    }

    private async void AddClick(object Sender, RoutedEventArgs Event)
    {
        Engine.Pause();
        if (Host is not null)
        {
            await Host.AddClipToProjectAsync(Asset, Marked.In, Marked.Out);
            Close();
        }
    }

    private void CloseClick(object Sender, RoutedEventArgs Event) => Close();
}
