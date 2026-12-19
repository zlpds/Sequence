using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<MediaAsset, List<SpokenWord>> Heard = [];

    public List<SpokenWord> TimelineWords()
    {
        List<TimelineClip> Speaking = [.. Project.Tracks.Where(Track => !Track.Mute).SelectMany(Track => Track.Clips)
            .Where(Clip => Clip.Asset is not null && !Clip.Reverse && !Clip.IsFrozen && Clip.Kind is MediaKind.Audio or MediaKind.Video)];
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

        return [.. Words.OrderBy(Word => Word.Start)];
    }

    public List<(MediaAsset Asset, double From, double To)> SpeechTargets() =>
        [.. SelectionSet.Where(Clip => Clip.Asset is { IsMissing: false } Asset && (Clip.Kind == MediaKind.Audio || Clip.Kind == MediaKind.Video && Asset.HasAudio))
            .GroupBy(Clip => Clip.Asset!)
            .Select(Group => (Group.Key, Group.Min(Clip => Clip.InPoint), Group.Max(Clip => Clip.OutPoint)))];

    public async Task<int> TranscribeAsync(SpeechModel Model, string Language, IProgress<string> Progress, CancellationToken Cancellation)
    {
        List<(MediaAsset Asset, double From, double To)> Targets = SpeechTargets();
        if (Targets.Count == 0)
        {
            Status = "Select the clips with speech in them first";
            return 0;
        }

        await Transcriber.PrepareAsync(Model, Progress, Cancellation);
        int Words = 0;
        foreach ((MediaAsset Asset, double From, double To) in Targets)
        {
            Words += await Transcriber.TranscribeAsync(Asset, From, To, Model, Language, Progress, Cancellation);
            Heard.Remove(Asset);
        }

        Status = $"Heard {Words} words in {(Targets.Count == 1 ? Targets[0].Asset.Name : $"{Targets.Count} files")}";
        return Words;
    }

    public void CaptionSpeech()
    {
        List<Cue> Cues = Transcriber.Lines(TimelineWords());
        if (Cues.Count == 0)
        {
            Status = "There's no transcribed speech on this timeline yet";
            return;
        }

        AddCaptionTrack(Cues);
        Status = $"Added {Cues.Count} captions from the transcript. Edit any of them like a title.";
    }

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
