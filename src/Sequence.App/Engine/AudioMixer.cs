using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.PluginSdk;

namespace Sequence.App.Engine;

internal sealed class AudioMixer : IDisposable
{
    public const int Rate = AudioCache.Rate;
    public const int Channels = AudioCache.Channels;
    private const int MaximumSlots = 16;
    private const double Declick = 0.002;

    private sealed class Voice : IDisposable
    {
        public nint Chain;
        public nint Stretch;
        public double Expected = double.NaN;
        public double StretchedTo;
        public double Step;
        public float[] Scratch = [];
        public long Touched;

        public void Dispose()
        {
            if (Chain != 0)
            {
                MediaCore.ChainFree(Chain);
                Chain = 0;
            }

            if (Stretch != 0)
            {
                MediaCore.StretchFree(Stretch);
                Stretch = 0;
            }
        }
    }

    private readonly Dictionary<Guid, Voice> Voices = [];
    private readonly Dictionary<Guid, Task<Vst3Bridge>> Bridges = [];
    private readonly Dictionary<Guid, PluginSdk.IAudioProcessor?> Processors = [];
    private readonly Dictionary<Guid, nint> BusChains = [];
    private readonly Dictionary<Guid, float[]> BusBuffers = [];
    private readonly Dictionary<object, double> LastGain = [];
    private nint MasterChain;
    private float[] TrackBuffer = [];
    private float[] DryBuffer = [];
    private float[] MasterBuffer = [];
    private long Blocks;

    public AudioMixer(ProjectState Project)
    {
        this.Project = Project;
    }

    public ProjectState Project { get; set; }

    public Func<Track, Track>? Live { get; set; }

    public Func<ProjectState>? LiveProject { get; set; }

    public Dictionary<Track, double> Peaks { get; } = [];

    public Dictionary<Guid, double> BusPeaks { get; } = [];

    public double MasterPeak { get; private set; }

    public nint Loudness { get; set; }

    public void Reset()
    {
        foreach (Voice Voice in Voices.Values)
        {
            Voice.Dispose();
        }

        Voices.Clear();
        foreach (nint Chain in BusChains.Values)
        {
            MediaCore.ChainFree(Chain);
        }

        BusChains.Clear();
        if (MasterChain != 0)
        {
            MediaCore.ChainFree(MasterChain);
            MasterChain = 0;
        }

        LastGain.Clear();
        (DuckAmount, DuckHeld) = (0, 0);
    }

    public void Dispose()
    {
        Reset();
        foreach (Task<Vst3Bridge> Bridge in Bridges.Values)
        {
            Bridge.ContinueWith(Done => Done.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        }

        Bridges.Clear();
        foreach (PluginSdk.IAudioProcessor? Processor in Processors.Values)
        {
            Guarded(() =>
            {
                Processor?.Dispose();
                return true;
            });
        }

        Processors.Clear();
    }

    private void RunPlugins(IEnumerable<ClipEffect> Effects, float[] Buffer, int Frames)
    {
        foreach (ClipEffect Effect in Effects.Where(Effect => Effect.Enabled && Effect.Definition?.Processor is not null))
        {
            EffectDefinition Definition = Effect.Definition!;
            if (!Processors.TryGetValue(Effect.Id, out PluginSdk.IAudioProcessor? Processor))
            {
                Processor = Processors[Effect.Id] = Guarded(() => Definition.Processor!.CreateProcessor(Rate, Channels));
            }

            if (Processor is not null && !Guarded(() =>
                {
                    Processor.Process(Buffer.AsSpan(0, Frames * Channels), Frames, Definition.Parameters.ToDictionary(Item => Item.Name, Item => Effect.Value(Item.Name)));
                    return true;
                }))
            {
                Processors[Effect.Id] = null;
            }
        }

        foreach (ClipEffect Effect in Effects.Where(Effect => Effect.Enabled && Effect.Kind == "Vst3" && Effect.Path.Length > 0))
        {
            if (!Bridges.TryGetValue(Effect.Id, out Task<Vst3Bridge>? Starting))
            {
                string PluginPath = Effect.Path;
                Starting = Task.Run(() => new Vst3Bridge(PluginPath, Channels, Rate));
                Bridges[Effect.Id] = Starting;
            }

            if (!Starting.IsCompletedSuccessfully || Starting.Result is not { Failed: false } Bridge || Bridge.PluginPath != Effect.Path)
            {
                if (Starting.IsCompletedSuccessfully && Starting.Result.PluginPath != Effect.Path)
                {
                    Starting.Result.Dispose();
                    Bridges.Remove(Effect.Id);
                }

                continue;
            }

            float Wet = (float)Math.Clamp(Effect.Value("Mix"), 0, 1);
            float[] Dry = Wet < 1 ? Buffer[..(Frames * Channels)] : [];
            if (Bridge.Process(Buffer, Frames) && Wet < 1)
            {
                for (int Index = 0; Index < Frames * Channels; Index++)
                {
                    Buffer[Index] = Buffer[Index] * Wet + Dry[Index] * (1 - Wet);
                }
            }
        }
    }

    private static T? Guarded<T>(Func<T> Call)
    {
        try
        {
            return Call();
        }
        catch (Exception Error)
        {
            System.Diagnostics.Trace.WriteLine($"Sound plugin stopped: {Error.Message}");
            return default;
        }
    }

    public unsafe void Render(double Start, float[] Output, int Frames, double Step = 1)
    {
        Blocks++;
        int Length = Frames * Channels;
        Grow(ref TrackBuffer, Length);
        Grow(ref DryBuffer, Length);
        Grow(ref MasterBuffer, Length);
        Array.Clear(MasterBuffer, 0, Length);
        foreach (float[] Buffer in BusBuffers.Values)
        {
            Array.Clear(Buffer, 0, Math.Min(Buffer.Length, Length));
        }

        ProjectState Scene = Project;
        ProjectState Shown = LiveProject?.Invoke() ?? Scene;
        List<Track> Tracks = Scene.Tracks.Where(Track => Track.Kind == TrackKind.Audio).ToList();
        bool AnySolo = Tracks.Any(Track => (Live?.Invoke(Track) ?? Track).Solo);
        bool Ducking = Tracks.Any(Track => Track.Duck);
        if (Ducking)
        {
            Tracks = [.. Tracks.OrderBy(Track => Track.Duck)];
            Grow(ref KeyBuffer, Length);
            Array.Clear(KeyBuffer, 0, Length);
        }

        bool Keyed = false;
        Peaks.Clear();
        foreach (Track Track in Tracks)
        {
            if (Track.Duck && !Keyed)
            {
                Keyed = true;
                Listen(Frames);
            }

            Track Controls = Live?.Invoke(Track) ?? Track;
            double Gain = Controls.GainWith(AnySolo);
            if (Gain <= 0)
            {
                Peaks[Track] = 0;
                continue;
            }

            Array.Clear(TrackBuffer, 0, Length);
            TrackOrder Order = Track.Order();
            double Until = Start + Frames * Math.Abs(Step) / Rate;
            double From = Step < 0 ? Start - Frames * Math.Abs(Step) / Rate : Start;
            for (int Index = Order.FirstActive(From); Index < Order.Clips.Length && Order.Clips[Index].Start <= Math.Max(Start, Until); Index++)
            {
                MixClip(Scene, Track, Order.Clips, Index, Start, Frames, Step, AnySolo);
            }

            Array.Copy(TrackBuffer, DryBuffer, Length);
            Balance(TrackBuffer, Frames, Track, Gain, Controls.Pan);
            if (Ducking && !Track.Duck)
            {
                Add(KeyBuffer, TrackBuffer, Length, 1);
            }
            else if (Track.Duck)
            {
                Duck(TrackBuffer, Frames, Controls.DuckDb);
            }

            Peaks[Track] = Peak(TrackBuffer, Length);
            foreach (TrackSend Send in Track.Sends)
            {
                if (Scene.Buses.Any(Bus => Bus.Id == Send.BusId))
                {
                    Add(Bus(Send.BusId, Length), Send.PreFader ? DryBuffer : TrackBuffer, Length, Track.DecibelsToGain(Send.LevelDb));
                }
            }

            float[] Destination = Track.OutputBus != Guid.Empty && Scene.Buses.Any(Bus => Bus.Id == Track.OutputBus) ? Bus(Track.OutputBus, Length) : MasterBuffer;
            Add(Destination, TrackBuffer, Length, 1);
        }

        BusPeaks.Clear();
        foreach (AudioBus Bus in Scene.Buses)
        {
            if (!BusBuffers.TryGetValue(Bus.Id, out float[]? Buffer))
            {
                continue;
            }

            if (!BusChains.TryGetValue(Bus.Id, out nint Chain))
            {
                Chain = MediaCore.ChainNew(Rate, Channels);
                BusChains[Bus.Id] = Chain;
            }

            Process(Chain, Buffer, Frames, Bus.Effects, null, 0);
            RunPlugins(Bus.Effects, Buffer, Frames);
            AudioBus Controls = Shown.Buses.FirstOrDefault(Item => Item.Id == Bus.Id) ?? Bus;
            double Level = Controls.Mute ? 0 : Track.DecibelsToGain(Controls.VolumeDb);
            Ramp(Buffer, Frames, Bus, Level);
            BusPeaks[Bus.Id] = Peak(Buffer, Length);
            Add(MasterBuffer, Buffer, Length, 1);
        }

        if (MasterChain == 0)
        {
            MasterChain = MediaCore.ChainNew(Rate, Channels);
        }

        Process(MasterChain, MasterBuffer, Frames, Scene.MasterEffects, null, 0);
        RunPlugins(Scene.MasterEffects, MasterBuffer, Frames);
        Ramp(MasterBuffer, Frames, Shown, Shown.MasterGain);
        MasterPeak = Peak(MasterBuffer, Length);
        Array.Copy(MasterBuffer, Output, Length);
        if (Loudness != 0)
        {
            fixed (float* Samples = Output)
            {
                MediaCore.LoudnessAdd(Loudness, Samples, (uint)Frames, Channels);
            }
        }

        if (Blocks % 200 == 0)
        {
            foreach (Guid Stale in Voices.Where(Pair => Blocks - Pair.Value.Touched > 200).Select(Pair => Pair.Key).ToList())
            {
                Voices[Stale].Dispose();
                Voices.Remove(Stale);
            }
        }
    }

    private float[] KeyBuffer = [];
    private float[] DuckCurve = [];
    private double DuckAmount;
    private double DuckHeld;

    private void Listen(int Frames)
    {
        Grow(ref DuckCurve, Frames);
        double Threshold = Track.DecibelsToGain(Config.DuckThresholdDb);
        double Attack = 1 - Math.Exp(-1 / (Config.DuckAttackSeconds * Rate));
        double Release = 1 - Math.Exp(-1 / (Config.DuckReleaseSeconds * Rate));
        for (int Frame = 0; Frame < Frames; Frame++)
        {
            if (Math.Max(Math.Abs(KeyBuffer[Frame * 2]), Math.Abs(KeyBuffer[Frame * 2 + 1])) > Threshold)
            {
                DuckHeld = Config.DuckHoldSeconds * Rate;
            }

            double Want = DuckHeld-- > 0 ? 1 : 0;
            DuckAmount += (Want - DuckAmount) * (Want > DuckAmount ? Attack : Release);
            DuckCurve[Frame] = (float)DuckAmount;
        }
    }

    private void Duck(float[] Buffer, int Frames, double Depth)
    {
        for (int Frame = 0; Frame < Frames; Frame++)
        {
            float Gain = (float)Math.Pow(10, Depth * DuckCurve[Frame] / 20);
            Buffer[Frame * 2] *= Gain;
            Buffer[Frame * 2 + 1] *= Gain;
        }
    }

    private float[] Bus(Guid Id, int Length)
    {
        if (!BusBuffers.TryGetValue(Id, out float[]? Buffer) || Buffer.Length < Length)
        {
            Buffer = new float[Length];
            BusBuffers[Id] = Buffer;
        }

        return Buffer;
    }

    private unsafe void MixClip(ProjectState Scene, Track Track, IReadOnlyList<TimelineClip> Ordered, int Index, double Start, int Frames, double Step, bool AnySolo)
    {
        TimelineClip Clip = Ordered[Index];
        if (Clip.IsFrozen || Clip.Asset is { HasAudio: false })
        {
            return;
        }

        (double Tail, double TransitionIn) = RenderPlan.TransitionTiming(Ordered, Index);
        double Length = Clip.Duration + Tail;
        double First = Start - Clip.Start;
        double Last = First + (Frames - 1) * Step / Rate;
        if (Math.Max(First, Last) < 0 || Math.Min(First, Last) >= Length)
        {
            if (Voices.TryGetValue(Clip.Id, out Voice? Idle))
            {
                Idle.Expected = double.NaN;
            }

            return;
        }

        string? Treated = Clip.VoiceIsolation > 0 || Clip.DialogueLeveler ? AudioCache.Treated(Clip) : null;
        if (AudioCache.Source(Treated ?? Clip.Asset?.PcmPath ?? PcmFor(Clip.FilePath)) is not { } Source)
        {
            return;
        }

        if (!Voices.TryGetValue(Clip.Id, out Voice? Voice))
        {
            Voice = new Voice();
            Voices[Clip.Id] = Voice;
        }

        Voice.Touched = Blocks;
        Grow(ref Voice.Scratch, Frames * Channels);
        EffectSlot* Slots = stackalloc EffectSlot[MaximumSlots];
        int Count = Collect(Clip, Math.Clamp(First, 0, Length), Slots);
        uint Latency = Count == 0 ? 0 : MediaCore.ChainLatency(Slots, (uint)Count, Rate);
        bool Continuous = !double.IsNaN(Voice.Expected) && Math.Abs(Voice.Expected - First) < 1.5 / Rate && Voice.Step == Step;
        if (!Continuous)
        {
            Voice.Dispose();
            Voice.Chain = MediaCore.ChainNew(Rate, Channels);
            if (Latency > 0)
            {
                float[] Primer = new float[Latency * Channels];
                Read(Clip, Source, Voice, First, Step, (int)Latency, Primer, true);
                fixed (float* Samples = Primer)
                {
                    MediaCore.ChainProcess(Voice.Chain, Samples, Latency, Slots, (uint)Count);
                }
            }
        }

        Read(Clip, Source, Voice, First + Latency * Step / Rate, Step, Frames, Voice.Scratch, !Continuous && Latency == 0);
        if (Count > 0)
        {
            fixed (float* Samples = Voice.Scratch)
            {
                MediaCore.ChainProcess(Voice.Chain, Samples, (uint)Frames, Slots, (uint)Count);
            }
        }

        RunPlugins(Clip.Effects, Voice.Scratch, Frames);

        double CrossfadeIn = AudioCrossfade.FadeInDuration(Scene, Track, Clip, AnySolo);
        double FadeIn = Math.Max(TransitionIn, CrossfadeIn);
        CrossfadeSpan? CrossfadeOut = AudioCrossfade.FadeOut(Scene, Track, Clip, AnySolo);
        double FadeOut = Tail > 0 ? Tail : Clip.FadeOutSeconds;
        bool OpenStart = FadeIn <= 0 && !Continues(Index > 0 ? Ordered[Index - 1] : null, Clip);
        bool OpenEnd = FadeOut <= 0 && CrossfadeOut is null && !Continues(Clip, Index + 1 < Ordered.Count ? Ordered[Index + 1] : null);
        double PanFirst = Clip.ValueAt("Pan", Math.Clamp(First, 0, Length), Clip.Pan);
        double PanLast = Clip.ValueAt("Pan", Math.Clamp(Last, 0, Length), Clip.Pan);
        for (int Frame = 0; Frame < Frames; Frame++)
        {
            double Local = First + Frame * Step / Rate;
            if (Local < 0 || Local >= Length)
            {
                continue;
            }

            double Level = 1;
            if (FadeIn > 0 && Local < FadeIn)
            {
                Level *= CrossfadeIn > 0 ? Fades.Rise(Clip.CrossfadeCurve, Local / FadeIn) : Fades.Rise(Clip.FadeInCurve, Local / FadeIn);
            }
            else if (OpenStart && Local < Declick)
            {
                Level *= Local / Declick;
            }

            if (CrossfadeOut is { } Out && Local >= Out.Start - Clip.Start)
            {
                Level *= Fades.Fall(Out.Curve, (Local - (Out.Start - Clip.Start)) / Out.Duration);
            }
            else if (FadeOut > 0 && Local >= Length - FadeOut)
            {
                Level *= Fades.Rise(Tail > 0 ? FadeCurve.Linear : Clip.FadeOutCurve, (Length - Local) / FadeOut);
            }
            else if (OpenEnd && Local > Length - Declick)
            {
                Level *= Math.Max(0, Length - Local) / Declick;
            }

            double Pan = PanFirst + (PanLast - PanFirst) * Frame / Math.Max(1, Frames - 1);
            TrackBuffer[Frame * 2] += (float)(Voice.Scratch[Frame * 2] * Level * Math.Min(1, 1 - Pan));
            TrackBuffer[Frame * 2 + 1] += (float)(Voice.Scratch[Frame * 2 + 1] * Level * Math.Min(1, 1 + Pan));
        }

        Voice.Expected = First + Frames * Step / Rate;
        Voice.Step = Step;
    }

    private readonly Dictionary<string, string> PcmPaths = new(StringComparer.OrdinalIgnoreCase);

    private string PcmFor(string FilePath)
    {
        if (!PcmPaths.TryGetValue(FilePath, out string? Found))
        {
            Found = AudioCache.PathFor(FilePath);
            PcmPaths[FilePath] = Found;
        }

        return Found;
    }

    private static bool Continues(TimelineClip? Before, TimelineClip? After) =>
        Before is not null && After is not null
        && string.Equals(Before.FilePath, After.FilePath, StringComparison.OrdinalIgnoreCase)
        && Math.Abs(Before.End - After.Start) < 1.0 / Rate
        && Before.Speed == After.Speed && !Before.Reverse && !After.Reverse
        && Math.Abs(Before.SourceTimeAt(Before.Duration) - After.SourceTimeAt(0)) < 1.0 / Rate;

    private static unsafe void Read(TimelineClip Clip, PcmSource Source, Voice Voice, double First, double Step, int Frames, float[] Into, bool Fresh)
    {
        double Last = First + (Frames - 1) * Step / Rate;
        double SourceFirst = Clip.SourceTimeAt(First);
        double SourceLast = Clip.SourceTimeAt(Last);
        double VolumeFirst = Clip.ValueAt("Volume", First, Clip.Volume);
        double VolumeLast = Clip.ValueAt("Volume", Last, Clip.Volume);
        double Speed = Frames > 1 ? (SourceLast - SourceFirst) / Math.Max(1e-9, Last - First) : Clip.Speed;
        bool Stretched = Clip.PreservePitch && Step == 1 && !Clip.Reverse && Speed > 0 && Math.Abs(Speed - 1) > 1e-3 && Clip.KeysFor("Time").Length == 0;
        if (Stretched)
        {
            if (Voice.Stretch == 0)
            {
                Voice.Stretch = MediaCore.StretchNew(Channels);
                Fresh = true;
            }

            if (Fresh || Math.Abs(SourceFirst - Voice.StretchedTo) > Config.StretchResyncSeconds)
            {
                MediaCore.StretchReset(Voice.Stretch, SourceFirst * Rate);
            }

            fixed (float* Output = Into)
            {
                MediaCore.StretchRender(Voice.Stretch, Source.Samples, (ulong)Source.Frames, Channels, Speed, Output, (uint)Frames);
            }

            Voice.StretchedTo = SourceFirst + Frames * Speed / Rate;
        }
        else if (Step == 1 && Math.Abs(Speed - 1) < 1e-9)
        {
            long Start = (long)Math.Round(SourceFirst * Rate);
            long From = Math.Clamp(Start, 0, Source.Frames);
            long To = Math.Clamp(Start + Frames, 0, Source.Frames);
            Span<float> Output = Into.AsSpan(0, Frames * Channels);
            Output.Clear();
            if (To > From)
            {
                int Offset = (int)(From - Start) * Channels;
                new ReadOnlySpan<float>(Source.Samples + From * Channels, (int)(To - From) * Channels).CopyTo(Output[Offset..]);
            }
        }
        else
        {
            for (int Frame = 0; Frame < Frames; Frame++)
            {
                double Position = (SourceFirst + (SourceLast - SourceFirst) * Frame / Math.Max(1, Frames - 1)) * Rate;
                long Whole = (long)Math.Floor(Position);
                float Part = (float)(Position - Whole);
                Into[Frame * 2] = Source.At(Whole, 0) * (1 - Part) + Source.At(Whole + 1, 0) * Part;
                Into[Frame * 2 + 1] = Source.At(Whole, 1) * (1 - Part) + Source.At(Whole + 1, 1) * Part;
            }
        }

        for (int Frame = 0; Frame < Frames; Frame++)
        {
            float Gain = (float)(VolumeFirst + (VolumeLast - VolumeFirst) * Frame / Math.Max(1, Frames - 1));
            Into[Frame * 2] *= Gain;
            Into[Frame * 2 + 1] *= Gain;
        }
    }

    private static unsafe int Collect(TimelineClip Clip, double Local, EffectSlot* Slots)
    {
        int Count = 0;
        bool Animated(string Property) => Clip.KeysFor(Property).Length > 0;
        double Value(string Property, double Static) => Clip.ValueAt(Property, Local, Static);
        if (Clip.LowEq != 0 || Clip.MidEq != 0 || Clip.HighEq != 0 || Animated("LowEq") || Animated("MidEq") || Animated("HighEq"))
        {
            Put(Slots, ref Count, 1, Value("LowEq", Clip.LowEq), Value("MidEq", Clip.MidEq), Value("HighEq", Clip.HighEq));
        }

        if (Clip.HighPassHz > 0 || Animated("HighPassHz"))
        {
            Put(Slots, ref Count, 2, Math.Max(Config.MinimumFilterHz, Value("HighPassHz", Clip.HighPassHz)));
        }

        if (Clip.LowPassHz > 0 || Animated("LowPassHz"))
        {
            Put(Slots, ref Count, 3, Math.Max(Config.MinimumFilterHz, Value("LowPassHz", Clip.LowPassHz)));
        }

        if (Clip.NoiseGate)
        {
            Put(Slots, ref Count, 4, Clip.NoiseGateThresholdDb);
        }

        if (Clip.Compressor)
        {
            Put(Slots, ref Count, 5, Clip.CompressorThresholdDb, Clip.CompressorRatio, Clip.CompressorAttackMs, Clip.CompressorReleaseMs, Clip.CompressorMakeupDb);
        }

        if (Clip.Room > 0)
        {
            Put(Slots, ref Count, 7, Clip.Room);
        }

        if (Clip.Limiter)
        {
            Put(Slots, ref Count, 6, Clip.LimiterCeilingDb);
        }

        return Count + Fill(Clip.Effects, Slots + Count, MaximumSlots - Count, Clip, Local);
    }

    private static unsafe int Fill(IEnumerable<ClipEffect> Effects, EffectSlot* Slots, int Room, TimelineClip? Clip, double Local)
    {
        int Count = 0;
        foreach (ClipEffect Effect in Effects.Where(Effect => Effect.Enabled && Effect.Definition is { Sound: > 0 and < 11 }))
        {
            if (Count >= Room)
            {
                break;
            }

            EffectDefinition Definition = Effect.Definition!;
            Slots[Count].Kind = (uint)Definition.Sound;
            for (int Index = 0; Index < Math.Min(16, Definition.Parameters.Count); Index++)
            {
                string Name = Definition.Parameters[Index].Name;
                Slots[Count].Values[Index] = (float)(Clip?.ValueAt(Effect.Key(Name), Local, Effect.Value(Name)) ?? Effect.Value(Name));
            }

            Count++;
        }

        return Count;
    }

    private static unsafe void Put(EffectSlot* Slots, ref int Count, uint Kind, params double[] Values)
    {
        Slots[Count].Kind = Kind;
        for (int Index = 0; Index < Values.Length; Index++)
        {
            Slots[Count].Values[Index] = (float)Values[Index];
        }

        Count++;
    }

    private static unsafe void Process(nint Chain, float[] Buffer, int Frames, IEnumerable<ClipEffect> Effects, TimelineClip? Clip, double Local)
    {
        EffectSlot* Slots = stackalloc EffectSlot[MaximumSlots];
        int Count = Fill(Effects, Slots, MaximumSlots, Clip, Local);
        if (Count == 0)
        {
            return;
        }

        fixed (float* Samples = Buffer)
        {
            MediaCore.ChainProcess(Chain, Samples, (uint)Frames, Slots, (uint)Count);
        }
    }

    private void Balance(float[] Buffer, int Frames, object Owner, double Gain, double Pan)
    {
        double Left = Math.Min(1, 1 - Pan) * Gain;
        double Right = Math.Min(1, 1 + Pan) * Gain;
        double Before = LastGain.GetValueOrDefault(Owner, Gain);
        LastGain[Owner] = Gain;
        for (int Frame = 0; Frame < Frames; Frame++)
        {
            double Blend = Before + (Gain - Before) * Frame / Frames;
            double Scale = Gain <= 0 ? 0 : Blend / Gain;
            Buffer[Frame * 2] = (float)(Buffer[Frame * 2] * Left * Scale);
            Buffer[Frame * 2 + 1] = (float)(Buffer[Frame * 2 + 1] * Right * Scale);
        }
    }

    private void Ramp(float[] Buffer, int Frames, object Owner, double Gain)
    {
        double Before = LastGain.GetValueOrDefault(Owner, Gain);
        LastGain[Owner] = Gain;
        for (int Frame = 0; Frame < Frames; Frame++)
        {
            float Level = (float)(Before + (Gain - Before) * Frame / Frames);
            Buffer[Frame * 2] *= Level;
            Buffer[Frame * 2 + 1] *= Level;
        }
    }

    private static void Add(float[] Into, float[] From, int Length, double Gain)
    {
        float Level = (float)Gain;
        Span<float> Target = Into.AsSpan(0, Length);
        ReadOnlySpan<float> Source = From.AsSpan(0, Length);
        int Index = 0;
        if (System.Numerics.Vector.IsHardwareAccelerated)
        {
            System.Numerics.Vector<float> Scale = new(Level);
            for (; Index <= Length - System.Numerics.Vector<float>.Count; Index += System.Numerics.Vector<float>.Count)
            {
                (new System.Numerics.Vector<float>(Target[Index..]) + new System.Numerics.Vector<float>(Source[Index..]) * Scale).CopyTo(Target[Index..]);
            }
        }

        for (; Index < Length; Index++)
        {
            Target[Index] += Source[Index] * Level;
        }
    }

    private static double Peak(float[] Buffer, int Length)
    {
        ReadOnlySpan<float> Samples = Buffer.AsSpan(0, Length);
        float Most = 0;
        int Index = 0;
        if (System.Numerics.Vector.IsHardwareAccelerated && Length >= System.Numerics.Vector<float>.Count)
        {
            System.Numerics.Vector<float> Loudest = System.Numerics.Vector<float>.Zero;
            for (; Index <= Length - System.Numerics.Vector<float>.Count; Index += System.Numerics.Vector<float>.Count)
            {
                Loudest = System.Numerics.Vector.Max(Loudest, System.Numerics.Vector.Abs(new System.Numerics.Vector<float>(Samples[Index..])));
            }

            for (int Lane = 0; Lane < System.Numerics.Vector<float>.Count; Lane++)
            {
                Most = Math.Max(Most, Loudest[Lane]);
            }
        }

        for (; Index < Length; Index++)
        {
            Most = Math.Max(Most, Math.Abs(Samples[Index]));
        }

        return Most;
    }

    private static void Grow(ref float[] Buffer, int Length)
    {
        if (Buffer.Length < Length)
        {
            Buffer = new float[Length];
        }
    }

    public static async Task<string> RenderFileAsync(ProjectState Project, string FilePath, CancellationToken Cancellation, IProgress<double>? Progress = null)
    {
        ProjectState Flat = await PrepareAsync(Project);
        await Task.Run(() => Render(Flat, FilePath, Cancellation, Progress), Cancellation);
        return FilePath;
    }

    public static async Task RenderStreamAsync(ProjectState Project, Stream Output, CancellationToken Cancellation)
    {
        ProjectState Flat = await PrepareAsync(Project);
        await Task.Run(() => Write(Flat, Output, 0, Cancellation, null), Cancellation);
    }

    private static async Task<ProjectState> PrepareAsync(ProjectState Project)
    {
        ProjectState Flat = ProjectService.Flatten(Project);
        foreach (string Source in Flat.EveryClip.Where(Clip => Clip.Kind == MediaKind.Audio).Select(Clip => Clip.FilePath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            await AudioCache.EnsureAsync(new MediaAsset { FilePath = Source, Kind = MediaKind.Audio });
        }

        foreach (TimelineClip Clip in Flat.EveryClip.Where(Clip => Clip.Kind == MediaKind.Audio && (Clip.VoiceIsolation > 0 || Clip.DialogueLeveler)))
        {
            await AudioCache.TreatedAsync(Clip);
        }

        return Flat;
    }

    private static void Write(ProjectState Project, Stream Output, nint Meter, CancellationToken Cancellation, IProgress<double>? Progress)
    {
        const int Block = 4096;
        long Total = (long)Math.Ceiling(Project.Duration * Rate);
        using AudioMixer Mixer = new(Project);
        Mixer.Loudness = Meter;
        float[] Buffer = new float[Block * Channels];
        using BinaryWriter Writer = new(Output, System.Text.Encoding.UTF8, true);
        WriteHeader(Writer, Total);
        for (long Frame = 0; Frame < Total; Frame += Block)
        {
            Cancellation.ThrowIfCancellationRequested();
            int Count = (int)Math.Min(Block, Total - Frame);
            Mixer.Render(Frame / (double)Rate, Buffer, Count);
            Writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(Buffer.AsSpan(0, Count * Channels)));
            Progress?.Report(Frame / (double)Math.Max(1, Total));
        }
    }

    private static void Render(ProjectState Project, string FilePath, CancellationToken Cancellation, IProgress<double>? Progress)
    {
        long Total = (long)Math.Ceiling(Project.Duration * Rate);
        nint Meter = Project.LoudnessTarget < 0 ? MediaCore.LoudnessNew(Rate, Channels) : 0;
        using (FileStream Output = File.Create(FilePath))
        {
            Write(Project, Output, Meter, Cancellation, Progress);
        }

        if (Meter == 0)
        {
            return;
        }

        double Measured = MediaCore.LoudnessRead(Meter, 0);
        MediaCore.LoudnessFree(Meter);
        if (Measured > -70)
        {
            Normalize(FilePath, Total, Track.DecibelsToGain(Project.LoudnessTarget - Measured));
        }
    }

    public static double Measure(ProjectState Project)
    {
        const int Block = 4096;
        using AudioMixer Mixer = new(Project);
        Mixer.Loudness = MediaCore.LoudnessNew(Rate, Channels);
        float[] Buffer = new float[Block * Channels];
        long Total = (long)Math.Ceiling(Project.Duration * Rate);
        for (long Frame = 0; Frame < Total; Frame += Block)
        {
            Mixer.Render(Frame / (double)Rate, Buffer, (int)Math.Min(Block, Total - Frame));
        }

        double Level = MediaCore.LoudnessRead(Mixer.Loudness, 0);
        MediaCore.LoudnessFree(Mixer.Loudness);
        Mixer.Loudness = 0;
        return Level;
    }

    public static async Task<SoundReport> ListenAsync(ProjectState Project, double From, double To, int Steps, CancellationToken Cancellation)
    {
        ProjectState Flat = await PrepareAsync(Project);
        return await Task.Run(() => Listen(Flat, Project.Tracks.Count, From, To, Steps, Cancellation), Cancellation);
    }

    private static SoundReport Listen(ProjectState Project, int OwnTracks, double From, double To, int Steps, CancellationToken Cancellation)
    {
        const int Block = Rate / 20;
        long First = (long)(From * Rate);
        int Blocks = Math.Max(1, (int)Math.Ceiling((To - From) * Rate / Block));
        Steps = Math.Clamp(Steps, 1, Blocks);
        int[] Counts = new int[Steps];
        double[] Mix = new double[Steps];
        Dictionary<Track, double[]> Tracks = Project.Tracks.Where(Track => Track.Kind == TrackKind.Audio).ToDictionary(Track => Track, _ => new double[Steps]);
        double Loudest = 0;
        using AudioMixer Mixer = new(Project);
        nint Meter = MediaCore.LoudnessNew(Rate, Channels);
        try
        {
            Mixer.Loudness = Meter;
            float[] Buffer = new float[Block * Channels];
            for (int Index = 0; Index < Blocks; Index++)
            {
                Cancellation.ThrowIfCancellationRequested();
                Mixer.Render((First + (long)Index * Block) / (double)Rate, Buffer, Block);
                int Step = (int)((long)Index * Steps / Blocks);
                Counts[Step]++;
                Mix[Step] += Mixer.MasterPeak * Mixer.MasterPeak;
                Loudest = Math.Max(Loudest, Mixer.MasterPeak);
                foreach ((Track Track, double Peak) in Mixer.Peaks)
                {
                    Tracks[Track][Step] += Peak * Peak;
                }
            }

            double Decibels(double Power) => Math.Round(Math.Max(Config.SilenceDb, 10 * Math.Log10(Math.Max(Power, 1e-12))), 1);
            List<double> Levels(double[] Sums) => [.. Sums.Select((Sum, Step) => Decibels(Sum / Counts[Step]))];
            return new SoundReport(Math.Round(Math.Max(-70, MediaCore.LoudnessRead(Meter, 0)), 1), Decibels(Loudest * Loudest),
                [.. Enumerable.Range(0, Steps).Select(Step => Math.Round(From + Math.Ceiling(Step * (double)Blocks / Steps) * Block / Rate, 2))], Levels(Mix),
                [.. Project.Tracks.Select((Track, Index) => (Track, Index)).Where(Item => Tracks.TryGetValue(Item.Track, out double[]? Sums) && Sums.Any(Sum => Sum > 0))
                    .Select(Item => new TrackSound(Item.Index < OwnTracks ? Item.Index : null, Item.Track.Name, Levels(Tracks[Item.Track])))]);
        }
        finally
        {
            Mixer.Loudness = 0;
            MediaCore.LoudnessFree(Meter);
        }
    }

    private static unsafe void Normalize(string FilePath, long Total, double Gain)
    {
        const int Block = 4096;
        nint Chain = MediaCore.ChainNew(Rate, Channels);
        EffectSlot Ceiling = new() { Kind = 6 };
        Ceiling.Values[0] = -1;
        uint Delay = MediaCore.ChainLatency(&Ceiling, 1, Rate);
        string Temporary = $"{FilePath}.normalized";
        using (FileStream Input = File.OpenRead(FilePath))
        using (FileStream Output = File.Create(Temporary))
        using (BinaryWriter Writer = new(Output))
        {
            Input.Position = 44;
            WriteHeader(Writer, Total);
            float[] Buffer = new float[Block * Channels];
            long Written = -Delay;
            for (long Frame = 0; Frame < Total + Delay; Frame += Block)
            {
                int Count = (int)Math.Min(Block, Total + Delay - Frame);
                Span<byte> Raw = System.Runtime.InteropServices.MemoryMarshal.AsBytes(Buffer.AsSpan(0, Count * Channels));
                int Filled = Input.ReadAtLeast(Raw, Raw.Length, false);
                Raw[Filled..].Clear();
                float Scale = (float)Gain;
                for (int Index = 0; Index < Count * Channels; Index++)
                {
                    Buffer[Index] *= Scale;
                }

                fixed (float* Samples = Buffer)
                {
                    MediaCore.ChainProcess(Chain, Samples, (uint)Count, &Ceiling, 1);
                }

                long First = Math.Max(0, -Written);
                long Last = Math.Min(Count, Total - Written);
                if (Last > First)
                {
                    Writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(Buffer.AsSpan((int)First * Channels, (int)(Last - First) * Channels)));
                }

                Written += Count;
            }
        }

        MediaCore.ChainFree(Chain);
        File.Move(Temporary, FilePath, true);
    }

    private static void WriteHeader(BinaryWriter Writer, long Frames)
    {
        long Bytes = Frames * Channels * sizeof(float);
        Writer.Write("RIFF"u8);
        Writer.Write((uint)Math.Min(uint.MaxValue, 36 + Bytes));
        Writer.Write("WAVEfmt "u8);
        Writer.Write(16);
        Writer.Write((short)3);
        Writer.Write((short)Channels);
        Writer.Write(Rate);
        Writer.Write(Rate * Channels * sizeof(float));
        Writer.Write((short)(Channels * sizeof(float)));
        Writer.Write((short)32);
        Writer.Write("data"u8);
        Writer.Write((uint)Math.Min(uint.MaxValue, Bytes));
    }
}
