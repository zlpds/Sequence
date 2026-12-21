using Flyleaf.FFmpeg;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using static Flyleaf.FFmpeg.Raw;
using ID3D11Device = Vortice.Direct3D11.ID3D11Device;
using ID3D11DeviceContext = Vortice.Direct3D11.ID3D11DeviceContext;
using ID3D11Texture2D = Vortice.Direct3D11.ID3D11Texture2D;

namespace Sequence.App.Engine;

internal static unsafe class Gpu
{
    private static readonly Lock StartGate = new();
    private static bool Tried;
    private static long ReadbackCount;

    public static readonly Lock Gate = new();

    public static ID3D11Device Device { get; private set; } = null!;
    public static ID3D11DeviceContext Context { get; private set; } = null!;
    public static AVBufferRef* HardwareDevice { get; private set; }
    public static AVBufferRef* SeparateHardwareDevice { get; private set; }
    public static ID3D11Device? DecodeDevice { get; private set; }
    public static ID3D11DeviceContext? DecodeContext { get; private set; }
    public static bool IsReady { get; private set; }
    public static bool IsHardware { get; private set; }
    public static bool IsSoftware => IsReady && !IsHardware;
    public static string? Failure { get; private set; }

    public static string? Notice { get; private set; }

    private static readonly FeatureLevel[] Levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
    private static string StartingPath => Path.Combine(Config.DataFolder, "engine-starting");

    public static long Readbacks => Interlocked.Read(ref ReadbackCount);

    internal static IEnumerable<(DriverType Driver, DeviceCreationFlags Flags)> Candidates(bool Compatibility)
    {
        if (!Compatibility)
        {
            yield return (DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport);
            yield return (DriverType.Hardware, DeviceCreationFlags.BgraSupport);
        }

        yield return (DriverType.Warp, DeviceCreationFlags.BgraSupport);
    }

    public static bool Start()
    {
        lock (StartGate)
        {
            if (Tried)
            {
                return IsReady;
            }

            Tried = true;
            bool CrashedLastTime = File.Exists(StartingPath);
            if (CrashedLastTime && !EngineSettings.Current.CompatibilityMode)
            {
                EngineSettings.Current.CompatibilityMode = true;
                EngineSettings.Current.Save();
                Notice = "The video engine crashed while starting last time, so Sequence switched to compatibility mode. You can turn it off in Settings.";
            }

            try
            {
                Directory.CreateDirectory(Config.DataFolder);
                File.WriteAllText(StartingPath, "");
                LoadLibraries(Path.Combine(AppContext.BaseDirectory, Config.VideoLibraryFolder), LoadProfile.All);
                av_log_set_level(LogLevel.Quiet);
                foreach ((DriverType Driver, DeviceCreationFlags Flags) in Candidates(EngineSettings.Current.CompatibilityMode))
                {
                    if (D3D11.D3D11CreateDevice(null, Driver, Flags, Levels, out ID3D11Device? Created).Failure || Created is null)
                    {
                        continue;
                    }

                    try
                    {
                        Compositor.Probe(Created);
                    }
                    catch (Exception Error) when (Error is SharpGen.Runtime.SharpGenException or InvalidOperationException)
                    {
                        Failure = Error.Message;
                        Created.Dispose();
                        continue;
                    }

                    Device = Created;
                    Context = Device.ImmediateContext;
                    using (ID3D11Multithread Multithread = Device.QueryInterface<ID3D11Multithread>())
                    {
                        Multithread.SetMultithreadProtected(true);
                    }

                    IsHardware = Driver == DriverType.Hardware;
                    if (Flags.HasFlag(DeviceCreationFlags.VideoSupport))
                    {
                        HardwareDevice = CreateHardwareDevice(Device, Context);
                        (DecodeDevice, DecodeContext) = CreateDecodeDevice(Flags);
                        SeparateHardwareDevice = DecodeDevice is null ? null : CreateHardwareDevice(DecodeDevice, DecodeContext!);
                    }

                    IsReady = true;
                    break;
                }

                Failure = IsReady ? null : Failure ?? "No Direct3D 11 device could be created.";
                if (!IsReady)
                {
                    Confirm();
                }
            }
            catch (Exception Error)
            {
                Failure = Error.Message;
            }

            return IsReady;
        }
    }

    public static void Confirm()
    {
        try
        {
            File.Delete(StartingPath);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void CountReadback() => Interlocked.Increment(ref ReadbackCount);

    // Windows reads this when the first device is made, and it moves Direct3D 9 and 11 to the same card.
    internal static void PickCard(string Program, string Choice, bool Changed = false)
    {
        string? Wanted = Choice switch
        {
            "Fastest" => "GpuPreference=2;",
            "Power saving" => "GpuPreference=1;",
            _ => null
        };
        if (Wanted is null && !Changed)
        {
            return;
        }

        try
        {
            using Microsoft.Win32.RegistryKey Key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            if (Wanted is null)
            {
                Key.DeleteValue(Program, false);
            }
            else if (Key.GetValue(Program) as string != Wanted)
            {
                Key.SetValue(Program, Wanted);
            }
        }
        catch (Exception Error) when (Error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
        }
    }

    public static string AdapterName
    {
        get
        {
            using Vortice.DXGI.IDXGIDevice Graphics = Device.QueryInterface<Vortice.DXGI.IDXGIDevice>();
            using Vortice.DXGI.IDXGIAdapter Adapter = Graphics.GetAdapter();
            return Adapter.Description.Description;
        }
    }

    private static bool? P010Value;

    public static bool SupportsP010 => P010Value ??= Device.CheckFormatSupport(Vortice.DXGI.Format.P010) is var Support
        && Support.HasFlag(FormatSupport.Texture2D) && Support.HasFlag(FormatSupport.ShaderSample);

    private static (ID3D11Device?, ID3D11DeviceContext?) CreateDecodeDevice(DeviceCreationFlags Flags)
    {
        try
        {
            using Vortice.DXGI.IDXGIDevice Graphics = Device.QueryInterface<Vortice.DXGI.IDXGIDevice>();
            using Vortice.DXGI.IDXGIAdapter Adapter = Graphics.GetAdapter();
            if (D3D11.D3D11CreateDevice(Adapter, DriverType.Unknown, Flags, Levels, out ID3D11Device? Decoder).Failure || Decoder is null)
            {
                return (null, null);
            }

            using (ID3D11Multithread Multithread = Decoder.QueryInterface<ID3D11Multithread>())
            {
                Multithread.SetMultithreadProtected(true);
            }

            using ID3D11Texture2D Probe = Decoder.CreateTexture2D(new Texture2DDescription(Vortice.DXGI.Format.NV12, 64, 64, 1, 1, BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.Shared));
            using Vortice.DXGI.IDXGIResource Shared = Probe.QueryInterface<Vortice.DXGI.IDXGIResource>();
            using ID3D11Texture2D Opened = Device.OpenSharedResource<ID3D11Texture2D>(Shared.SharedHandle);
            return (Decoder, Decoder.ImmediateContext);
        }
        catch (SharpGen.Runtime.SharpGenException)
        {
            return (null, null);
        }
    }

    internal static AVBufferRef* CreateHardwareDevice(ID3D11Device Device, ID3D11DeviceContext Context)
    {
        AVBufferRef* Buffer = av_hwdevice_ctx_alloc(AVHWDeviceType.D3D11VA);
        if (Buffer == null)
        {
            return null;
        }

        // FFmpeg releases these when the buffer is freed, including when init fails.
        Device.AddRef();
        Context.AddRef();
        AVD3D11VADeviceContext* Hardware = (AVD3D11VADeviceContext*)((AVHWDeviceContext*)Buffer->data)->hwctx;
        Hardware->device = (Flyleaf.FFmpeg.ID3D11Device*)Device.NativePointer;
        Hardware->device_context = (Flyleaf.FFmpeg.ID3D11DeviceContext*)Context.NativePointer;
        if (av_hwdevice_ctx_init(Buffer) < 0)
        {
            av_buffer_unref(&Buffer);
            return null;
        }

        return Buffer;
    }
}
