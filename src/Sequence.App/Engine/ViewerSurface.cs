using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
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
    private ID3D11Texture2D? Texture;
    private ID3D11RenderTargetView? Target;
    private IDirect3DSurface9? Shared;
    private IDirect3DSurface9? Back;
    private ID3D11Query? Fence;

    public ViewerSurface()
    {
        Image.IsFrontBufferAvailableChanged += (_, _) => Attach();
    }

    public D3DImage Image { get; } = new();
    public int Width { get; private set; }
    public int Height { get; private set; }
    public long Presented { get; private set; }

    public bool Present(int NewWidth, int NewHeight, Func<ID3D11RenderTargetView, bool> Draw)
    {
        if (NewWidth != Width || NewHeight != Height || Texture is null)
        {
            Rebuild(NewWidth, NewHeight);
        }

        if (!Draw(Target!))
        {
            return false;
        }

        lock (Gpu.Gate)
        {
            Fence ??= Gpu.Device.CreateQuery(new QueryDescription(QueryType.Event));
            Gpu.Context.End(Fence);
            Gpu.Context.Flush();
        }

        while (!Gpu.Context.IsDataAvailable(Fence))
        {
            Thread.Yield();
        }

        if (!Image.IsFrontBufferAvailable || !Image.TryLock(new Duration(TimeSpan.FromMilliseconds(50))))
        {
            return true;
        }

        Vortice.Direct3D9.Rect Area = new(0, 0, Width, Height);
        Device9!.StretchRect(Shared!, Area, Back!, Area, TextureFilter.None);
        Image.AddDirtyRect(new Int32Rect(0, 0, Width, Height));
        Image.Unlock();
        Presented++;
        return true;
    }

    public void Dispose()
    {
        Release();
    }

    private void Rebuild(int NewWidth, int NewHeight)
    {
        Release();
        Device9 ??= CreateDevice9();
        Width = Math.Max(2, NewWidth);
        Height = Math.Max(2, NewHeight);
        Texture = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1,
            BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.Shared));
        Target = Gpu.Device.CreateRenderTargetView(Texture);
        using IDXGIResource Resource = Texture.QueryInterface<IDXGIResource>();
        nint Handle = Resource.SharedHandle;
        using IDirect3DTexture9 Texture9 = Device9.CreateTexture((uint)Width, (uint)Height, 1, Vortice.Direct3D9.Usage.RenderTarget, Vortice.Direct3D9.Format.A8R8G8B8, Pool.Default, ref Handle);
        Shared = Texture9.GetSurfaceLevel(0);
        Back = Device9.CreateRenderTarget((uint)Width, (uint)Height, Vortice.Direct3D9.Format.A8R8G8B8, MultisampleType.None, 0, false);
        Attach();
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
        Target?.Dispose();
        Texture?.Dispose();
        Shared?.Dispose();
        Back?.Dispose();
        Fence?.Dispose();
        (Target, Texture, Shared, Back, Fence) = (null, null, null, null, null);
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
