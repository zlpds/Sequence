using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct3D11;
using Vortice.Direct3D9;
using Vortice.DXGI;
using Format = Vortice.DXGI.Format;
using PresentParameters = Vortice.Direct3D9.PresentParameters;
using QueryType = Vortice.Direct3D11.QueryType;

namespace Sequence.App.Engine;

internal sealed class ViewerSurface : IDisposable
{
    private static IDirect3DDevice9Ex? Device9;
    private readonly ID3D11Texture2D?[] Textures = new ID3D11Texture2D?[2];
    private readonly ID3D11RenderTargetView?[] Targets = new ID3D11RenderTargetView?[2];
    private readonly ID3D11ShaderResourceView?[] Views = new ID3D11ShaderResourceView?[2];
    private readonly IDirect3DSurface9?[] Shared = new IDirect3DSurface9?[2];
    private readonly ID3D11Query?[] Fences = new ID3D11Query?[2];
    private readonly ID3D11Query?[] Spans = new ID3D11Query?[2];
    private readonly ID3D11Query?[] Starts = new ID3D11Query?[2];
    private readonly ID3D11Query?[] Ends = new ID3D11Query?[2];
    private IDirect3DSurface9? Back;
    private int Drawn = -1;
    private int Waiting = -1;

    public ViewerSurface()
    {
        Image.IsFrontBufferAvailableChanged += (_, _) => Attach();
    }

    public D3DImage Image { get; } = new();
    private ID3D11Texture2D? Staging;
    private WriteableBitmap? Copy;

    public bool Copying { get; set; }

    public ImageSource Source => (ImageSource?)Copy ?? Image;

    public ID3D11ShaderResourceView? Picture => Drawn < 0 || Textures[Drawn] is not { } Texture ? null : Views[Drawn] ??= Gpu.Device.CreateShaderResourceView(Texture);
    public int Width { get; private set; }
    public int Height { get; private set; }
    public long Presented { get; private set; }

    public double LockMilliseconds { get; set; }

    public double GpuMilliseconds { get; private set; }

    public bool Busy => Waiting >= 0 && !Poll();

    public bool Present(int NewWidth, int NewHeight, Func<ID3D11RenderTargetView, bool> Draw)
    {
        if (NewWidth != Width || NewHeight != Height || Textures[0] is null)
        {
            Rebuild(NewWidth, NewHeight);
        }

        int Next = Copying ? 0 : (Drawn + 1) % 2;
        lock (Gpu.Gate)
        {
            Spans[Next] ??= Gpu.Device.CreateQuery(new QueryDescription(QueryType.TimestampDisjoint));
            Starts[Next] ??= Gpu.Device.CreateQuery(new QueryDescription(QueryType.Timestamp));
            Ends[Next] ??= Gpu.Device.CreateQuery(new QueryDescription(QueryType.Timestamp));
            Gpu.Context.Begin(Spans[Next]!);
            Gpu.Context.End(Starts[Next]!);
        }

        bool Drew = Draw(Targets[Next]!);
        lock (Gpu.Gate)
        {
            Gpu.Context.End(Ends[Next]!);
            Gpu.Context.End(Spans[Next]!);
            if (!Drew)
            {
                return false;
            }

            Fences[Next] ??= Gpu.Device.CreateQuery(new QueryDescription(QueryType.Event));
            Gpu.Context.End(Fences[Next]!);
            Gpu.Context.Flush();
        }

        (Drawn, Waiting) = (Next, Next);
        Poll(Copying ? double.PositiveInfinity : Config.PresentSpinMilliseconds);
        return true;
    }

    public bool Poll(double SpinMilliseconds = 0)
    {
        if (Waiting < 0)
        {
            return false;
        }

        long Started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            bool Done;
            lock (Gpu.Gate)
            {
                Done = Gpu.Context.IsDataAvailable(Fences[Waiting]!);
            }

            if (Done)
            {
                break;
            }

            if (System.Diagnostics.Stopwatch.GetElapsedTime(Started).TotalMilliseconds >= SpinMilliseconds)
            {
                return false;
            }

            Thread.Yield();
        }

        int Ready = Waiting;
        Measure(Ready);
        if (Copying)
        {
            CopyOut(Ready);
        }
        else
        {
            long Locking = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!Image.IsFrontBufferAvailable)
            {
                return false;
            }

            if (!Image.TryLock(new Duration(TimeSpan.FromMilliseconds(1))))
            {
                Image.Unlock();
                return false;
            }

            LockMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(Locking).TotalMilliseconds;
            Vortice.Direct3D9.Rect Area = new(0, 0, Width, Height);
            Device9!.StretchRect(Shared[Ready]!, Area, Back!, Area, TextureFilter.None);
            Image.AddDirtyRect(new Int32Rect(0, 0, Width, Height));
            Image.Unlock();
        }

        Waiting = -1;
        Presented++;
        return true;
    }

    public void Dispose()
    {
        Release();
    }

    private unsafe void Measure(int Slot)
    {
        QueryDataTimestampDisjoint Timing;
        ulong Start;
        ulong End;
        lock (Gpu.Gate)
        {
            if (Gpu.Context.GetData(Spans[Slot]!, (nint)(&Timing), (uint)sizeof(QueryDataTimestampDisjoint), AsyncGetDataFlags.DoNotFlush).Failure
                || Gpu.Context.GetData(Starts[Slot]!, (nint)(&Start), sizeof(ulong), AsyncGetDataFlags.DoNotFlush).Code != 0
                || Gpu.Context.GetData(Ends[Slot]!, (nint)(&End), sizeof(ulong), AsyncGetDataFlags.DoNotFlush).Code != 0)
            {
                return;
            }
        }

        if (!Timing.Disjoint && Timing.Frequency > 0 && End >= Start)
        {
            GpuMilliseconds = (End - Start) * 1000.0 / Timing.Frequency;
        }
    }

    private void Rebuild(int NewWidth, int NewHeight)
    {
        Release();
        Width = Math.Max(2, NewWidth);
        Height = Math.Max(2, NewHeight);
        if (!Copying)
        {
            try
            {
                Device9 ??= CreateDevice9();
                for (int Index = 0; Index < 2; Index++)
                {
                    Textures[Index] = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1,
                        BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.Shared));
                    Targets[Index] = Gpu.Device.CreateRenderTargetView(Textures[Index]!);
                    using IDXGIResource Resource = Textures[Index]!.QueryInterface<IDXGIResource>();
                    nint Handle = Resource.SharedHandle;
                    using IDirect3DTexture9 Texture9 = Device9.CreateTexture((uint)Width, (uint)Height, 1, Vortice.Direct3D9.Usage.RenderTarget, Vortice.Direct3D9.Format.A8R8G8B8, Pool.Default, ref Handle);
                    Shared[Index] = Texture9.GetSurfaceLevel(0);
                }

                Back = Device9.CreateRenderTarget((uint)Width, (uint)Height, Vortice.Direct3D9.Format.A8R8G8B8, MultisampleType.None, 0, false);
                Attach();
                return;
            }
            catch (SharpGen.Runtime.SharpGenException)
            {
                Release();
                Copying = true;
            }
        }

        Textures[0] = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        Targets[0] = Gpu.Device.CreateRenderTargetView(Textures[0]!);
        Staging = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        Copy = new WriteableBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32, null);
    }

    private unsafe void CopyOut(int Slot)
    {
        Gpu.CountReadback();
        lock (Gpu.Gate)
        {
            Gpu.Context.CopyResource(Staging!, Textures[Slot]!);
            MappedSubresource Mapped = Gpu.Context.Map(Staging!, 0, MapMode.Read);
            try
            {
                Copy!.Lock();
                for (int Line = 0; Line < Height; Line++)
                {
                    Buffer.MemoryCopy((byte*)Mapped.DataPointer + Line * Mapped.RowPitch, (byte*)Copy.BackBuffer + Line * Copy.BackBufferStride, Copy.BackBufferStride, Width * 4);
                }

                Copy.AddDirtyRect(new Int32Rect(0, 0, Width, Height));
                Copy.Unlock();
            }
            finally
            {
                Gpu.Context.Unmap(Staging!, 0);
            }
        }
    }

    private void Attach()
    {
        if (Back is null || !Image.IsFrontBufferAvailable)
        {
            return;
        }

        Image.Lock();
        Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, Back.NativePointer, true);
        Image.Unlock();
    }

    private void Release()
    {
        for (int Index = 0; Index < 2; Index++)
        {
            Views[Index]?.Dispose();
            Targets[Index]?.Dispose();
            Textures[Index]?.Dispose();
            Shared[Index]?.Dispose();
            Fences[Index]?.Dispose();
            Spans[Index]?.Dispose();
            Starts[Index]?.Dispose();
            Ends[Index]?.Dispose();
            (Views[Index], Targets[Index], Textures[Index], Shared[Index], Fences[Index]) = (null, null, null, null, null);
            (Spans[Index], Starts[Index], Ends[Index]) = (null, null, null);
        }

        Staging?.Dispose();
        Staging = null;
        Back?.Dispose();
        Back = null;
        (Drawn, Waiting) = (-1, -1);
    }

    private static IDirect3DDevice9Ex CreateDevice9()
    {
        IDirect3D9Ex Direct3D = D3D9.Direct3DCreate9Ex();
        nint Window = GetDesktopWindow();
        PresentParameters Parameters = new()
        {
            Windowed = true,
            SwapEffect = Vortice.Direct3D9.SwapEffect.Discard,
            DeviceWindowHandle = Window,
            PresentationInterval = PresentInterval.Default,
            BackBufferWidth = 1,
            BackBufferHeight = 1
        };
        return Direct3D.CreateDeviceEx(0, DeviceType.Hardware, Window, CreateFlags.HardwareVertexProcessing | CreateFlags.Multithreaded | CreateFlags.FpuPreserve, Parameters);
    }

    [DllImport("user32.dll")]
    private static extern nint GetDesktopWindow();
}
