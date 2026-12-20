using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<MediaAsset, List<SpokenWord>> Heard = [];
    private readonly Dictionary<MediaAsset, (string Text, List<int> Starts)> Spoken = [];

    public List<SpokenWord> TimelineWords(IReadOnlyCollection<TimelineClip>? Only = null, double From = 0, double To = double.MaxValue)
    {
        HashSet<Guid> Links = Only is null ? [] : [.. Only.Where(Clip => Clip.IsLinked).Select(Clip => Clip.LinkId)];
        List<TimelineClip> Speaking = [.. Project.Tracks.Where(Track => !Track.Mute).SelectMany(Track => Track.Clips)
            .Where(Clip => Clip.Asset is not null && !Clip.Reverse && !Clip.IsFrozen && Clip.Kind is MediaKind.Audio or MediaKind.Video)
            .Where(Clip => Only is null || Only.Contains(Clip) || Clip.IsLinked && Links.Contains(Clip.LinkId))];
        HashSet<Guid> Sounded = [.. Speaking.Where(Clip => Clip.Kind == MediaKind.Audio && Clip.IsLinked).Select(Clip => Clip.LinkId)];
        List<SpokenWord> Words = [];
        foreach (TimelineClip Clip in Speaking.Where(Clip => Clip.Kind == MediaKind.Audio || !Sounded.Contains(Clip.LinkId)))
        {
            if (!Heard.TryGetValue(Clip.Asset!, out List<SpokenWord>? Known))
            {
                Heard[Clip.Asset!] = Known = Transcriber.Load(Clip.Asset!);
            }

            foreach (SpokenWord Word in Known.Where(Word => Word.Start >= Clip.InPoint - 0.05 && Word.End <= Clip.OutPoint + 0.05))
            {
                Words.Add(new SpokenWord(Clip.Start + (Word.Start - Clip.InPoint) / Clip.Speed, Clip.Start + (Math.Min(Word.End, Clip.OutPoint) - Clip.InPoint) / Clip.Speed, Word.Text));
            }
        }

        return [.. Words.Where(Word => Word.End > From && Word.Start < To).OrderBy(Word => Word.Start)];
    }

    public double? SaidAt(MediaAsset? Asset, string Phrase)
    {
        if (Asset is not { Kind: MediaKind.Audio or MediaKind.Video } || Phrase.Trim().Length < 2)
        {
            return null;
        }

        if (!Heard.TryGetValue(Asset, out List<SpokenWord>? Known))
        {
            Heard[Asset] = Known = Transcriber.Load(Asset);
        }

        if (!Spoken.TryGetValue(Asset, out (string Text, List<int> Starts) Joined))
        {
            System.Text.StringBuilder Text = new();
            List<int> Starts = [];
            foreach (SpokenWord Word in Known)
            {
                Starts.Add(Text.Length);
                Text.Append(Word.Text).Append(' ');
            }

            Spoken[Asset] = Joined = (Text.ToString(), Starts);
        }

        int At = Joined.Text.IndexOf(Phrase.Trim(), StringComparison.OrdinalIgnoreCase);
        return At < 0 ? null : Known[Joined.Starts.FindLastIndex(Start => Start <= At)].Start;
    }

    public (double From, double To) SpeechRange => (Project.RangeIn ?? 0, Project.RangeOut ?? double.MaxValue);

    public List<TimelineClip> SpeechClips() =>
        [.. SelectionSet.Where(Clip => Clip.Asset is { IsMissing: false } Asset && !Clip.Reverse && !Clip.IsFrozen && (Clip.Kind == MediaKind.Audio || Clip.Kind == MediaKind.Video && Asset.HasAudio)
            && Math.Min(Clip.End, SpeechRange.To) - Math.Max(Clip.Start, SpeechRange.From) > Config.MinimumClipSeconds)];

    public List<(MediaAsset Asset, double From, double To)> SpeechTargets()
    {
        (double In, double Out) = SpeechRange;
        List<(MediaAsset Asset, double From, double To)> Targets = [];
        foreach (IGrouping<MediaAsset, TimelineClip> Group in SpeechClips().GroupBy(Clip => Clip.Asset!))
        {
            foreach ((double From, double To) in Group
                .Select(Clip => (From: Clip.InPoint + (Math.Max(Clip.Start, In) - Clip.Start) * Clip.Speed, To: Clip.InPoint + (Math.Min(Clip.End, Out) - Clip.Start) * Clip.Speed))
                .OrderBy(Span => Span.From))
            {
                if (Targets.Count > 0 && Targets[^1].Asset == Group.Key && From <= Targets[^1].To + 0.5)
                {
                    Targets[^1] = (Group.Key, Targets[^1].From, Math.Max(Targets[^1].To, To));
                }
                else
                {
                    Targets.Add((Group.Key, From, To));
                }
            }
        }

        return Targets;
    }

    public async Task<int> TranscribeAsync(SpeechModel Model, string Language, IProgress<SpeechStep> Progress, CancellationToken Cancellation, bool English = false)
    {
        List<(MediaAsset Asset, double From, double To)> Targets = SpeechTargets();
        if (Targets.Count == 0)
        {
            Status = "Select the clips with speech in them first";
            return 0;
        }

        await Transcriber.PrepareAsync(Model, Progress, Cancellation);
        int Words = 0;
        for (int Index = 0; Index < Targets.Count; Index++)
        {
            (MediaAsset Asset, double From, double To) = Targets[Index];
            int Done = Index;
            string Label = Targets.Count == 1 ? Asset.Name : $"{Asset.Name} ({Index + 1} of {Targets.Count})";
            Progress<SpeechStep> Overall = new(Step => Progress.Report(Step with { Fraction = Step.Fraction < 0 ? -1 : (Done + Step.Fraction) / Targets.Count }));
            Words += await Transcriber.TranscribeAsync(Asset, From, To, Model, Language, Overall, Cancellation, Label, English);
            Heard.Remove(Asset);
            Spoken.Remove(Asset);
        }

        Status = $"Heard {Words} words in {(Targets.Count == 1 ? Targets[0].Asset.Name : $"{Targets.Count} parts")}";
        return Words;
    }

    public void CaptionSpeech() => CaptionLines(Transcriber.Lines(TimelineWords()));

    private void AddCaptionTrack(IReadOnlyList<Cue> Cues)
    {
        Checkpoint(() =>
        {
            Track Captions = AddTrack(TrackKind.Video);
            Captions.IsCaptions = true;
            foreach (Cue Cue in Cues)
            {
                Captions.Clips.Add(Services.Captions.Clip(Cue, Project.IsPortrait));
            }
        });
    }

    public void CaptionLines(IReadOnlyList<Cue> Cues, bool Karaoke = false)
    {
        List<Cue> Kept = [.. Cues.Where(Cue => Cue.Text.Trim().Length > 0 && Cue.End > Cue.Start)];
        if (Kept.Count == 0)
        {
            Status = "There's no transcribed speech to turn into captions yet";
            return;
        }

        double From = Kept.Min(Cue => Cue.Start);
        double To = Kept.Max(Cue => Cue.End);
        int Replaced = 0;
        Checkpoint(() =>
        {
            Track Captions = Project.Tracks.FirstOrDefault(Track => Track.IsCaptions && !Track.Locked) ?? AddTrack(TrackKind.Video);
            Captions.IsCaptions = true;
            foreach (TimelineClip Old in Captions.Clips.Where(Clip => Clip.Start < To && Clip.End > From).ToList())
            {
                Captions.Clips.Remove(Old);
                Replaced++;
            }

            foreach (Cue Cue in Kept)
            {
                TimelineClip Line = Services.Captions.Clip(Cue with { Text = Cue.Text.Trim() }, Project.IsPortrait);
                Line.TextKaraoke = Karaoke;
                Captions.Clips.Add(Line);
            }
        });
        Status = Replaced > 0 ? $"Replaced {Replaced} captions with {Kept.Count} from the transcript" : $"Added {Kept.Count} captions from the transcript. Edit any of them like a title.";
    }

    public void CutSpeech(IReadOnlyList<(double From, double To)> Ranges)
    {
        List<(double From, double To)> Ordered = [.. Ranges.Where(Range => Range.To - Range.From > FrameSeconds / 2).OrderByDescending(Range => Range.From)];
        if (Ordered.Count == 0)
        {
            return;
        }

        Checkpoint(() =>
        {
            foreach ((double From, double To) in Ordered)
            {
                RemoveRange(From, To, true);
            }

            Select([], null);
        });
        PlayheadSeconds = Ordered[^1].From;
        double Removed = Ordered.Sum(Range => Range.To - Range.From);
        Status = Ordered.Count == 1 ? $"Cut {Removed:0.0} s and closed the gap" : $"Cut {Ordered.Count} pieces, {Removed:0.0} s in all, and closed the gaps";
    }

    public List<(double From, double To)> Pauses(double Longest)
    {
        List<SpokenWord> Words = TimelineWords();
        List<(double From, double To)> Gaps = [];
        double Keep = Math.Min(0.15, Longest / 4);
        for (int Index = 1; Index < Words.Count; Index++)
        {
            if (Words[Index].Start - Words[Index - 1].End > Longest)
            {
                Gaps.Add((Words[Index - 1].End + Keep, Words[Index].Start - Keep));
            }
        }

        return Gaps;
    }
}
