using Flyleaf.FFmpeg;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using static Flyleaf.FFmpeg.Raw;
using ID3D11Device = Vortice.Direct3D11.ID3D11Device;
using ID3D11DeviceContext = Vortice.Direct3D11.ID3D11DeviceContext;

namespace Sequence.App.Engine;

internal static unsafe class Gpu
{
    private static readonly object StartGate = new();
    private static bool Tried;
    private static long ReadbackCount;

    public static readonly object Gate = new();

    public static ID3D11Device Device { get; private set; } = null!;
    public static ID3D11DeviceContext Context { get; private set; } = null!;
    public static AVBufferRef* HardwareDevice { get; private set; }
    public static bool IsReady { get; private set; }
    public static bool IsHardware { get; private set; }
    public static string? Failure { get; private set; }

    public static long Readbacks => Interlocked.Read(ref ReadbackCount);

    public static bool Start()
    {
        lock (StartGate)
        {
            if (Tried)
            {
                return IsReady;
            }

            Tried = true;
            try
            {
                LoadLibraries(Path.Combine(AppContext.BaseDirectory, Config.VideoLibraryFolder), LoadProfile.All);
                av_log_set_level(LogLevel.Quiet);
                FeatureLevel[] Levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
                ID3D11Device? Created;
                IsHardware = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, Levels, out Created).Success;
                if (!IsHardware && D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, Levels, out Created).Failure)
                {
                    D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, Levels, out Created).CheckError();
                }

                Device = Created!;
                Context = Device.ImmediateContext;
                using (ID3D11Multithread Multithread = Device.QueryInterface<ID3D11Multithread>())
                {
                    Multithread.SetMultithreadProtected(true);
                }

                HardwareDevice = IsHardware ? CreateHardwareDevice() : null;
                IsReady = true;
            }
            catch (Exception Error)
            {
                Failure = Error.Message;
            }

            return IsReady;
        }
    }

    public static void CountReadback() => Interlocked.Increment(ref ReadbackCount);

    private static AVBufferRef* CreateHardwareDevice()
    {
        AVBufferRef* Buffer = av_hwdevice_ctx_alloc(AVHWDeviceType.D3D11VA);
        if (Buffer == null)
        {
            return null;
        }

        AVD3D11VADeviceContext* Hardware = (AVD3D11VADeviceContext*)((AVHWDeviceContext*)Buffer->data)->hwctx;
        Hardware->device = (Flyleaf.FFmpeg.ID3D11Device*)Device.NativePointer;
        Hardware->device_context = (Flyleaf.FFmpeg.ID3D11DeviceContext*)Context.NativePointer;
        if (av_hwdevice_ctx_init(Buffer) < 0)
        {
            av_buffer_unref(&Buffer);
            return null;
        }

        Device.AddRef();
        Context.AddRef();
        return Buffer;
    }
}
