using System.Diagnostics;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

internal static class SpeechChecks
{
    public static async Task RunAsync(string Ffmpeg, string Folder)
    {
        string Sound = Path.Combine(Folder, "voice.wav");
        await Run(Ffmpeg, "-v", "error", "-y", "-f", "lavfi", "-i", "sine=frequency=300:duration=12", Sound);
        MediaAsset Voice = new() { FilePath = Sound, Name = "voice", Kind = MediaKind.Audio, HasAudio = true, Duration = 12 };
        Transcriber.Save(Voice,
        [
            new(1.0, 1.4, "Welcome"), new(1.4, 1.6, "to"), new(1.6, 2.0, "the"), new(2.0, 2.4, "edit."),
            new(4.0, 4.5, "Um,"), new(6.0, 6.3, "The"), new(6.3, 6.8, "light"), new(6.8, 7.2, "was"), new(7.2, 7.8, "perfect.")
        ]);
        MainViewModel Editor = new();
        Editor.Project.Assets.Add(Voice);
        TimelineClip Clip = new() { Kind = MediaKind.Audio, Asset = Voice, AssetId = Voice.Id, FilePath = Sound, Name = "voice", Start = 10, InPoint = 0.5, OutPoint = 12 };
        Editor.Project.Tracks.Single(Track => Track.Kind == TrackKind.Audio).Clips.Add(Clip);
        Editor.NotifyTimelineChanged();

        List<SpokenWord> Words = Editor.TimelineWords();
        Check(Words.Count == 9 && Near(Words[0].Start, 10.5) && Words[^1].Text == "perfect.", $"Transcribed words should follow the clip onto the timeline, the first at {Words.FirstOrDefault()?.Start}");
        List<Cue> Lines = Transcriber.Lines(Words);
        Check(Lines.Select(Line => Line.Text).SequenceEqual(["Welcome to the edit.", "Um,", "The light was perfect."]), $"Captions should break at sentences and pauses, got {string.Join(" | ", Lines.Select(Line => Line.Text))}");

        Check(Captions.Clip(Lines[2], false).WordTimes.Zip([0, 0.3, 0.8, 1.2]).All(Pair => Near(Pair.First, Pair.Second)), "Captions made from speech should know when each of their words is said");
        Check(Editor.SaidAt(Voice, "LIGHT was") is { } Found && Near(Found, 6.3) && Editor.SaidAt(Voice, "elephant") is null, "Searching for spoken words should find where in the clip they're said");
        Editor.SearchText = "light was";
        Editor.SelectedAsset = Voice;
        Check(Near(Editor.SourcePlayhead, 6.3), "Opening a clip found by what's said in it should cue the source viewer to those words");
        Editor.SearchText = "";

        Editor.CaptionSpeech();
        Check(Editor.Project.Tracks.Single(Track => Track.IsCaptions).Clips.Count == 3, "Make captions should add a caption track with a clip per line");
        Editor.Undo();

        Clip = Editor.Project.AllClips.Single(Item => Item.Kind == MediaKind.Audio);
        Editor.Select([Clip], Clip);
        Check(Editor.SpeechTargets() is [(MediaAsset Whole, double WholeFrom, double WholeTo)] && Whole.FilePath == Voice.FilePath && Near(WholeFrom, 0.5) && Near(WholeTo, 12),
            "Transcribing a trimmed clip should only read the part of the file the clip uses");
        Editor.Project.RangeIn = 15;
        Editor.Project.RangeOut = 18;
        Check(Editor.SpeechTargets() is [(_, double PartFrom, double PartTo)] && Near(PartFrom, 5.5) && Near(PartTo, 8.5), "A marked range should limit transcription to that part of the selected clips");
        Check(Editor.TimelineWords([Clip], 15, 18).Select(Word => Word.Text).SequenceEqual(["The", "light", "was", "perfect."]), $"The transcript should show only the words in the clips and range it covers, got {string.Join(" ", Editor.TimelineWords([Clip], 15, 18).Select(Word => $"{Word.Text}@{Word.Start:0.00}"))}");
        Editor.Project.RangeIn = null;
        Editor.Project.RangeOut = null;
        List<Cue> Shouted = [.. Lines.Select(Line => Line with { Text = Line.Text.ToUpperInvariant() })];
        Editor.CaptionLines(Shouted);
        Editor.CaptionLines(Shouted);
        Check(Editor.Project.Tracks.Count(Track => Track.IsCaptions) == 1 && Editor.Project.Tracks.Single(Track => Track.IsCaptions).Clips.Count == 3
            && Editor.Project.Tracks.Single(Track => Track.IsCaptions).Clips.Any(Caption => Caption.Text == "WELCOME TO THE EDIT."),
            "Adding edited lines as captions twice should replace the first set, not stack a second one");
        Editor.Undo();
        Editor.Undo();
        Editor.Select([], null);

        List<(double From, double To)> Gaps = Editor.Pauses(1);
        Check(Gaps.Count == 2, $"Two pauses are longer than a second, found {Gaps.Count}");
        double Before = Editor.Project.Duration;
        Editor.CutSpeech(Gaps);
        List<SpokenWord> Tight = Editor.TimelineWords();
        Check(Tight.Count == 9 && Tight.Zip(Tight.Skip(1)).All(Pair => Pair.Second.Start - Pair.First.End < 0.35) && Near(Editor.Project.Duration, Before - 2.5),
            $"Removing pauses should close the gaps and keep every word, the timeline went from {Before:0.00} to {Editor.Project.Duration:0.00} s");
        Editor.Undo();
        Check(Near(Editor.Project.Duration, Before), "One undo should bring every pause back");

        SpokenWord Filler = Editor.TimelineWords().Single(Word => Word.Text == "Um,");
        Editor.CutSpeech([(Filler.Start, Filler.End)]);
        Check(Editor.TimelineWords().All(Word => Word.Text != "Um,") && Editor.TimelineWords().Count == 8, "Cutting a word in the transcript should take it out of the timeline");

        if (Environment.GetEnvironmentVariable("SEQUENCE_SPEECH_SAMPLE") is { Length: > 0 } Sample)
        {
            MediaAsset Spoken = new() { FilePath = Sample, Name = "sample", Kind = MediaKind.Audio, HasAudio = true, Duration = 60 };
            MainViewModel Listener = new();
            Listener.Project.Assets.Add(Spoken);
            TimelineClip Take = new() { Kind = MediaKind.Audio, Asset = Spoken, AssetId = Spoken.Id, FilePath = Sample, OutPoint = 6 };
            Listener.Project.Tracks.Single(Track => Track.Kind == TrackKind.Audio).Clips.Add(Take);
            Listener.Select([Take], Take);
            Stopwatch Timer = Stopwatch.StartNew();
            int Heard = await Listener.TranscribeAsync(Sequence.App.Config.SpeechModels[0], "en", new Progress<SpeechStep>(), CancellationToken.None);
            string Text = string.Join(' ', Listener.TimelineWords().Select(Word => Word.Text)).ToLowerInvariant();
            Check(Heard > 10 && Text.Contains("lake") && Text.Contains("crew"), $"The speech model should hear the sample, got: {Text}");
            Check(!Text.Contains("elephant") && !Text.Contains("moon"), $"Only the first six seconds were selected, so the sentence after them shouldn't be transcribed, got: {Text}");
            Console.WriteLine($"Downloaded and transcribed the sample in {Timer.Elapsed.TotalSeconds:0.0} s: {Text}");
        }
    }

    private static async Task Run(string Program, params string[] Arguments)
    {
        ProcessStartInfo Start = new(Program) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string Argument in Arguments)
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Running = Process.Start(Start)!;
        await Running.WaitForExitAsync();
    }

    private static bool Near(double Left, double Right) => Math.Abs(Left - Right) < 0.01;

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
