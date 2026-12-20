using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class TextToSpeechWindow : Window
{
    private static readonly (string Name, int Rate)[] Speeds = [("Slower", -3), ("Normal", 0), ("Faster", 2), ("Fastest", 5)];
    private readonly MainViewModel ViewModel;
    private readonly string Folder;
    private readonly List<(string Text, double Start)> Titles;
    private SoundPlayer? Player;
    private string? Sample;

    public TextToSpeechWindow(MainViewModel ViewModel, string Folder)
    {
        InitializeComponent();
        this.ViewModel = ViewModel;
        this.Folder = Folder;
        List<SpeakingVoice> Found = [];
        try
        {
            Found = TextToSpeech.Voices();
        }
        catch (COMException)
        {
        }

        Voice.ItemsSource = Found;
        Voice.SelectedIndex = Found.Count > 0 ? 0 : -1;
        Speed.ItemsSource = Speeds.Select(Choice => Choice.Name).ToList();
        Speed.SelectedIndex = 1;
        Titles = ViewModel.SpeakableTitles();
        if (Titles.Count > 0)
        {
            Words.Text = string.Join("\n", Titles.Select(Title => Title.Text.ReplaceLineEndings(" ")));
            Words.IsReadOnly = true;
            Target.Text = Titles.Count == 1
                ? "Reads the selected title aloud. The voice clip starts with the title, on a new audio track."
                : $"Reads the {Titles.Count} selected titles aloud. Each voice clip starts with its title, on a new audio track.";
        }
        else
        {
            Target.Text = $"Type what to say. It goes on a new audio track at the playhead ({Timecode.Short(ViewModel.PlayheadSeconds)}). Select titles or captions first to have them read aloud instead.";
        }

        if (Found.Count == 0)
        {
            Note.Text = "No Windows voices were found. Add one in Windows Settings, Time and language, Speech.";
        }

        Closed += (_, _) =>
        {
            Player?.Stop();
            Forget();
        };
        WordsChanged(this, null!);
    }

    private SpeakingVoice? Chosen => Voice.SelectedItem as SpeakingVoice;

    private int Rate => Speeds[Math.Max(0, Speed.SelectedIndex)].Rate;

    private void WordsChanged(object Sender, TextChangedEventArgs Event) => Add.IsEnabled = Listen.IsEnabled = Chosen is not null && Words.Text.Trim().Length > 0;

    private void Busy(bool Working)
    {
        Add.IsEnabled = Listen.IsEnabled = !Working && Chosen is not null && Words.Text.Trim().Length > 0;
        Voice.IsEnabled = Speed.IsEnabled = !Working;
    }

    private void Forget()
    {
        if (Sample is not null)
        {
            File.Delete(Sample);
        }
    }

    private async void ListenClick(object Sender, RoutedEventArgs Event)
    {
        Player?.Stop();
        Forget();
        Sample = Path.Combine(Path.GetTempPath(), $"SequenceVoice-{Guid.NewGuid():N}.wav");
        Busy(true);
        try
        {
            await TextToSpeech.SaveAsync(Words.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).First(), Chosen, Rate, Sample);
            Player = new SoundPlayer(Sample);
            Player.Play();
            Note.Text = "";
        }
        catch (Exception Error) when (Error is COMException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Note.Text = $"Couldn't speak: {Error.Message}";
        }
        finally
        {
            Busy(false);
        }
    }

    private async void AddClick(object Sender, RoutedEventArgs Event)
    {
        List<(string Text, double Start)> Lines = Titles.Count > 0 ? Titles : [(Words.Text.Trim(), ViewModel.PlayheadSeconds)];
        List<(string FilePath, double Start)> Takes = [];
        string Stamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture);
        Busy(true);
        try
        {
            for (int Index = 0; Index < Lines.Count; Index++)
            {
                Note.Text = Lines.Count == 1 ? "Speaking…" : $"Speaking {Index + 1} of {Lines.Count}…";
                string FilePath = Path.Combine(Folder, Lines.Count == 1 ? $"Voice {Stamp}.wav" : $"Voice {Stamp} {Index + 1}.wav");
                await TextToSpeech.SaveAsync(Lines[Index].Text, Chosen, Rate, FilePath);
                Takes.Add((FilePath, Lines[Index].Start));
            }

            await ViewModel.PlaceSpeechAsync(Takes);
            Close();
        }
        catch (Exception Error) when (Error is COMException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Note.Text = $"Couldn't speak: {Error.Message}";
            Busy(false);
        }
    }

    private void CloseClick(object Sender, RoutedEventArgs Event) => Close();
}
