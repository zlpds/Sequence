using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using FlyleafLib.MediaPlayer;
using Vortice.Direct3D11;
using Vortice.Direct3D9;
using Vortice.DXGI;
using D3D11Texture = Vortice.Direct3D11.ID3D11Texture2D;
using Format = Vortice.DXGI.Format;
using PresentParameters = Vortice.Direct3D9.PresentParameters;
using QueryType = Vortice.Direct3D11.QueryType;

namespace Sequence.App.Services;

internal sealed class FrameBridge : IDisposable
{
    private sealed class Slot
    {
        public D3D11Texture? Texture;
        public IDirect3DSurface9? Surface;
    }

    private static IDirect3DDevice9Ex? Device9;
    private readonly Player Player;
    private readonly Dispatcher Ui = Dispatcher.CurrentDispatcher;
    private readonly object Gate = new();
    private readonly Slot[] Slots = [new(), new()];
    private ID3D11Query? Fence;
    private IDirect3DSurface9? BackSurface;
    private uint Width;
    private uint Height;
    private int Ready = -1;
    private bool Queued;
    private bool Disposed;
    private bool Copying;

    public FrameBridge(Player Player)
    {
        this.Player = Player;
        Player.Renderer.SwapChain.Presenting = Present;
        Player.Renderer.SwapChain.SetupWinUI(_ => { });
        Image.IsFrontBufferAvailableChanged += (_, _) => Attach();
    }

    public D3DImage Image { get; } = new();

    public static void Initialize()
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
        Device9 = Direct3D.CreateDeviceEx(0, DeviceType.Hardware, Window, CreateFlags.HardwareVertexProcessing | CreateFlags.Multithreaded | CreateFlags.FpuPreserve, Parameters);
    }

    [DllImport("user32.dll")]
    private static extern nint GetDesktopWindow();

    public void Resize(int PixelWidth, int PixelHeight) => Player.Renderer.SwapChain.ResizeWinUI(PixelWidth, PixelHeight, 1, 1);

    public void Dispose()
    {
        lock (Gate)
        {
            Disposed = true;
            Player.Renderer.SwapChain.Presenting = null;
            if (!Copying)
            {
                Release();
            }
        }
    }

    private void Present(D3D11Texture Frame)
    {
        int Target;
        lock (Gate)
        {
            Texture2DDescription Description = Frame.Description;
            if (Disposed)
            {
                return;
            }

            if (Description.Width != Width || Description.Height != Height)
            {
                Rebuild(Description.Width, Description.Height);
            }

            Target = Ready == 0 ? 1 : 0;
            Copying = true;
        }

        ID3D11DeviceContext Context = Player.Renderer.Device.ImmediateContext;
        Fence ??= Player.Renderer.Device.CreateQuery(new QueryDescription(QueryType.Event));
        Context.CopyResource(Slots[Target].Texture!, Frame);
        Context.End(Fence);
        Context.Flush();
        while (!Context.IsDataAvailable(Fence))
        {
            Thread.Yield();
        }

        lock (Gate)
        {
            Copying = false;
            if (Disposed)
            {
                Release();
                return;
            }

            Ready = Target;
            if (Queued)
            {
                return;
            }

            Queued = true;
        }

        Ui.BeginInvoke(DispatcherPriority.Render, Show);
    }

    private void Rebuild(uint NewWidth, uint NewHeight)
    {
        Release();
        Width = NewWidth;
        Height = NewHeight;
        foreach (Slot Slot in Slots)
        {
            Slot.Texture = Player.Renderer.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, Width, Height, 1, 1,
                BindFlags.RenderTarget | BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.Shared));
            using IDXGIResource Resource = Slot.Texture.QueryInterface<IDXGIResource>();
            nint Handle = Resource.SharedHandle;
            using IDirect3DTexture9 Texture9 = Device9!.CreateTexture(Width, Height, 1, Vortice.Direct3D9.Usage.RenderTarget, Vortice.Direct3D9.Format.A8R8G8B8, Pool.Default, ref Handle);
            Slot.Surface = Texture9.GetSurfaceLevel(0);
        }

        BackSurface = Device9!.CreateRenderTarget(Width, Height, Vortice.Direct3D9.Format.A8R8G8B8, MultisampleType.None, 0, false);
        Ui.BeginInvoke(Attach);
    }

    private void Release()
    {
        Ready = -1;
        foreach (Slot Slot in Slots)
        {
            Slot.Surface?.Dispose();
            Slot.Texture?.Dispose();
            Slot.Surface = null;
            Slot.Texture = null;
        }

        BackSurface?.Dispose();
        BackSurface = null;
        Fence?.Dispose();
        Fence = null;
    }

    private void Attach()
    {
        lock (Gate)
        {
            if (BackSurface is null || !Image.IsFrontBufferAvailable)
            {
                return;
            }

            Image.Lock();
            Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, BackSurface.NativePointer, true);
            Image.Unlock();
        }
    }

    private void Show()
    {
        lock (Gate)
        {
            Queued = false;
            if (Ready < 0 || BackSurface is null || !Image.IsFrontBufferAvailable)
            {
                return;
            }

            bool Locked = Image.TryLock(new Duration(TimeSpan.Zero));
            if (Locked)
            {
                Vortice.Direct3D9.Rect Area = new(0, 0, (int)Width, (int)Height);
                Device9!.StretchRect(Slots[Ready].Surface!, Area, BackSurface, Area, TextureFilter.None);
                Image.AddDirtyRect(new Int32Rect(0, 0, (int)Width, (int)Height));
                Ready = -1;
            }

            Image.Unlock();
            if (!Locked)
            {
                Queued = true;
                Ui.BeginInvoke(DispatcherPriority.Background, Show);
            }
        }
    }
}
