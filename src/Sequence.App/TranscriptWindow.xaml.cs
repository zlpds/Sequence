using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.App;

public sealed class TranscriptLine(Cue Heard, string Text) : ObservableObject
{
    public Cue Heard { get; } = Heard;

    public string Time => $"{Clock(Heard.Start)} – {Clock(Heard.End)}";

    public string Text
    {
        get;
        set => SetField(ref field, value);
    } = Text;

    public bool Edited => Text != Heard.Text;

    private static string Clock(double Seconds) => TimeSpan.FromSeconds(Math.Max(0, Seconds)).ToString(Seconds >= 3600 ? @"h\:mm\:ss\.f" : @"m\:ss\.f", CultureInfo.InvariantCulture);
}

public partial class TranscriptWindow : Window
{
    private readonly MainViewModel ViewModel;
    private readonly List<(int From, int To, SpokenWord Word)> Spans = [];
    private CancellationTokenSource? Running;
    private bool Filling;
    private List<TimelineClip>? Scope;
    private (double From, double To) ScopeRange = (0, double.MaxValue);

    public ObservableCollection<TranscriptLine> Lines { get; } = [];

    public TranscriptWindow(MainViewModel ViewModel)
    {
        InitializeComponent();
        this.ViewModel = ViewModel;
        DataContext = ViewModel;
        LineList.ItemsSource = Lines;
        System.Windows.Data.CollectionViewSource.GetDefaultView(Lines).Filter = Item => Find.Text.Trim().Length == 0 || ((TranscriptLine)Item).Text.Contains(Find.Text.Trim(), StringComparison.OrdinalIgnoreCase);
        Model.ItemsSource = Config.SpeechModels;
        Model.SelectedIndex = 0;
        Spoken.ItemsSource = Config.SpeechLanguages;
        Spoken.SelectedIndex = 0;
        Pause.ItemsSource = Config.PauseChoices;
        Pause.SelectedIndex = 1;
        if (ViewModel.SpeechClips() is { Count: > 0 } Chosen)
        {
            Scope = Chosen;
            ScopeRange = ViewModel.SpeechRange;
        }

        (Scope is null ? ScopeAll : ScopeClips).IsChecked = true;
        ScopeClips.IsEnabled = Scope is not null;
        ViewModel.PropertyChanged += Changed;
        Closed += (_, _) =>
        {
            ViewModel.PropertyChanged -= Changed;
            Running?.Cancel();
        };
        Loaded += (_, _) => Fill();
    }

    private bool ShowingClips => ScopeClips.IsChecked == true && Scope is not null;

    private void Changed(object? Sender, PropertyChangedEventArgs Event)
    {
        if (Event.PropertyName is nameof(MainViewModel.TimelineVersion) or nameof(MainViewModel.Project))
        {
            Fill();
        }
        else if (Event.PropertyName is nameof(MainViewModel.SelectedClip) && Running is null)
        {
            ShowTarget();
        }
    }

    private void ShowTarget()
    {
        List<TimelineClip> Chosen = ViewModel.SpeechClips();
        (double From, double To) = ViewModel.SpeechRange;
        string Range = To < double.MaxValue ? $", only between {Timecode.Short(From)} and {Timecode.Short(To)} (the marked range)" : "";
        Target.Text = Chosen.Count == 0
            ? "Select the clips with speech on the timeline, then press Transcribe selected clips."
            : $"Will transcribe {(Chosen.Count == 1 ? Chosen[0].Name : $"{Chosen.Count} selected clips")}{Range}.";
        Listen.IsEnabled = Chosen.Count > 0;
    }

    private void Fill()
    {
        ShowTarget();
        List<SpokenWord> Heard = ShowingClips ? ViewModel.TimelineWords(Scope, ScopeRange.From, ScopeRange.To) : ViewModel.TimelineWords();
        StringBuilder Text = new();
        Spans.Clear();
        for (int Index = 0; Index < Heard.Count; Index++)
        {
            if (Index > 0)
            {
                Text.Append(Heard[Index].Start - Heard[Index - 1].End > 1.5 ? "\n\n" : " ");
            }

            Spans.Add((Text.Length, Text.Length + Heard[Index].Text.Length, Heard[Index]));
            Text.Append(Heard[Index].Text);
        }

        Filling = true;
        int Caret = Words.CaretIndex;
        double Scroll = Words.VerticalOffset;
        Words.Text = Text.ToString();
        Words.CaretIndex = Math.Min(Caret, Words.Text.Length);
        Words.ScrollToVerticalOffset(Scroll);
        Filling = false;

        Dictionary<string, string> Edits = Lines.Where(Line => Line.Edited).GroupBy(Line => Line.Heard.Text).ToDictionary(Group => Group.Key, Group => Group.First().Text);
        Lines.Clear();
        foreach (Cue Cue in Transcriber.Lines(Heard))
        {
            Lines.Add(new TranscriptLine(Cue, Edits.GetValueOrDefault(Cue.Text, Cue.Text)));
        }

        Empty.Text = Heard.Count > 0 ? ""
            : ShowingClips ? "Nothing has been transcribed in these clips yet. Press Transcribe selected clips."
            : "Select the clips with speech on the timeline and press Transcribe selected clips. The first run downloads a 69 MB speech model; after that everything works offline.";
        Empty.Visibility = Heard.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Summary.Text = Heard.Count == 0 ? "" : $"{Lines.Count} lines, {Heard.Count} words{(ShowingClips ? "" : " on the timeline")}";
        AddCaptions.IsEnabled = Lines.Count > 0;
        Help.Text = TextTab.IsChecked == true
            ? "Click a word to jump there. Select words and press Delete to cut them from every track and close the gap. Ctrl+Z undoes it."
            : "Click a time to jump there. Edit a line's words before adding it, or clear a line to leave it out. Transcribing a clip again replaces its lines.";
    }

    private void ViewChanged(object Sender, RoutedEventArgs Event)
    {
        if (Words is null)
        {
            return;
        }

        bool Text = TextTab.IsChecked == true;
        Words.Visibility = Text ? Visibility.Visible : Visibility.Collapsed;
        LineList.Visibility = Text ? Visibility.Collapsed : Visibility.Visible;
        CutWords.Visibility = Text ? Visibility.Visible : Visibility.Collapsed;
        Fill();
    }

    private void FindChanged(object Sender, TextChangedEventArgs Event) => System.Windows.Data.CollectionViewSource.GetDefaultView(Lines).Refresh();

    private void FindKeyDown(object Sender, KeyEventArgs Event)
    {
        string Wanted = Find.Text.Trim();
        if (Event.Key != Key.Enter || Wanted.Length == 0)
        {
            return;
        }

        Event.Handled = true;
        int From = Words.SelectionLength > 0 ? Words.SelectionStart + 1 : Words.CaretIndex;
        int At = Words.Text.IndexOf(Wanted, Math.Min(From, Words.Text.Length), StringComparison.OrdinalIgnoreCase) is >= 0 and var Next ? Next : Words.Text.IndexOf(Wanted, StringComparison.OrdinalIgnoreCase);
        if (At < 0)
        {
            ViewModel.Status = $"\u201c{Wanted}\u201d isn't in the transcript";
            return;
        }

        Words.Select(At, Wanted.Length);
        if (Spans.LastOrDefault(Span => Span.From <= At) is { Word: { } Word })
        {
            ViewModel.PlayheadSeconds = Word.Start;
        }
    }

    private void ScopeChanged(object Sender, RoutedEventArgs Event)
    {
        if (IsLoaded)
        {
            Fill();
        }
    }

    private void JumpClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).Tag is TranscriptLine Line)
        {
            ViewModel.PlayheadSeconds = Line.Heard.Start;
        }
    }

    private void LineFocused(object Sender, KeyboardFocusChangedEventArgs Event)
    {
        if (((FrameworkElement)Sender).Tag is TranscriptLine Line)
        {
            LineList.SelectedItem = Line;
            ViewModel.PlayheadSeconds = Line.Heard.Start;
        }
    }

    private void CutLineClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).Tag is TranscriptLine Line)
        {
            ViewModel.CutSpeech([(Line.Heard.Start, Line.Heard.End)]);
        }
    }

    private List<SpokenWord> Picked()
    {
        int From = Words.SelectionStart;
        int To = From + Words.SelectionLength;
        return [.. Spans.Where(Span => Span.To > From && Span.From < To).Select(Span => Span.Word)];
    }

    private void WordsSelectionChanged(object Sender, RoutedEventArgs Event)
    {
        if (Filling)
        {
            return;
        }

        CutWords.IsEnabled = Words.SelectionLength > 0;
        if (Words.SelectionLength == 0 && Spans.FirstOrDefault(Span => Span.To >= Words.CaretIndex) is { Word: { } Word })
        {
            ViewModel.PlayheadSeconds = Word.Start;
        }
    }

    private void WordsKeyDown(object Sender, KeyEventArgs Event)
    {
        if (Event.Key is Key.Delete or Key.Back && Words.SelectionLength > 0)
        {
            CutClick(Sender, Event);
            Event.Handled = true;
        }
    }

    private void CutClick(object Sender, RoutedEventArgs Event)
    {
        List<SpokenWord> Chosen = Picked();
        if (Chosen.Count > 0)
        {
            ViewModel.CutSpeech([(Chosen[0].Start, Chosen[^1].End)]);
        }
    }

    private void PausesClick(object Sender, RoutedEventArgs Event)
    {
        List<(double From, double To)> Gaps = ViewModel.Pauses((double)Pause.SelectedItem);
        if (Gaps.Count == 0)
        {
            ViewModel.Status = "There are no pauses that long in the transcript";
            return;
        }

        ViewModel.CutSpeech(Gaps);
    }

    private void CaptionsClick(object Sender, RoutedEventArgs Event)
    {
        ViewModel.CaptionLines([.. Lines.Select(Line => Line.Heard with { Text = Line.Text })], Karaoke.IsChecked == true);
        Tell("\uE73E", ViewModel.Status, -2);
    }

    private void Tell(string Icon, string Text, double Fraction)
    {
        Feedback.Visibility = Visibility.Visible;
        StepIcon.Text = Icon;
        Step.Text = Text;
        Bar.Visibility = Fraction < -1 ? Visibility.Collapsed : Visibility.Visible;
        Bar.IsIndeterminate = Fraction is < 0 and >= -1;
        Bar.Value = Math.Clamp(Fraction, 0, 1);
    }

    private async void TranscribeClick(object Sender, RoutedEventArgs Event)
    {
        SpeechModel Chosen = (SpeechModel)Model.SelectedItem;
        List<TimelineClip> Clips = ViewModel.SpeechClips();
        if (Clips.Count == 0)
        {
            Tell("\uE7BA", "Select the clips with speech in them on the timeline first.", -2);
            return;
        }

        long Needed = Transcriber.MissingBytes(Chosen);
        if (Needed > Config.AskBeforeDownloadBytes && PromptWindow.Ask(this, $"Download {Needed / 1_000_000} MB?",
            $"The {Chosen.Name.ToLowerInvariant()} speech model downloads once. After that, transcription runs on this computer and nothing is uploaded.", "Download") != PromptChoice.Primary)
        {
            return;
        }

        Running = new CancellationTokenSource();
        Listen.Visibility = Visibility.Collapsed;
        Cancel.Visibility = Visibility.Visible;
        Model.IsEnabled = Spoken.IsEnabled = English.IsEnabled = false;
        Stopwatch Clock = Stopwatch.StartNew();
        Tell("\uE916", "Getting ready…", -1);
        StepLeft.Text = "";
        Progress<SpeechStep> Report = new(Step =>
        {
            Tell("\uE916", Step.Text, Step.Fraction);
            double Elapsed = Clock.Elapsed.TotalSeconds;
            StepLeft.Text = Step.Fraction is > 0.05 and < 1 && Elapsed > 3 ? $"about {Math.Max(1, Elapsed * (1 - Step.Fraction) / Step.Fraction):0} s left" : "";
        });
        try
        {
            int Count = await ViewModel.TranscribeAsync(Chosen, ((SpeechLanguage)Spoken.SelectedItem).Code, Report, Running.Token, English.IsChecked == true);
            Scope = Clips;
            ScopeRange = ViewModel.SpeechRange;
            ScopeClips.IsEnabled = true;
            ScopeClips.IsChecked = true;
            LinesTab.IsChecked = true;
            Fill();
            Tell(Count == 0 ? "\uE7BA" : "\uE73E", Count == 0 ? "No speech was heard in those clips." : $"Done in {Clock.Elapsed.TotalSeconds:0} s: {Count} words in {Lines.Count} lines. Check them over, then add them to the video.", -2);
        }
        catch (OperationCanceledException)
        {
            Tell("\uE711", "Stopped. Nothing was changed.", -2);
        }
        catch (Exception Error) when (Error is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Tell("\uE7BA", $"Transcription didn't finish: {Error.Message}", -2);
        }
        finally
        {
            Running.Dispose();
            Running = null;
            StepLeft.Text = "";
            Listen.Visibility = Visibility.Visible;
            Cancel.Visibility = Visibility.Collapsed;
            Model.IsEnabled = Spoken.IsEnabled = English.IsEnabled = true;
        }
    }

    private void CancelClick(object Sender, RoutedEventArgs Event) => Running?.Cancel();

    protected override void OnKeyDown(KeyEventArgs Event)
    {
        base.OnKeyDown(Event);
        if (!Event.Handled && Keyboard.FocusedElement is not TextBox && Owner is MainWindow Main)
        {
            Event.Handled = Main.Commands.TryRun(Chord.From(Event), Main.IsEditing);
        }
    }

    private void CloseClick(object Sender, RoutedEventArgs Event) => Close();
}
