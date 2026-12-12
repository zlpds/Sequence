using System.Runtime.InteropServices;
using Sequence.App.Models;
using Sequence.App.Services;
using Vortice.Multimedia;
using Vortice.XAudio2;

namespace Sequence.App.Engine;

internal sealed unsafe class AudioPlayer : IDisposable
{
    private const int BlockFrames = 480;
    private const int Queued = 4;
    private readonly IXAudio2 Device;
    private readonly IXAudio2MasteringVoice Master;
    private readonly IXAudio2SourceVoice Voice;
    private readonly nint[] Buffers = new nint[Queued];
    private readonly float[] Block = new float[BlockFrames * AudioMixer.Channels];
    private readonly AutoResetEvent Drained = new(false);
    private readonly object Gate = new();
    private Thread? Feeder;
    private volatile bool Running;
    private int Slot;
    private double Position;
    private double Step = 1;
    private double StartTime;
    private ulong StartSamples;
    private long Fed;
    private readonly float[] Tap = new float[4096];
    private int TapCursor;

    public AudioPlayer(AudioMixer Mixer)
    {
        this.Mixer = Mixer;
        Device = XAudio2.XAudio2Create();
        Master = Device.CreateMasteringVoice(AudioMixer.Channels, AudioMixer.Rate);
        Voice = Device.CreateSourceVoice(WaveFormat.CreateIeeeFloatWaveFormat(AudioMixer.Rate, AudioMixer.Channels), false);
        for (int Index = 0; Index < Queued; Index++)
        {
            Buffers[Index] = Marshal.AllocHGlobal(Block.Length * sizeof(float));
        }
    }

    public AudioMixer Mixer { get; }

    public bool Playing => Running;

    public double Time => StartTime + (Voice.State.SamplesPlayed - StartSamples) * Step / AudioMixer.Rate;

    public Dictionary<Track, double> Peaks { get; private set; } = [];

    public Dictionary<Guid, double> BusPeaks { get; private set; } = [];

    public double MasterPeak { get; private set; }

    public double Momentary { get; private set; } = -144;

    public double ShortTerm { get; private set; } = -144;

    public void Play(double At, double Rate)
    {
        Stop();
        Mixer.Reset();
        if (Mixer.Loudness != 0)
        {
            MediaCore.LoudnessFree(Mixer.Loudness);
        }

        Mixer.Loudness = MediaCore.LoudnessNew(AudioMixer.Rate, AudioMixer.Channels);
        (Position, Step, StartTime, StartSamples) = (At, Rate, At, Voice.State.SamplesPlayed);
        Running = true;
        Feeder = new Thread(Feed) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Sequence audio" };
        Feeder.Start();
        Voice.Start();
    }

    public void Stop()
    {
        if (!Running && Feeder is null)
        {
            return;
        }

        Running = false;
        Drained.Set();
        Feeder?.Join();
        Feeder = null;
        Voice.Stop();
        Voice.FlushSourceBuffers();
        for (int Wait = 0; Wait < 50 && Voice.State.BuffersQueued > 0; Wait++)
        {
            Thread.Sleep(1);
        }
    }

    private void Feed()
    {
        while (Running)
        {
            while (Running && Voice.State.BuffersQueued < Queued)
            {
                lock (Gate)
                {
                    Mixer.Render(Position, Block, BlockFrames, Step);
                }

                Position += BlockFrames * Step / AudioMixer.Rate;
                lock (Tap)
                {
                    for (int Frame = 0; Frame < BlockFrames; Frame++)
                    {
                        Tap[TapCursor] = (Block[Frame * 2] + Block[Frame * 2 + 1]) / 2;
                        TapCursor = (TapCursor + 1) % Tap.Length;
                    }
                }

                Marshal.Copy(Block, 0, Buffers[Slot], Block.Length);
                Voice.SubmitSourceBuffer(new AudioBuffer(Buffers[Slot], (uint)(Block.Length * sizeof(float)), BufferFlags.None));
                Slot = (Slot + 1) % Queued;
                Peaks = new Dictionary<Track, double>(Mixer.Peaks);
                BusPeaks = new Dictionary<Guid, double>(Mixer.BusPeaks);
                MasterPeak = Mixer.MasterPeak;
                if (++Fed % 10 == 0 && Mixer.Loudness != 0)
                {
                    Momentary = MediaCore.LoudnessRead(Mixer.Loudness, 1);
                    ShortTerm = MediaCore.LoudnessRead(Mixer.Loudness, 2);
                }
            }

            Drained.WaitOne(3);
        }
    }

    public float[] Spectrum()
    {
        float[] Recent = new float[Tap.Length];
        lock (Tap)
        {
            for (int Index = 0; Index < Tap.Length; Index++)
            {
                Recent[Index] = Running ? Tap[(TapCursor + Index) % Tap.Length] : 0;
            }
        }

        float[] Bins = new float[Tap.Length / 2];
        fixed (float* Samples = Recent)
        fixed (float* Output = Bins)
        {
            MediaCore.Spectrum(Samples, (uint)Recent.Length, Output);
        }

        return Bins;
    }

    public void Dispose()
    {
        Stop();
        Voice.DestroyVoice();
        Voice.Dispose();
        Master.DestroyVoice();
        Master.Dispose();
        Device.Dispose();
        foreach (nint Buffer in Buffers)
        {
            Marshal.FreeHGlobal(Buffer);
        }

        if (Mixer.Loudness != 0)
        {
            MediaCore.LoudnessFree(Mixer.Loudness);
            Mixer.Loudness = 0;
        }

        Mixer.Dispose();
    }
}
