using System.ComponentModel;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class TranscriptWindow : Window
{
    private readonly MainViewModel ViewModel;
    private readonly List<(int From, int To, SpokenWord Word)> Spans = [];
    private CancellationTokenSource? Running;
    private bool Filling;

    public TranscriptWindow(MainViewModel ViewModel)
    {
        InitializeComponent();
        this.ViewModel = ViewModel;
        DataContext = ViewModel;
        Model.ItemsSource = Config.SpeechModels;
        Model.SelectedIndex = 0;
        Spoken.ItemsSource = Config.SpeechLanguages;
        Spoken.SelectedIndex = 0;
        Pause.ItemsSource = Config.PauseChoices;
        Pause.ItemStringFormat = "0.## s";
        Pause.SelectedIndex = 1;
        ViewModel.PropertyChanged += Changed;
        Closed += (_, _) =>
        {
            ViewModel.PropertyChanged -= Changed;
            Running?.Cancel();
        };
        Loaded += (_, _) => Fill();
    }

    private void Changed(object? Sender, PropertyChangedEventArgs Event)
    {
        if (Event.PropertyName is nameof(MainViewModel.TimelineVersion) or nameof(MainViewModel.Project))
        {
            Fill();
        }
    }

    private void Fill()
    {
        List<SpokenWord> Heard = ViewModel.TimelineWords();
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
        Empty.Visibility = Heard.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Summary.Text = Heard.Count == 0 ? "" : $"{Heard.Count} words";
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

    private void CaptionsClick(object Sender, RoutedEventArgs Event) => ViewModel.CaptionSpeech();

    private async void TranscribeClick(object Sender, RoutedEventArgs Event)
    {
        SpeechModel Chosen = (SpeechModel)Model.SelectedItem;
        if (ViewModel.SpeechTargets().Count == 0)
        {
            Working.Text = "Select the clips with speech in them on the timeline first.";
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
        Progress<string> Report = new(Text => Working.Text = Text);
        try
        {
            int Count = await ViewModel.TranscribeAsync(Chosen, ((SpeechLanguage)Spoken.SelectedItem).Code, Report, Running.Token);
            Working.Text = Count == 0 ? "No speech was heard in those clips." : "";
            Fill();
        }
        catch (OperationCanceledException)
        {
            Working.Text = "Stopped.";
        }
        catch (Exception Error) when (Error is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Working.Text = $"Transcription didn't finish: {Error.Message}";
        }
        finally
        {
            Running.Dispose();
            Running = null;
            Listen.Visibility = Visibility.Visible;
            Cancel.Visibility = Visibility.Collapsed;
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
