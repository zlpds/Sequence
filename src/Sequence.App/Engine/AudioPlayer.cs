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
    private const int Ring = Queued * 2;
    private readonly IXAudio2 Device;
    private readonly IXAudio2MasteringVoice Master;
    private readonly IXAudio2SourceVoice Voice;
    private readonly nint[] Buffers = new nint[Ring];
    private readonly float[] Block = new float[BlockFrames * AudioMixer.Channels];
    private bool Reported;
    private readonly AutoResetEvent Wake = new(false);
    private readonly object Gate = new();
    private readonly Thread Feeder;
    private volatile bool Running;
    private volatile bool Closed;
    private int Slot;
    private double Position;
    private double Step = 1;
    private double StartTime;
    private ulong StartSamples;
    private long Fed;
    private readonly float[] Tap = new float[4096];
    private int TapCursor;

    internal static bool Silent { get; set; }

    public AudioPlayer(AudioMixer Mixer)
    {
        this.Mixer = Mixer;
        Device = XAudio2.XAudio2Create();
        Master = Device.CreateMasteringVoice(AudioMixer.Channels, AudioMixer.Rate);
        if (Silent)
        {
            Master.SetVolume(0);
        }
        Voice = Device.CreateSourceVoice(WaveFormat.CreateIeeeFloatWaveFormat(AudioMixer.Rate, AudioMixer.Channels), false);
        for (int Index = 0; Index < Ring; Index++)
        {
            Buffers[Index] = Marshal.AllocHGlobal(Block.Length * sizeof(float));
        }

        Feeder = new Thread(Feed) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Sequence audio" };
        Feeder.Start();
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
        lock (Gate)
        {
            Running = false;
            Voice.Stop();
            Voice.FlushSourceBuffers();
            Mixer.Reset();
            if (Mixer.Loudness != 0)
            {
                MediaCore.LoudnessFree(Mixer.Loudness);
            }

            Mixer.Loudness = MediaCore.LoudnessNew(AudioMixer.Rate, AudioMixer.Channels);
            (Position, Step, StartTime, StartSamples) = (At, Rate, At, Voice.State.SamplesPlayed);
            Running = true;
        }

        Voice.Start();
        Wake.Set();
    }

    public void Stop()
    {
        if (!Running)
        {
            return;
        }

        lock (Gate)
        {
            Running = false;
        }

        Voice.Stop();
        Voice.FlushSourceBuffers();
    }

    private void Feed()
    {
        while (!Closed)
        {
            try
            {
                Fill();
            }
            catch (Exception Error) when (Error is not OutOfMemoryException)
            {
                Failed(Error);
                Thread.Sleep(100);
            }

            Wake.WaitOne(Running ? 3 : Timeout.Infinite);
        }
    }

    private void Failed(Exception Error)
    {
        if (!Reported)
        {
            Reported = true;
            Services.CrashReporter.Write(Error, "error", "Sound playback hit an error and Sequence kept going.");
        }
    }

    private void Fill()
    {
        while (Running && Voice.State.BuffersQueued < Queued)
        {
            lock (Gate)
            {
                if (!Running)
                {
                    break;
                }

                try
                {
                    Mixer.Render(Position, Block, BlockFrames, Step);
                }
                catch (Exception Error) when (Error is not OutOfMemoryException)
                {
                    Array.Clear(Block);
                    Failed(Error);
                }

                Position += BlockFrames * Step / AudioMixer.Rate;
                Marshal.Copy(Block, 0, Buffers[Slot], Block.Length);
                Voice.SubmitSourceBuffer(new AudioBuffer(Buffers[Slot], (uint)(Block.Length * sizeof(float)), BufferFlags.None));
                Slot = (Slot + 1) % Ring;
                if (++Fed % 2 == 0)
                {
                    Peaks = new Dictionary<Track, double>(Mixer.Peaks);
                    BusPeaks = new Dictionary<Guid, double>(Mixer.BusPeaks);
                    MasterPeak = Mixer.MasterPeak;
                }

                if (Fed % 10 == 0 && Mixer.Loudness != 0)
                {
                    Momentary = MediaCore.LoudnessRead(Mixer.Loudness, 1);
                    ShortTerm = MediaCore.LoudnessRead(Mixer.Loudness, 2);
                }
            }

            lock (Tap)
            {
                for (int Frame = 0; Frame < BlockFrames; Frame++)
                {
                    Tap[TapCursor] = (Block[Frame * 2] + Block[Frame * 2 + 1]) / 2;
                    TapCursor = (TapCursor + 1) % Tap.Length;
                }
            }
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
        Closed = true;
        Wake.Set();
        Feeder.Join(1000);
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
