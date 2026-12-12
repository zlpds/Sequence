using System.Runtime.InteropServices;

namespace Sequence.App.Services;

public sealed unsafe class Recorder : IDisposable
{
    private const int Rate = 48000;
    private const int Channels = 2;
    private const int BufferCount = 6;
    private const int BufferBytes = Rate / 10 * Channels * sizeof(short);
    private const uint EventCallback = 0x00050000;
    private const uint Done = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormat
    {
        public ushort Tag;
        public ushort Channels;
        public uint SamplesPerSecond;
        public uint BytesPerSecond;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public nint Data;
        public uint Length;
        public uint Recorded;
        public nint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nint Reserved;
    }

    private readonly nint Device;
    private readonly Header* Headers;
    private readonly AutoResetEvent Signal = new(false);
    private readonly FileStream Output;
    private readonly Thread Worker;
    private volatile bool Running = true;
    private long Written;

    private Recorder(string FilePath)
    {
        WaveFormat Format = new() { Tag = 1, Channels = Channels, SamplesPerSecond = Rate, BytesPerSecond = Rate * Channels * sizeof(short), BlockAlign = Channels * sizeof(short), BitsPerSample = 16 };
        int Result = waveInOpen(out Device, -1, ref Format, Signal.SafeWaitHandle.DangerousGetHandle(), 0, EventCallback);
        if (Result != 0)
        {
            throw new InvalidOperationException(Result == 2 ? "There's no microphone or line input to record from." : $"The input device wouldn't open (error {Result}).");
        }

        FilePath = Path.GetFullPath(FilePath);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        Output = File.Create(FilePath);
        Output.Write(new byte[44]);
        Headers = (Header*)NativeMemory.AllocZeroed((nuint)(sizeof(Header) * BufferCount));
        for (int Index = 0; Index < BufferCount; Index++)
        {
            Headers[Index].Data = (nint)NativeMemory.AllocZeroed(BufferBytes);
            Headers[Index].Length = BufferBytes;
            waveInPrepareHeader(Device, &Headers[Index], (uint)sizeof(Header));
            waveInAddBuffer(Device, &Headers[Index], (uint)sizeof(Header));
        }

        Worker = new Thread(Collect) { IsBackground = true, Name = "Sequence recorder" };
        Worker.Start();
        waveInStart(Device);
        this.FilePath = FilePath;
    }

    public string FilePath { get; }

    public double Seconds => Written / (double)(Rate * Channels * sizeof(short));

    public double Level { get; private set; }

    public static int Devices => waveInGetNumDevs();

    public static Recorder Start(string FilePath) => new(FilePath);

    private void Collect()
    {
        while (Running)
        {
            Signal.WaitOne(50);
            for (int Index = 0; Index < BufferCount; Index++)
            {
                Header* Buffer = &Headers[Index];
                if ((Buffer->Flags & Done) == 0 || Buffer->Recorded == 0)
                {
                    continue;
                }

                Span<byte> Bytes = new((void*)Buffer->Data, (int)Buffer->Recorded);
                lock (Output)
                {
                    Output.Write(Bytes);
                    Written += Bytes.Length;
                }

                short Loudest = 0;
                foreach (short Sample in MemoryMarshal.Cast<byte, short>(Bytes))
                {
                    Loudest = Math.Max(Loudest, Sample == short.MinValue ? short.MaxValue : Math.Abs(Sample));
                }

                Level = Loudest / 32768.0;
                Buffer->Recorded = 0;
                if (Running)
                {
                    waveInAddBuffer(Device, Buffer, (uint)sizeof(Header));
                }
            }
        }
    }

    public string Stop()
    {
        if (!Running)
        {
            return FilePath;
        }

        Running = false;
        waveInStop(Device);
        waveInReset(Device);
        Worker.Join();
        for (int Index = 0; Index < BufferCount; Index++)
        {
            Header* Buffer = &Headers[Index];
            if (Buffer->Recorded > 0)
            {
                Output.Write(new ReadOnlySpan<byte>((void*)Buffer->Data, (int)Buffer->Recorded));
                Written += Buffer->Recorded;
            }

            waveInUnprepareHeader(Device, Buffer, (uint)sizeof(Header));
            NativeMemory.Free((void*)Buffer->Data);
        }

        NativeMemory.Free(Headers);
        waveInClose(Device);
        using (BinaryWriter Writer = new(Output, System.Text.Encoding.ASCII, true))
        {
            Output.Position = 0;
            Writer.Write("RIFF"u8);
            Writer.Write((uint)(36 + Written));
            Writer.Write("WAVEfmt "u8);
            Writer.Write(16);
            Writer.Write((short)1);
            Writer.Write((short)Channels);
            Writer.Write(Rate);
            Writer.Write(Rate * Channels * sizeof(short));
            Writer.Write((short)(Channels * sizeof(short)));
            Writer.Write((short)16);
            Writer.Write("data"u8);
            Writer.Write((uint)Written);
        }

        Output.Dispose();
        return FilePath;
    }

    public void Dispose() => Stop();

    [DllImport("winmm.dll")]
    private static extern int waveInGetNumDevs();

    [DllImport("winmm.dll")]
    private static extern int waveInOpen(out nint Device, int DeviceId, ref WaveFormat Format, nint Callback, nint Instance, uint Flags);

    [DllImport("winmm.dll")]
    private static extern int waveInPrepareHeader(nint Device, Header* Buffer, uint Size);

    [DllImport("winmm.dll")]
    private static extern int waveInUnprepareHeader(nint Device, Header* Buffer, uint Size);

    [DllImport("winmm.dll")]
    private static extern int waveInAddBuffer(nint Device, Header* Buffer, uint Size);

    [DllImport("winmm.dll")]
    private static extern int waveInStart(nint Device);

    [DllImport("winmm.dll")]
    private static extern int waveInStop(nint Device);

    [DllImport("winmm.dll")]
    private static extern int waveInReset(nint Device);

    [DllImport("winmm.dll")]
    private static extern int waveInClose(nint Device);
}
