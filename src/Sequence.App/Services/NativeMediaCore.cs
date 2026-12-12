using System.Runtime.InteropServices;

namespace Sequence.App.Services;

public sealed class NativeMediaCore
{
    private const string LibraryName = "sequence_media_core";

    public bool IsAvailable { get; }
    public uint ApiVersion { get; }

    public NativeMediaCore()
    {
        if (!NativeLibrary.TryLoad(LibraryName, out nint Handle))
        {
            return;
        }

        NativeLibrary.Free(Handle);
        IsAvailable = true;
        ApiVersion = GetApiVersion();
    }

    public double TransitionCurve(TransitionCurveKind Kind, double Progress)
    {
        return IsAvailable
            ? GetTransitionCurve((uint)Kind, Progress)
            : Math.Clamp(Progress, 0, 1);
    }

    public ulong EstimateOutputBytes(double DurationSeconds, uint VideoKilobitsPerSecond, uint AudioKilobitsPerSecond)
    {
        return IsAvailable
            ? GetOutputSizeEstimate(DurationSeconds, VideoKilobitsPerSecond, AudioKilobitsPerSecond)
            : (ulong)Math.Max(0, DurationSeconds * (VideoKilobitsPerSecond + AudioKilobitsPerSecond) * 125);
    }

    [DllImport(LibraryName, EntryPoint = "sequence_media_core_api_version")]
    private static extern uint GetApiVersion();

    [DllImport(LibraryName, EntryPoint = "sequence_transition_curve")]
    private static extern double GetTransitionCurve(uint Kind, double Progress);

    [DllImport(LibraryName, EntryPoint = "sequence_estimate_output_bytes")]
    private static extern ulong GetOutputSizeEstimate(double DurationSeconds, uint VideoKilobitsPerSecond, uint AudioKilobitsPerSecond);
}

public enum TransitionCurveKind : uint
{
    Linear,
    Smooth,
    Cosine
}


[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
internal unsafe struct EffectSlot
{
    public uint Kind;
    public fixed float Values[16];
}

internal static unsafe class MediaCore
{
    private const string LibraryName = "sequence_media_core";

    private static readonly Lazy<bool> Loaded = new(() => NativeLibrary.TryLoad(LibraryName, typeof(MediaCore).Assembly, null, out _));

    public static bool IsAvailable => Loaded.Value;

    [DllImport(LibraryName, EntryPoint = "sequence_chain_new")]
    public static extern nint ChainNew(double Rate, uint Channels);

    [DllImport(LibraryName, EntryPoint = "sequence_chain_free")]
    public static extern void ChainFree(nint Chain);

    [DllImport(LibraryName, EntryPoint = "sequence_chain_process")]
    public static extern void ChainProcess(nint Chain, float* Samples, uint Frames, EffectSlot* Slots, uint Count);

    [DllImport(LibraryName, EntryPoint = "sequence_chain_latency")]
    public static extern uint ChainLatency(EffectSlot* Slots, uint Count, double Rate);

    [DllImport(LibraryName, EntryPoint = "sequence_loudness_new")]
    public static extern nint LoudnessNew(double Rate, uint Channels);

    [DllImport(LibraryName, EntryPoint = "sequence_loudness_free")]
    public static extern void LoudnessFree(nint Meter);

    [DllImport(LibraryName, EntryPoint = "sequence_loudness_add")]
    public static extern void LoudnessAdd(nint Meter, float* Samples, uint Frames, uint Channels);

    [DllImport(LibraryName, EntryPoint = "sequence_loudness_read")]
    public static extern double LoudnessRead(nint Meter, uint Which);

    [DllImport(LibraryName, EntryPoint = "sequence_stretch_new")]
    public static extern nint StretchNew(uint Channels);

    [DllImport(LibraryName, EntryPoint = "sequence_stretch_free")]
    public static extern void StretchFree(nint Stretcher);

    [DllImport(LibraryName, EntryPoint = "sequence_stretch_reset")]
    public static extern void StretchReset(nint Stretcher, double Position);

    [DllImport(LibraryName, EntryPoint = "sequence_stretch_render")]
    public static extern void StretchRender(nint Stretcher, float* Source, ulong SourceFrames, uint Channels, double Rate, float* Output, uint OutputFrames);

    [DllImport(LibraryName, EntryPoint = "sequence_correlate")]
    public static extern long Correlate(float* Reference, uint ReferenceLength, float* Other, uint OtherLength);

    [DllImport(LibraryName, EntryPoint = "sequence_spectrum")]
    public static extern void Spectrum(float* Samples, uint Size, float* Bins);
}
