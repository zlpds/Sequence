using System.Diagnostics;
using System.Globalization;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;

internal static class AudioChecks
{
    private const int Rate = AudioMixer.Rate;

    public static async Task RunAsync(string Ffmpeg, string Folder)
    {
        MediaAsset Tone = await Make(Ffmpeg, Folder, "tone.wav", "aevalsrc='0.5*sin(2*PI*440*t)|0.5*sin(2*PI*440*t)':d=6", null);
        MediaAsset Hiss = await Make(Ffmpeg, Folder, "hiss.wav", "anoisesrc=color=white:amplitude=0.05:duration=4", null);
        Check(Tone.PcmPath is not null && File.Exists(Tone.PcmPath) && Tone.Peaks is { Length: > 500 }, "Importing sound should decode it once for the mixer and keep its waveform");
        MediaAsset Again = new() { FilePath = Tone.FilePath, Kind = MediaKind.Audio };
        MediaImportService.RestoreCached(Again);
        Check(Again.Peaks is { Length: > 500 } && Again.PcmPath == Tone.PcmPath, "The waveform and decoded sound should come back from the disk cache");

        ProjectState Single = Scene(Clip(Tone, 0, 0, 2));
        float[] Played = Render(Single, 0.5, 0.5);
        double Level = Rms(Played);
        Check(Math.Abs(Level - 0.5 / Math.Sqrt(2)) < 0.02, $"A half-scale tone should mix at its own level, got {Level:0.000}");

        ProjectState Cut = Scene(Clip(Tone, 0, 0, 1), Clip(Tone, 1, 2.3712, 1));
        float[] Around = Render(Cut, 0.99, 0.02);
        float Normal = (float)(2 * Math.PI * 440 / Rate * 0.5) * 1.2f;
        float Jump = Steepest(Around);
        Check(Jump <= Normal, $"A cut between two points of a tone shouldn't click, the steepest step is {Jump:0.0000} against {Normal:0.0000}");
        ProjectState Split = Scene(Clip(Tone, 0, 0, 1), Clip(Tone, 1, 1, 1));
        Check(Math.Abs(Rms(Render(Split, 0.995, 0.01)) - 0.5 / Math.Sqrt(2)) < 0.03, "A plain split shouldn't dip at the cut");

        TimelineClip Fading = Clip(Tone, 0, 0, 2);
        Fading.Animation = [new("Volume", 0, 1, KeyEasing.Linear), new("Volume", 2, 0, KeyEasing.Linear)];
        ProjectState Envelope = Scene(Fading);
        float[] Preview = Render(Envelope, 0, 2, 480);
        string Exported = Path.Combine(Folder, "envelope.wav");
        await AudioMixer.RenderFileAsync(Envelope, Exported, CancellationToken.None);
        float[] FromFile = ReadWav(Exported);
        double Gap = Preview.Zip(FromFile).Max(Pair => Math.Abs(Pair.First - Pair.Second));
        Check(Rms(Preview[..(Rate / 4 * 2)]) > Rms(Preview[(Rate * 3 / 2 * 2)..]) * 3 && Gap < 0.01, $"A volume envelope should play the same in preview and export, they differ by {Gap:0.0000}");

        ProjectState Sent = Scene(Clip(Tone, 0, 0, 1));
        AudioBus Room = new() { Name = "Reverb", Effects = [new ClipEffect { Kind = "AudioReverb", Values = new() { ["Amount"] = 1 } }] };
        Sent.Buses.Add(Room);
        Track Source = Sent.Tracks.Single(Track => Track.Kind == TrackKind.Audio);
        float[] Dry = Render(Sent, 1.05, 0.3);
        string Plain = Path.Combine(Folder, "dry.wav");
        await AudioMixer.RenderFileAsync(Sent, Plain, CancellationToken.None);
        Source.Sends.Add(new TrackSend { BusId = Room.Id, LevelDb = 0 });
        float[] Wet = Render(Sent, 0, 1.35)[(int)(1.05 * Rate * 2)..];
        Check(Rms(Dry) < 1e-4 && Rms(Wet) > 0.005, $"A send to a reverb bus should leave a tail after the clip ends, got {Rms(Wet):0.0000}");
        string Tail = Path.Combine(Folder, "tail.wav");
        await AudioMixer.RenderFileAsync(Sent, Tail, CancellationToken.None);
        Check(Rms(ReadWav(Tail)[(Rate / 2)..]) > Rms(ReadWav(Plain)[(Rate / 2)..]) * 1.05, "The reverb bus should be in the export too");

        ProjectState Fast = Scene(Clip(Tone, 0, 0, 4));
        Fast.EveryClip.Single().Speed = 2;
        float[] Quick = Render(Fast, 0.5, 1);
        Check(Math.Abs(Crossings(Quick) / 2.0 - 440) < 10, $"Doubling the speed with pitch kept should stay at 440 Hz, got {Crossings(Quick) / 2.0:0}");
        Fast.EveryClip.Single().PreservePitch = false;
        Check(Math.Abs(Crossings(Render(Fast, 0.5, 1)) / 2.0 - 880) < 10, "Doubling the speed without keeping pitch should go up an octave");

        ProjectState Cleaned = Scene(Clip(Hiss, 0, 0, 4));
        double Before = Rms(Render(Cleaned, 2, 1));
        Cleaned.EveryClip.Single().Effects.Add(new ClipEffect { Kind = "NoiseReduction", Values = new() { ["Reduction"] = 24 } });
        double After = Rms(Render(Cleaned, 0, 3)[(2 * Rate * 2)..]);
        Check(After < Before * 0.4, $"Noise reduction should turn hiss down, it went from {Before:0.0000} to {After:0.0000}");
        TimelineClip Shaped = Clip(Tone, 0, 0, 2);
        Shaped.Effects.Add(new ClipEffect { Kind = "ParametricEq", Values = new() { ["MidFrequency"] = 440, ["MidGain"] = 12, ["MidQ"] = 2 } });
        Shaped.Effects.Add(new ClipEffect { Kind = "DeEsser" });
        Check(Rms(Render(Scene(Shaped), 1, 0.5)) > Level * 3, "A 12 dB bell on the tone should make it much louder");

        ProjectState Loud = Scene(Clip(await Make(Ffmpeg, Folder, "quiet.wav", "sine=frequency=997:duration=8", "volume=0.05"), 0, 0, 8));
        Loud.LoudnessTarget = -14;
        string Normalized = Path.Combine(Folder, "normalized.wav");
        await new FfmpegExportService().ExportAsync(Loud, Normalized, FfmpegExportService.Presets[1], new Progress<double>(), CancellationToken.None);
        double Measured = await Integrated(Ffmpeg, Normalized);
        Check(Math.Abs(Measured - -14) < 0.5, $"Normalizing to -14 LUFS should land within 0.5 LU, FFmpeg measured {Measured:0.0}");
        ProjectState Piped = Scene(Clip(Tone, 0, 0, 2));
        string PipedVideo = Path.Combine(Folder, "piped.mp4");
        string PipedSound = Path.Combine(Folder, "piped.wav");
        await new FfmpegExportService().ExportAsync(Piped, PipedVideo, FfmpegExportService.Presets[3], new Progress<double>(), CancellationToken.None);
        await new FfmpegExportService().ExportAsync(Piped, PipedSound, FfmpegExportService.Presets[1], new Progress<double>(), CancellationToken.None);
        double Streamed = await Integrated(Ffmpeg, PipedVideo);
        double Written = await Integrated(Ffmpeg, PipedSound);
        Check(Written > -40 && Math.Abs(Streamed - Written) < 0.5, $"A video export should carry the same mix as a sound export, got {Streamed:0.0} and {Written:0.0} LUFS");

        TimelineClip Backwards = Clip(await Make(Ffmpeg, Folder, "sweep.wav", "aevalsrc='0.5*sin(2*PI*(200+400*t)*t)|0.5*sin(2*PI*(200+400*t)*t)':d=2", null), 0, 0, 2);
        Backwards.Reverse = true;
        float[] Reversed = Render(Scene(Backwards), 0, 2);
        Check(Crossings(Reversed[..(Rate / 2 * 2)]) > Crossings(Reversed[(Rate * 3 / 2 * 2)..]) * 1.5, "A reversed sweep should start high and fall");
        CheckSpeedWhilePlaying(Backwards.Asset!);
        CheckPlayer(Single);
        CheckPlugins(Tone);
        CheckProcessor(Tone);
        CheckCompoundSpeed(Tone);
        await CheckMulticamAsync(await Make(Ffmpeg, Folder, "room.wav", "anoisesrc=color=pink:amplitude=0.3:duration=30", "volume='0.3+0.7*abs(sin(t*3))':eval=frame"));
        CheckDucking(Tone, await Make(Ffmpeg, Folder, "line.wav", "aevalsrc='if(between(t,2,4),0.3*sin(2*PI*1000*t),0)|if(between(t,2,4),0.3*sin(2*PI*1000*t),0)':d=6", null));
        await CheckCleanupAsync(Hiss, await Make(Ffmpeg, Folder, "uneven.wav", "aevalsrc='if(lt(t,3),0.03,0.4)*sin(2*PI*300*t)|if(lt(t,3),0.03,0.4)*sin(2*PI*300*t)':d=6", null));
        await ProjectChecks.OnUi(() => CheckBounceAsync(Tone, Folder));
        await CheckAnalysisAsync(Ffmpeg, Folder);
        await CheckSpeakingAsync(Folder);
        Console.WriteLine("Audio checks passed");
    }

    private static async Task CheckAnalysisAsync(string Ffmpeg, string Folder)
    {
        MediaAsset Talk = await Make(Ffmpeg, Folder, "talk.wav", "aevalsrc='if(lt(mod(t,3),2),0.3*sin(2*PI*300*t),0.0005*sin(2*PI*50*t))':d=9", null);
        List<(double From, double To)> Quiet = AudioAnalysis.Silences(AudioCache.Source(Talk.PcmPath)!, 0, 9, 0.5);
        Check(Quiet.Count == 3 && Quiet.Zip([2.0, 5.0, 8.0]).All(Pair => Math.Abs(Pair.First.From - Pair.Second) < 0.03 && Math.Abs(Pair.First.To - Pair.Second - 1) < 0.03),
            $"Three one-second gaps in a tone should read as three silences, got {string.Join(", ", Quiet)}");

        Sequence.App.ViewModels.MainViewModel Editor = new();
        Editor.Project.Assets.Add(Talk);
        TimelineClip Spoken = Clip(Talk, 0, 0, 9);
        Editor.Project.Tracks[1].Clips.Add(Spoken);
        Editor.NotifyTimelineChanged();
        Editor.Select([Spoken], Spoken);
        await Editor.RemoveSilencesAsync();
        List<TimelineClip> Left = [.. Editor.Project.Tracks[1].Clips.OrderBy(Item => Item.Start)];
        Check(Left.Count == 4 && Math.Abs(Left.Sum(Item => Item.Duration) - (9 - 3 * (1 - 2 * Sequence.App.Config.SilenceBreathSeconds))) < 0.05 && Near(Left[^1].End, Left.Sum(Item => Item.Duration)),
            $"Removing silences should cut each gap down to a short breath and close it up, left {Left.Count} clips over {Left.Sum(Item => Item.Duration):0.00} s");

        MediaAsset Clicks = await Make(Ffmpeg, Folder, "clicks.wav", "aevalsrc='if(lt(mod(t+0.25,0.5),0.03),0.8*sin(2*PI*1000*t),0)':d=20", null);
        Sequence.App.ViewModels.MainViewModel Music = new();
        Music.Project.Assets.Add(Clicks);
        TimelineClip Song = Clip(Clicks, 10, 0, 20);
        Music.Project.Tracks[1].Clips.Add(Song);
        Music.NotifyTimelineChanged();
        Music.Select([Song], Song);
        await Music.DetectBeatsAsync();
        List<double> Beats = Clicks.Beats;
        Check(Beats.Count is >= 38 and <= 41 && Beats.All(Beat => Math.Abs((Beat - 0.25) / 0.5 - Math.Round((Beat - 0.25) / 0.5)) * 0.5 < 0.025),
            $"A click every half second should give a beat on each click, got {Beats.Count}: {string.Join(" ", Beats.Take(6).Select(Beat => Beat.ToString("0.00", CultureInfo.InvariantCulture)))}");
        Check(Near(Music.Snap(10.765, []), 10.75) && Near(Music.Snap(10.765, [Song]), 10.765), "Clips and the playhead should snap to the beats of music on the timeline");
        Music.Undo();
        Check(Music.Project.Assets.Single().Beats.Count == 0, "Finding beats should undo");
    }

    private static async Task CheckSpeakingAsync(string Folder)
    {
        List<SpeakingVoice> Voices = TextToSpeech.Voices();
        if (Voices.Count == 0)
        {
            Console.WriteLine("No Windows voices here, so text to speech wasn't checked");
            return;
        }

        string Said = Path.Combine(Folder, "said.wav");
        await TextToSpeech.SaveAsync("Testing one two three", Voices[0], 0, Said);
        MediaAsset Voice = new() { FilePath = Said, Kind = MediaKind.Audio };
        await MediaImportService.ProbeAsync(Voice);
        Check(Voice.Duration is > 0.5 and < 10, $"Text to speech should write a short spoken WAV, got {Voice.Duration:0.00} s");
    }

    private static void CheckDucking(MediaAsset Music, MediaAsset Line)
    {
        ProjectState Project = Scene(Clip(Music, 0, 0, 6));
        Track Voice = new() { Name = "A2", Kind = TrackKind.Audio };
        Voice.Clips.Add(Clip(Line, 0, 0, 6));
        Project.Tracks.Add(Voice);
        Project.Assets.Add(Line);
        Track Bed = Project.Tracks[1];
        Bed.Duck = true;
        Bed.DuckDb = -15;
        float[] Mix = Render(Project, 0, 6);
        double Clear = Amplitude(Mix, 0.5, 1.5, 440);
        double Under = Amplitude(Mix, 2.5, 3.5, 440);
        double Back = Amplitude(Mix, 5.2, 5.9, 440);
        Check(Math.Abs(Clear - 0.5) < 0.03 && Math.Abs(Under - 0.5 * Math.Pow(10, -15 / 20.0)) < 0.03 && Math.Abs(Back - 0.5) < 0.05 && Math.Abs(Amplitude(Mix, 2.5, 3.5, 1000) - 0.3) < 0.03,
            $"Music marked to duck should drop 15 dB under the voice and come back after, got {Clear:0.000}, {Under:0.000} and {Back:0.000}");
    }

    private static async Task CheckCleanupAsync(MediaAsset Hiss, MediaAsset Uneven)
    {
        TimelineClip Noisy = Clip(Hiss, 0, 0, 4);
        double Before = Rms(Render(Scene(Noisy), 1, 2));
        Noisy.VoiceIsolation = 1;
        Check(await AudioCache.TreatedAsync(Noisy) is { } Isolated && File.Exists(Isolated), "Voice isolation should process the sound in the background");
        double After = Rms(Render(Scene(Noisy), 1, 2));
        Check(After < Before * 0.3, $"Voice isolation should take hiss away, it went from {Before:0.0000} to {After:0.0000}");

        Sequence.App.Services.PluginService Host = new(Path.Combine(Path.GetTempPath(), $"SequenceModels-{Guid.NewGuid():N}"));
        Host.RegisterAudioModel(new Halver());
        TimelineClip Modelled = Clip(Hiss, 0, 0, 4);
        (Modelled.VoiceIsolation, Modelled.VoiceModel) = (1, "smoke.halver");
        await AudioCache.TreatedAsync(Modelled);
        double Halved = Rms(Render(Scene(Modelled), 1, 2));
        Check(Math.Abs(Halved - Before / 2) < Before * 0.05, $"A voice model from a plugin should process the sound, got {Halved:0.0000} against {Before / 2:0.0000}");

        TimelineClip Levelled = Clip(Uneven, 0, 0, 6);
        double Spread = Rms(Render(Scene(Levelled), 4, 1.5)) / Rms(Render(Scene(Levelled), 1, 1.5));
        Levelled.DialogueLeveler = true;
        await AudioCache.TreatedAsync(Levelled);
        double Evened = Rms(Render(Scene(Levelled), 4, 1.5)) / Rms(Render(Scene(Levelled), 1, 1.5));
        Check(Spread > 10 && Evened < Spread / 3, $"The dialogue leveller should bring quiet and loud parts closer, the gap went from {Spread:0.0}x to {Evened:0.0}x");
    }

    private static async Task CheckBounceAsync(MediaAsset Tone, string Folder)
    {
        Sequence.App.ViewModels.MainViewModel Editor = new();
        Editor.Project.Assets.Add(Tone);
        TimelineClip Played = Clip(Tone, 0, 0, 2);
        Played.Volume = 0.5;
        Editor.Project.Tracks[1].Clips.Add(Played);
        Editor.NotifyTimelineChanged();
        double Before = Rms(Render(Editor.Project, 0.5, 1));
        await Editor.BounceTrackAsync(Editor.Project.Tracks[1], Path.Combine(Folder, "Bounces"));
        List<Track> Lanes = Editor.Project.Tracks.Where(Track => Track.Kind == TrackKind.Audio).ToList();
        double After = Rms(Render(Editor.Project, 0.5, 1));
        Check(Lanes.Count == 2 && Lanes[0].Mute && Lanes[1].Clips.Count == 1 && Math.Abs(After - Before) < 0.01,
            $"Bouncing a track should put the same sound on a new track and mute the original, got {After:0.000} against {Before:0.000}");
    }

    private sealed class Halver : Sequence.PluginSdk.IAudioModel
    {
        public string Id => "smoke.halver";
        public string DisplayName => "Halver";

        public Task<float[]> ProcessAsync(float[] Samples, int SampleRate, int Channels, IProgress<double> Progress, CancellationToken CancellationToken) =>
            Task.FromResult(Samples.Select(Sample => Sample / 2).ToArray());
    }

    private static double Amplitude(float[] Samples, double From, double To, double Frequency)
    {
        double Real = 0;
        double Imaginary = 0;
        int First = (int)(From * Rate);
        int Last = (int)(To * Rate);
        for (int Frame = First; Frame < Last; Frame++)
        {
            double Phase = 2 * Math.PI * Frequency * Frame / Rate;
            Real += Samples[Frame * 2] * Math.Cos(Phase);
            Imaginary += Samples[Frame * 2] * Math.Sin(Phase);
        }

        return 2 * Math.Sqrt(Real * Real + Imaginary * Imaginary) / (Last - First);
    }

    private static async Task CheckMulticamAsync(MediaAsset Room)
    {
        Sequence.App.ViewModels.MainViewModel Editor = new();
        Editor.Project.Assets.Add(Room);
        (double Start, double In)[] Angles = [(0, 0), (5, 1.3), (12, 2.71), (20, 0.5)];
        List<TimelineClip> Clips = [.. Angles.Select(Angle => Clip(Room, Angle.Start, Angle.In, 10))];
        foreach (TimelineClip Angle in Clips)
        {
            Editor.Project.Tracks[1].Clips.Add(Angle);
        }

        Editor.NotifyTimelineChanged();
        Editor.Select(Clips, Clips[0]);
        await Editor.SyncByAudioAsync();
        double Event = Clips[0].Start - Clips[0].InPoint;
        double Worst = Clips.Max(Angle => Math.Abs(Angle.Start - Angle.InPoint - Event));
        Check(Worst < 1 / 30.0, $"Four angles synced by sound should line up within a frame, the worst is {Worst * 1000:0.0} ms off");
    }

    private sealed class Quieter : Sequence.PluginSdk.IAudioEffect
    {
        public string Id => "smoke.quieter";
        public string DisplayName => "Quieter";
        public Sequence.PluginSdk.EffectTarget Target => Sequence.PluginSdk.EffectTarget.Audio;
        public IReadOnlyList<Sequence.PluginSdk.EffectParameter> Parameters { get; } = [new("Gain", "Gain", 0, 1, 0.5)];
        public Sequence.PluginSdk.IAudioProcessor CreateProcessor(int SampleRate, int Channels) => new Processor();

        private sealed class Processor : Sequence.PluginSdk.IAudioProcessor
        {
            public void Process(Span<float> Samples, int Frames, IReadOnlyDictionary<string, double> Values)
            {
                foreach (ref float Sample in Samples)
                {
                    Sample *= (float)Values["Gain"];
                }
            }

            public void Dispose()
            {
            }
        }
    }

    private static void CheckSpeedWhilePlaying(MediaAsset Sweep)
    {
        TimelineClip Playing = Clip(Sweep, 0, 0, 2);
        Playing.Speed = 1.5;
        using AudioMixer Mixer = new(Scene(Playing));
        const int Block = 480;
        float[] Buffer = new float[Block * 2];
        List<float> After = [];
        for (int Index = 0; Index < 100; Index++)
        {
            if (Index == 80)
            {
                Playing.Speed = 0.75;
            }

            Mixer.Render(Index * Block / (double)Rate, Buffer, Block);
            if (Index >= 80)
            {
                After.AddRange(Buffer);
            }
        }

        double Pitch = Crossings([.. After]) / 2.0 / 0.2;
        Check(Math.Abs(Pitch - 740) < 60, $"Changing the speed while playing should move the sound to its new place, expected about 740 Hz and got {Pitch:0}");
    }

    private static void CheckCompoundSpeed(MediaAsset Tone)
    {
        ProjectState Project = Scene();
        Project.Assets.Add(Tone);
        SequenceState Inner = new();
        TimelineClip Played = Clip(Tone, 0, 0, 2);
        Played.PreservePitch = false;
        Inner.Tracks[1].Clips.Add(Played);
        Project.Sequences.Add(Inner);
        Project.Tracks[0].Clips.Add(new TimelineClip { Kind = MediaKind.Sequence, SequenceId = Inner.Id, OutPoint = 2, Speed = 2 });
        ProjectState Flat = ProjectService.Flatten(Project);
        float[] During = Render(Flat, 0.2, 0.6);
        float[] After = Render(Flat, 1.1, 0.4);
        int Crossings = AudioChecks.Crossings(During);
        Check(Rms(During) > 0.2 && Rms(After) < 0.01 && Math.Abs(Crossings - 0.6 * 880 * 2) < 40,
            $"A compound clip at double speed should play its sound twice as fast, it had {Crossings} crossings and {Rms(After):0.000} left over");
    }

    private static void CheckProcessor(MediaAsset Tone)
    {
        PluginService Host = new(Path.Combine(Path.GetTempPath(), $"SequenceProcessor-{Guid.NewGuid():N}"));
        Host.RegisterEffect(new Quieter());
        TimelineClip Processed = Clip(Tone, 0, 0, 2);
        Processed.Effects.Add(new ClipEffect { Kind = "plugin:smoke.quieter", Values = { ["Gain"] = 0.25 } });
        double Level = Rms(Render(Scene(Processed), 0.5, 0.5));
        EffectCatalog.Unregister("plugin:smoke.quieter");
        Check(Math.Abs(Level - 0.125 / Math.Sqrt(2)) < 0.01, $"A plugin sound effect should run in the mixer, the level is {Level:0.000}");
    }

    private static void CheckPlugins(MediaAsset Tone)
    {
        string Fake = Path.Combine(Path.GetDirectoryName(Tone.FilePath)!, "Broken.vst3");
        File.WriteAllBytes(Fake, [1, 2, 3, 4]);
        string? Reason = null;
        Vst3Bridge.Failure += Message => Reason = Message;
        using (Vst3Bridge Broken = new(Fake, 2, Rate))
        {
            Check(Broken.Failed && Reason is { Length: > 0 } && !Broken.Process(new float[512], 256), "A plugin that won't load should be turned off with a reason, not take Sequence down");
        }

        if (Vst3Plugins.Installed().FirstOrDefault(Plugin => Plugin.Contains("Element-FX", StringComparison.OrdinalIgnoreCase)) is not { } Installed)
        {
            Console.WriteLine("No test VST3 effect installed, skipping the live plugin check");
            return;
        }

        using Vst3Bridge Bridge = new(Installed, 2, Rate);
        Check(!Bridge.Failed, $"{Path.GetFileName(Installed)} should load in its own process: {Bridge.Message}");
        float[] Block = new float[4096 * 2];
        for (int Index = 0; Index < Block.Length; Index++)
        {
            Block[Index] = (float)(0.3 * Math.Sin(Index / 2 * 2 * Math.PI * 440 / Rate));
        }

        for (int Round = 0; Round < 12; Round++)
        {
            Check(Bridge.Process(Block, 4096) && Block.All(float.IsFinite), $"{Path.GetFileName(Installed)} should process audio");
        }

        Process.GetProcessById(Bridge.HostId).Kill();
        Thread.Sleep(200);
        Check(!Bridge.Process(Block, 1024) && Bridge.Failed, "A plugin whose process dies should be turned off");
    }

    private static void CheckPlayer(ProjectState Project)
    {
        AudioPlayer Player;
        try
        {
            Player = new AudioPlayer(new AudioMixer(Project));
        }
        catch (SharpGen.Runtime.SharpGenException)
        {
            Console.WriteLine("No sound device, skipping the live player check");
            return;
        }

        Player.Play(0.2, 1);
        Thread.Sleep(300);
        Console.Error.WriteLine($"PLAYER playing at {Player.Time:0.000}");
        Check(Player.Time > 0.25 && Player.MasterPeak > 0.1, $"The live player should move and carry sound, it is at {Player.Time:0.000} with a peak of {Player.MasterPeak:0.00}");
        Player.Play(1, 1);
        Thread.Sleep(100);
        Player.Stop();
        Player.Dispose();
    }

    private static async Task<MediaAsset> Make(string Ffmpeg, string Folder, string Name, string Source, string? Filter)
    {
        string FilePath = Path.Combine(Folder, Name);
        List<string> Arguments = ["-y", "-f", "lavfi", "-i", Source];
        if (Filter is not null)
        {
            Arguments.AddRange(["-af", Filter]);
        }

        Arguments.AddRange(["-ar", "48000", "-ac", "2", FilePath]);
        await Run(Ffmpeg, [.. Arguments]);
        MediaAsset Asset = new() { FilePath = FilePath, Name = Name, Kind = MediaKind.Audio };
        await MediaImportService.ProbeAsync(Asset);
        return Asset;
    }

    private static bool Near(double First, double Second) => Math.Abs(First - Second) < 0.005;

    private static TimelineClip Clip(MediaAsset Asset, double Start, double In, double Length) =>
        new() { Asset = Asset, AssetId = Asset.Id, FilePath = Asset.FilePath, Kind = MediaKind.Audio, Start = Start, InPoint = In, OutPoint = In + Length };

    private static ProjectState Scene(params TimelineClip[] Clips)
    {
        ProjectState Project = new();
        foreach (TimelineClip Clip in Clips)
        {
            Project.Tracks[1].Clips.Add(Clip);
            if (Clip.Asset is { } Asset && !Project.Assets.Contains(Asset))
            {
                Project.Assets.Add(Asset);
            }
        }

        return Project;
    }

    private static float[] Render(ProjectState Project, double Start, double Seconds, int Block = 1024)
    {
        using AudioMixer Mixer = new(Project);
        int Total = (int)(Seconds * Rate);
        float[] Output = new float[Total * 2];
        float[] Buffer = new float[Block * 2];
        for (int Frame = 0; Frame < Total; Frame += Block)
        {
            int Count = Math.Min(Block, Total - Frame);
            Mixer.Render(Start + Frame / (double)Rate, Buffer, Count);
            Array.Copy(Buffer, 0, Output, Frame * 2, Count * 2);
        }

        return Output;
    }

    private static double Rms(float[] Samples) => Samples.Length == 0 ? 0 : Math.Sqrt(Samples.Sum(Value => (double)Value * Value) / Samples.Length);

    private static float Steepest(float[] Samples)
    {
        float Most = 0;
        for (int Index = 2; Index < Samples.Length; Index += 2)
        {
            Most = Math.Max(Most, Math.Abs(Samples[Index] - Samples[Index - 2]));
        }

        return Most;
    }

    private static int Crossings(float[] Samples)
    {
        int Count = 0;
        for (int Index = 2; Index < Samples.Length; Index += 2)
        {
            Count += (Samples[Index - 2] < 0) != (Samples[Index] < 0) ? 1 : 0;
        }

        return Count;
    }

    private static float[] ReadWav(string FilePath)
    {
        byte[] Bytes = File.ReadAllBytes(FilePath);
        float[] Samples = new float[(Bytes.Length - 44) / 4];
        Buffer.BlockCopy(Bytes, 44, Samples, 0, Samples.Length * 4);
        return Samples;
    }

    private static async Task<double> Integrated(string Ffmpeg, string FilePath)
    {
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in new[] { "-hide_banner", "-nostats", "-i", FilePath, "-af", "ebur128", "-f", "null", "-" })
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        string Text = await Process.StandardError.ReadToEndAsync();
        await Process.WaitForExitAsync();
        string Line = Text.Split('\n').Last(Line => Line.TrimStart().StartsWith("I:", StringComparison.Ordinal));
        return double.Parse(Line.Split(':')[1].Replace("LUFS", "").Trim(), CultureInfo.InvariantCulture);
    }

    private static async Task Run(string Ffmpeg, params string[] Arguments)
    {
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in Arguments)
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        string Error = await Process.StandardError.ReadToEndAsync();
        await Process.WaitForExitAsync();
        Check(Process.ExitCode == 0, Error);
    }

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
