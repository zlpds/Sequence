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

    private bool IsRecordingValue;

    public bool IsRecording
    {
        get => IsRecordingValue;
        set => SetField(ref IsRecordingValue, value);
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
