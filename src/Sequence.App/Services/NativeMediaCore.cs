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

