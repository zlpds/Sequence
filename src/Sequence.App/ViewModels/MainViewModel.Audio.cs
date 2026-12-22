using System.Collections.ObjectModel;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.ViewModels;

public sealed record Route(Guid Id, string Name)
{
    public override string ToString() => Name;
}

public sealed partial class MainViewModel
{
    public IReadOnlyList<Route> Routes => [new Route(Guid.Empty, "Master"), .. Project.Buses.Select(Bus => new Route(Bus.Id, Bus.Name))];

    public IReadOnlyList<EffectDefinition> AudioEffectChoices => EffectCatalog.All.Where(Definition => Definition.IsAudio).ToList();

    public IReadOnlyList<FadeCurve> FadeCurves { get; } = Enum.GetValues<FadeCurve>();

    public IReadOnlyList<double> LoudnessTargets { get; } = [0, -14, -16, -23];

    public bool IsRecording
    {
        get;
        set => SetField(ref field, value);
    }

    public async Task PlaceRecordingAsync(string FilePath, double Start)
    {
        if (!File.Exists(FilePath) || new FileInfo(FilePath).Length <= 44)
        {
            Status = "Nothing was recorded";
            return;
        }

        MediaAsset Asset = MediaImportService.CreateAssets([FilePath]).Single();
        await ImportAsync([Asset]);
        MediaAsset Placed = Project.Assets.FirstOrDefault(Item => Item.FilePath == FilePath) ?? Asset;
        Checkpoint(() =>
        {
            Track Target = AddTrack(TrackKind.Audio);
            PlaceClip(Placed, Target, Start, 0, Placed.Duration, false);
        });
        Status = $"Added the voiceover at {Timecode.Short(Start)}";
    }

    public List<(string Text, double Start)> SpeakableTitles() =>
        [.. SelectionSet.Where(Clip => Clip.Kind == MediaKind.Text && Clip.Text.Trim().Length > 0).OrderBy(Clip => Clip.Start).Select(Clip => (Clip.Text.Trim(), Clip.Start))];

    public async Task PlaceSpeechAsync(IReadOnlyList<(string FilePath, double Start)> Takes)
    {
        await ImportAsync(MediaImportService.CreateAssets(Takes.Select(Take => Take.FilePath)));
        Checkpoint(() =>
        {
            Track Target = AddTrack(TrackKind.Audio);
            double Free = 0;
            foreach ((string FilePath, double Start) in Takes.OrderBy(Take => Take.Start))
            {
                MediaAsset Spoken = Project.Assets.First(Item => Item.FilePath == FilePath);
                double At = Math.Max(Start, Free);
                PlaceClip(Spoken, Target, At, 0, Spoken.Duration, false);
                Free = At + Spoken.Duration;
            }
        });
        Status = Takes.Count == 1 ? $"Added the voice at {Timecode.Short(Takes[0].Start)}" : $"Added {Takes.Count} voice clips, each under its title";
    }

    public IReadOnlyList<string> IsolationChoices { get; } = ["Gentle", "Strong", "Full"];

    private static readonly double[] IsolationLevels = [0.5, 0.8, 1];

    public bool VoiceIsolated
    {
        get => SelectedClip?.VoiceIsolation > 0;
        set
        {
            if (SelectedClip is { } Clip)
            {
                Clip.VoiceIsolation = value ? IsolationLevels[1] : 0;
                RefreshVoice();
            }
        }
    }

    public string IsolationAmount
    {
        get => IsolationChoices[Array.FindIndex(IsolationLevels, Level => Level >= (SelectedClip?.VoiceIsolation ?? 0) - 1e-6) is >= 0 and var Found ? Found : 1];
        set
        {
            if (SelectedClip is { VoiceIsolation: > 0 } Clip && IsolationChoices.ToList().IndexOf(value) is >= 0 and var Index)
            {
                Clip.VoiceIsolation = IsolationLevels[Index];
                RefreshVoice();
            }
        }
    }

    public sealed record VoiceModelChoice(string Id, string Name);

    public IReadOnlyList<VoiceModelChoice> VoiceModels => [new("", "Built in (RNNoise)"), .. PluginService.AudioModels.Select(Model => new VoiceModelChoice(Model.Id, Model.DisplayName))];

    public bool HasVoiceModels => PluginService.AudioModels.Count > 0;

    public string VoiceStatus { get; private set; } = "";

    public bool HasVoiceStatus => VoiceStatus.Length > 0;

    private async void RefreshVoice()
    {
        OnPropertyChanged(nameof(VoiceIsolated));
        OnPropertyChanged(nameof(IsolationAmount));
        if (SelectedClip is not { Kind: MediaKind.Audio } Clip || Clip.VoiceIsolation <= 0 && !Clip.DialogueLeveler)
        {
            SetVoiceStatus("");
            return;
        }

        Task<string?> Work = AudioCache.TreatedAsync(Clip);
        if (!Work.IsCompleted)
        {
            SetVoiceStatus("Working on the sound in the background. You'll hear the original until it's ready.");
        }

        string? Done = await Work;
        if (SelectedClip == Clip)
        {
            bool Missing = Clip.VoiceIsolation > 0 && Clip.VoiceModel.Length == 0 && !new BuiltIns(AppContext.BaseDirectory).HasVoice;
            SetVoiceStatus(Done is not null ? "" : Missing ? "Voice isolation isn't installed. Add it in Plugins > Manage plugins." : "Couldn't clean up this sound");
        }
    }

    private void SetVoiceStatus(string Text)
    {
        VoiceStatus = Text;
        OnPropertyChanged(nameof(VoiceStatus));
        OnPropertyChanged(nameof(HasVoiceStatus));
    }

    public void ToggleDuck(Track Lane) => Checkpoint(() => Lane.Duck = !Lane.Duck);

    public void SetDuckDepth(Track Lane, double Decibels) => Checkpoint(() => (Lane.Duck, Lane.DuckDb) = (true, Decibels));

    public async Task BounceTrackAsync(Track Source, string Folder)
    {
        if (Source.Kind != TrackKind.Audio || Source.Clips.Count == 0)
        {
            Status = "Pick an audio track with something on it to bounce";
            return;
        }

        int Index = AudioTracks.ToList().IndexOf(Source);
        ProjectState Alone = ProjectService.Relink(ProjectService.Deserialize(ProjectService.Snapshot(Project)));
        List<Track> Lanes = Alone.Tracks.Where(Track => Track.Kind == TrackKind.Audio).ToList();
        foreach (Track Lane in Lanes)
        {
            (Lane.Mute, Lane.Solo, Lane.Duck, Lane.OutputBus) = (Lane != Lanes[Index], false, false, Guid.Empty);
            Lane.Sends.Clear();
        }

        Alone.MasterEffects.Clear();
        Alone.MasterVolumeDb = 0;
        Directory.CreateDirectory(Folder);
        string FilePath = Path.Combine(Folder, $"{Source.Name} bounce {DateTime.Now:yyyy-MM-dd HH.mm.ss}.wav");
        Status = $"Bouncing {Source.Name}…";
        await AudioMixer.RenderFileAsync(Alone, FilePath, CancellationToken.None);
        MediaAsset Asset = MediaImportService.CreateAssets([FilePath]).Single();
        await ImportAsync([Asset]);
        MediaAsset Placed = Project.Assets.FirstOrDefault(Item => Item.FilePath == FilePath) ?? Asset;
        Checkpoint(() =>
        {
            Track Target = AddTrack(TrackKind.Audio);
            PlaceClip(Placed, Target, 0, 0, Placed.Duration, false);
            Source.Mute = true;
        });
        Status = $"Bounced {Source.Name} to a new track and muted the original";
    }

    private Track? AdrTrack;

    public async Task PlaceTakeAsync(string FilePath, double Recorded, double From, double To)
    {
        if (!File.Exists(FilePath) || new FileInfo(FilePath).Length <= 44)
        {
            Status = "Nothing was recorded";
            return;
        }

        MediaAsset Asset = MediaImportService.CreateAssets([FilePath]).Single();
        EnsureBin("ADR takes");
        Asset.Bin = "ADR takes";
        await ImportAsync([Asset]);
        MediaAsset Placed = Project.Assets.FirstOrDefault(Item => Item.FilePath == FilePath) ?? Asset;
        double Offset = From - Recorded;
        if (Placed.Duration < Offset + Config.MinimumClipSeconds)
        {
            Status = "The take stopped before the line started";
            return;
        }

        Checkpoint(() =>
        {
            AdrTrack = AdrTrack is not null && Project.Tracks.Contains(AdrTrack) && !AdrTrack.Locked ? AdrTrack : AddTrack(TrackKind.Audio);
            PlaceClip(Placed, AdrTrack, From, Offset, Math.Min(Placed.Duration, Offset + To - From), false);
        });
        int Takes = Project.Assets.Count(Item => Item.Bin == Asset.Bin);
        Status = $"Placed take {Takes} on {AdrTrack!.Name}. Earlier takes are in the ADR takes bin";
    }

    public void AddBus()
    {
        AudioBus Bus = new() { Name = Project.Buses.Count == 0 ? "Reverb" : $"Bus {Project.Buses.Count + 1}" };
        if (Project.Buses.Count == 0)
        {
            Bus.Effects.Add(new ClipEffect { Kind = "AudioReverb", Values = new() { ["Amount"] = 0.6 } });
        }

        Checkpoint(() => Project.Buses.Add(Bus));
        OnPropertyChanged(nameof(Routes));
        Status = $"Added {Bus.Name}. Send tracks to it from the mixer.";
    }

    public void RemoveBus(AudioBus Bus)
    {
        Checkpoint(() =>
        {
            Project.Buses.Remove(Bus);
            foreach (Track Track in Project.Tracks)
            {
                foreach (TrackSend Send in Track.Sends.Where(Send => Send.BusId == Bus.Id).ToList())
                {
                    Track.Sends.Remove(Send);
                }

                if (Track.OutputBus == Bus.Id)
                {
                    Track.OutputBus = Guid.Empty;
                }
            }
        });
        OnPropertyChanged(nameof(Routes));
    }

    public void SetOutput(Track Track, Guid Bus) => Checkpoint(() => Track.OutputBus = Bus);

    public void ToggleSend(Track Track, AudioBus Bus)
    {
        Checkpoint(() =>
        {
            if (Track.Sends.FirstOrDefault(Send => Send.BusId == Bus.Id) is { } Existing)
            {
                Track.Sends.Remove(Existing);
            }
            else
            {
                Track.Sends.Add(new TrackSend { BusId = Bus.Id });
            }
        });
    }

    public string BusName(Guid Id) => Project.Buses.FirstOrDefault(Bus => Bus.Id == Id)?.Name ?? "";

    public void AddEffectTo(ObservableCollection<ClipEffect> Effects, string Kind) => Checkpoint(() => Effects.Add(new ClipEffect { Kind = Kind }));

    public void RemoveEffectFrom(ObservableCollection<ClipEffect> Effects, ClipEffect Effect) => Checkpoint(() => Effects.Remove(Effect));

    public async Task MatchLoudnessAsync(double Target = -16)
    {
        List<TimelineClip> Clips = SelectionSet.Where(Clip => Clip.Kind == MediaKind.Audio && CanEdit(Clip)).ToList();
        if (Clips.Count == 0)
        {
            Status = "Select the audio clips to level";
            return;
        }

        Status = "Measuring loudness…";
        Dictionary<TimelineClip, double> Measured = [];
        foreach (TimelineClip Clip in Clips)
        {
            ProjectState Alone = new() { AudioSampleRate = Project.AudioSampleRate };
            TimelineClip Copy = Clip.Clone();
            Copy.Volume = 1;
            Copy.Animation = new ObservableCollection<PropertyKeyframe>(Copy.Animation.Where(Key => Key.Property != "Volume"));
            Copy.Start = 0;
            Copy.Asset = Clip.Asset;
            Alone.Tracks[1].Clips.Add(Copy);
            Measured[Clip] = await Task.Run(() => AudioMixer.Measure(Alone));
        }

        Checkpoint(() =>
        {
            foreach ((TimelineClip Clip, double Level) in Measured.Where(Pair => Pair.Value > -70))
            {
                Clip.Volume = Math.Min(Track.DecibelsToGain(Config.MaximumGainDb), Track.DecibelsToGain(Target - Level));
            }
        });
        Status = Measured.Values.Any(Level => Level > -70)
            ? $"Levelled {Measured.Count(Pair => Pair.Value > -70)} clip{(Measured.Count == 1 ? "" : "s")} to {Target} LUFS"
            : "Those clips are silent";
    }
    private List<TimelineClip> Audible(IEnumerable<TimelineClip> Clips)
    {
        List<TimelineClip> Sounding = [.. Clips.Where(Clip => CanEdit(Clip) && Clip.Asset is { IsMissing: false } Asset && !Clip.Reverse && !Clip.IsFrozen
            && Clip.KeysFor("Speed").Length == 0 && Clip.KeysFor("Time").Length == 0 && (Clip.Kind == MediaKind.Audio || Clip.Kind == MediaKind.Video && Asset.HasAudio))];
        HashSet<Guid> Sounded = [.. Sounding.Where(Clip => Clip.Kind == MediaKind.Audio && Clip.IsLinked).Select(Clip => Clip.LinkId)];
        return [.. Sounding.Where(Clip => Clip.Kind == MediaKind.Audio || !Clip.IsLinked || !Sounded.Contains(Clip.LinkId))];
    }

    internal static async Task<T> ReadSound<T>(MediaAsset Asset, Func<PcmSource, T> Read, T Otherwise) =>
        await Task.Run(async () => await AudioCache.EnsureAsync(Asset) is { } Path && AudioCache.Source(Path) is { } Source ? Read(Source) : Otherwise);

    public async Task RemoveSilencesAsync(double Shortest = Config.SilenceShortestSeconds)
    {
        List<TimelineClip> Heard = Audible(SelectionSet);
        if (Heard.Count == 0)
        {
            Status = "Select the clips with sound to take the silences out of";
            return;
        }

        Status = "Listening for silences…";
        List<(TimelineClip Clip, List<(double From, double To)> Quiet)> Found = [];
        foreach (TimelineClip Clip in Heard)
        {
            List<(double From, double To)> Quiet = await ReadSound(Clip.Asset!, Source => AudioAnalysis.Silences(Source, Clip.InPoint, Clip.OutPoint, Shortest), []);
            Found.Add((Clip, [.. Quiet.Select(Span => (Clip.Start + (Span.From - Clip.InPoint) / Clip.Speed, Clip.Start + (Span.To - Clip.InPoint) / Clip.Speed))]));
        }

        List<(double From, double To)> Cuts = [.. SharedSilences(Found)
            .Select(Span => (From: Span.From + Config.SilenceBreathSeconds, To: Span.To - Config.SilenceBreathSeconds))
            .Where(Span => Span.To - Span.From >= FrameSeconds)];
        if (Cuts.Count == 0)
        {
            Status = $"There are no silences longer than {Shortest:0.##} s in the selected clips";
            return;
        }

        CutSpeech(Cuts);
        Status = $"Removed {Cuts.Count} {(Cuts.Count == 1 ? "silence" : "silences")}, {Cuts.Sum(Span => Span.To - Span.From):0.0} s in all. Ctrl+Z puts them back.";
    }

    internal static List<(double From, double To)> SharedSilences(IReadOnlyList<(TimelineClip Clip, List<(double From, double To)> Quiet)> Found)
    {
        double[] Edges = [.. Found.SelectMany(Item => Item.Quiet.SelectMany(Span => new[] { Span.From, Span.To }).Append(Item.Clip.Start).Append(Item.Clip.End)).Distinct().Order()];
        List<(double From, double To)> Result = [];
        for (int Index = 1; Index < Edges.Length; Index++)
        {
            double Middle = (Edges[Index - 1] + Edges[Index]) / 2;
            List<(TimelineClip Clip, List<(double From, double To)> Quiet)> Covering = [.. Found.Where(Item => Item.Clip.Start <= Middle && Item.Clip.End >= Middle)];
            if (Covering.Count == 0 || !Covering.All(Item => Item.Quiet.Any(Span => Span.From <= Middle && Span.To >= Middle)))
            {
                continue;
            }

            if (Result.Count > 0 && Result[^1].To == Edges[Index - 1])
            {
                Result[^1] = (Result[^1].From, Edges[Index]);
            }
            else
            {
                Result.Add((Edges[Index - 1], Edges[Index]));
            }
        }

        return Result;
    }

    public async Task DetectBeatsAsync()
    {
        List<MediaAsset> Songs = [.. Audible(SelectionSet).Select(Clip => Clip.Asset!).Distinct()];
        if (Songs.Count == 0)
        {
            Status = "Select a music clip to find its beats";
            return;
        }

        Status = "Listening for the beat…";
        Dictionary<MediaAsset, List<double>> Found = [];
        foreach (MediaAsset Song in Songs)
        {
            Found[Song] = await ReadSound(Song, Source => AudioAnalysis.Beats(Source, 0, Source.Frames / (double)AudioCache.Rate), []);
        }

        Checkpoint(() =>
        {
            foreach ((MediaAsset Song, List<double> Beats) in Found)
            {
                Song.Beats = Beats;
            }
        });
        List<double> Gaps = [.. Found.Values.SelectMany(Beats => Beats.Zip(Beats.Skip(1), (First, Next) => Next - First)).Order()];
        Status = Gaps.Count == 0 ? "Couldn't hear a steady beat in the selected clips"
            : $"Found {Found.Values.Sum(Beats => Beats.Count)} beats at about {60 / Gaps[Gaps.Count / 2]:0} BPM. Clips and the playhead now snap to them.";
    }

    public void ClearBeats()
    {
        List<MediaAsset> Songs = [.. SelectionSet.Select(Clip => Clip.Asset).OfType<MediaAsset>().Where(Asset => Asset.Beats.Count > 0).Distinct()];
        if (Songs.Count == 0)
        {
            Status = "None of the selected clips have beats marked";
            return;
        }

        Checkpoint(() => Songs.ForEach(Song => Song.Beats = []));
        Status = "Cleared the beats";
    }

    internal IEnumerable<double> BeatTimes(IReadOnlyCollection<TimelineClip> Ignore) => Project.AllClips
        .Where(Clip => Clip.Asset is { Beats.Count: > 0 } && !Ignore.Contains(Clip) && !Clip.Reverse && Clip.KeysFor("Speed").Length == 0 && Clip.KeysFor("Time").Length == 0)
        .SelectMany(Clip => Clip.Asset!.Beats.Where(Beat => Beat >= Clip.InPoint && Beat <= Clip.OutPoint).Select(Beat => Clip.Start + (Beat - Clip.InPoint) / Clip.Speed));

    public async Task SyncByAudioAsync()
    {
        List<List<TimelineClip>> Groups = SelectionSet.Where(CanEdit)
            .GroupBy(Clip => Clip.IsLinked ? Clip.LinkId : Clip.Id)
            .Select(Group => Project.AllClips.Where(Clip => Group.Key == (Clip.IsLinked ? Clip.LinkId : Clip.Id)).ToList())
            .ToList();
        List<(List<TimelineClip> Group, TimelineClip Heard)> Angles = Groups
            .Select(Group => (Group, Heard: Group.OrderBy(Clip => Clip.Kind == MediaKind.Audio ? 0 : 1).FirstOrDefault(Clip => Clip.Asset is { HasAudio: true } || Clip.Kind == MediaKind.Audio)))
            .Where(Pair => Pair.Heard is not null)
            .Select(Pair => (Pair.Group, Pair.Heard!))
            .ToList();
        if (Angles.Count < 2)
        {
            Status = "Select two or more clips with sound to sync";
            return;
        }

        Status = "Syncing by sound…";
        List<float[]> Sounds = [];
        foreach ((_, TimelineClip Heard) in Angles)
        {
            Sounds.Add(await Task.Run(async () => await AudioCache.EnsureAsync(Heard.Asset!) is { } Path && AudioCache.Source(Path) is { } Source ? SyncSamples(Source, Heard) : []));
        }

        if (Sounds.Any(Sound => Sound.Length == 0))
        {
            Status = "Couldn't read the sound of every selected clip";
            return;
        }

        double[] Starts = new double[Angles.Count];
        Starts[0] = Angles[0].Heard.Start;
        for (int Index = 1; Index < Angles.Count; Index++)
        {
            Starts[Index] = Starts[0] + Correlate(Sounds[0], Sounds[Index]) / (double)Config.SyncRate;
        }

        double Shift = Math.Max(0, -Starts.Min());
        Checkpoint(() =>
        {
            for (int Index = 0; Index < Angles.Count; Index++)
            {
                double Move = Starts[Index] + Shift - Angles[Index].Heard.Start;
                foreach (TimelineClip Clip in Angles[Index].Group)
                {
                    Clip.Start = Math.Max(0, Clip.Start + Move);
                }
            }
        });
        Status = $"Synced {Angles.Count} angles by sound";
    }

    private static unsafe float[] SyncSamples(PcmSource Source, TimelineClip Clip)
    {
        int Step = AudioCache.Rate / Config.SyncRate;
        long First = (long)(Clip.InPoint * AudioCache.Rate);
        long Last = Math.Min(Source.Frames, (long)(Math.Min(Clip.OutPoint, Clip.InPoint + Config.SyncSeconds) * AudioCache.Rate));
        float[] Samples = new float[Math.Max(0, (Last - First) / Step)];
        for (int Index = 0; Index < Samples.Length; Index++)
        {
            float Sum = 0;
            for (long Frame = First + (long)Index * Step, End = Frame + Step; Frame < End; Frame++)
            {
                Sum += Source.At(Frame, 0) + Source.At(Frame, 1);
            }

            Samples[Index] = Sum;
        }

        return Samples;
    }

    private static unsafe long Correlate(float[] Reference, float[] Other)
    {
        fixed (float* ReferencePointer = Reference, OtherPointer = Other)
        {
            return MediaCore.Correlate(ReferencePointer, (uint)Reference.Length, OtherPointer, (uint)Other.Length);
        }
    }
}

public sealed class BusParameterView(MainViewModel Owner, ClipEffect Effect, EffectParameter Parameter) : ObservableObject
{
    public string Label => Parameter.Label;
    public double Minimum => Parameter.Minimum;
    public double Maximum => Parameter.Maximum;

    public double Value
    {
        get => Effect.Value(Parameter.Name);
        set
        {
            Effect.Values[Parameter.Name] = Math.Clamp(value, Parameter.Minimum, Parameter.Maximum);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Text));
            Owner.NotifyTimelineChanged();
        }
    }

    public string Text => Value.ToString(Parameter.Format, System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class BusEffectView(MainViewModel Owner, ClipEffect Effect)
{
    public ClipEffect Effect { get; } = Effect;
    public string Name => Effect.Definition?.Name ?? Effect.Kind;
    public IReadOnlyList<BusParameterView> Parameters { get; } = Effect.Definition?.Parameters.Select(Parameter => new BusParameterView(Owner, Effect, Parameter)).ToList() ?? [];

    public bool Enabled
    {
        get => Effect.Enabled;
        set
        {
            Effect.Enabled = value;
            Owner.NotifyTimelineChanged();
        }
    }
}
