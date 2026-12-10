using Sequence.App.Models;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Sequence.App.Engine;

internal sealed class OffscreenRenderer : IDisposable
{
    private const int Ring = 3;
    private readonly ProjectState Project;
    private readonly FrameServer Frames;
    private readonly Compositor Compositor;
    private readonly ID3D11Texture2D Canvas;
    private readonly ID3D11RenderTargetView Target;
    private readonly ID3D11Texture2D[] Staging = new ID3D11Texture2D[Ring];
    private readonly IReadOnlyDictionary<TimelineClip, GpuFrame?> Texts;

    public OffscreenRenderer(ProjectState Project, IReadOnlyDictionary<TimelineClip, GpuFrame?> Texts, bool AllowHardware = true)
    {
        if (!Gpu.Start())
        {
            throw new InvalidOperationException($"The video engine couldn't start. {Gpu.Failure}");
        }

        this.Project = Project;
        this.Texts = Texts;
        Width = Project.CanvasWidth + (Project.CanvasWidth & 1);
        Height = Project.CanvasHeight + (Project.CanvasHeight & 1);
        Frames = new FrameServer(Config.ExportCacheMegabytes * 1024L * 1024, ThreadPriority.BelowNormal) { AllowHardware = AllowHardware };
        Compositor = new Compositor(Frames) { TextImage = Clip => Texts.GetValueOrDefault(Clip) };
        Canvas = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        Target = Gpu.Device.CreateRenderTargetView(Canvas);
        for (int Index = 0; Index < Ring; Index++)
        {
            Staging[Index] = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        }
    }

    public int Width { get; }
    public int Height { get; }
    public int FrameBytes => Width * Height * 4;

    public static Dictionary<TimelineClip, GpuFrame?> RasterizeTexts(ProjectState Project)
    {
        if (!Gpu.Start())
        {
            return [];
        }

        return Project.AllClips.Where(Clip => Clip.Kind == MediaKind.Text).ToDictionary(Clip => Clip, ImageLoader.Text);
    }

    public void Render(IReadOnlyList<double> Times, Action<int, byte[]> Write, CancellationToken Cancellation, Func<bool>? Paused = null)
    {
        byte[] Buffer = new byte[FrameBytes];
        for (int Index = 0; Index < Times.Count + Ring - 1; Index++)
        {
            while (Paused?.Invoke() == true && !Cancellation.IsCancellationRequested)
            {
                Thread.Sleep(100);
            }

            Cancellation.ThrowIfCancellationRequested();
            if (Index < Times.Count)
            {
                Draw(Times[Index], Index + 1 < Times.Count ? Times[Index + 1] : Times[Index], Cancellation);
                lock (Gpu.Gate)
                {
                    Gpu.Context.CopyResource(Staging[Index % Ring], Canvas);
                }
            }

            int Ready = Index - (Ring - 1);
            if (Ready >= 0)
            {
                Read(Staging[Ready % Ring], Buffer);
                Write(Ready, Buffer);
            }
        }
    }

    public byte[] RenderOne(double Time, CancellationToken Cancellation = default)
    {
        byte[] Buffer = new byte[FrameBytes];
        Draw(Time, Time, Cancellation);
        lock (Gpu.Gate)
        {
            Gpu.Context.CopyResource(Staging[0], Canvas);
        }

        Read(Staging[0], Buffer);
        return Buffer;
    }

    public void Dispose()
    {
        Frames.Dispose();
        Compositor.Dispose();
        lock (Gpu.Gate)
        {
            foreach (ID3D11Texture2D Texture in Staging)
            {
                Texture.Dispose();
            }

            Target.Dispose();
            Canvas.Dispose();
        }
    }

    private void Draw(double Time, double Next, CancellationToken Cancellation)
    {
        List<Layer> Layers = RenderPlan.At(Project, Time);
        List<Demand> Demands = Compositor.Demands(Project, Layers, Config.ExportLookaheadSeconds);
        Frames.Want(Demands);
        Dictionary<(TimelineClip, double), GpuFrame?> Fetched = [];
        foreach (Layer Layer in Layers.Where(Layer => Layer.Clip.Kind == MediaKind.Video))
        {
            Fetched[(Layer.Clip, Layer.SourceTime)] = Frames.Wait(Layer.Clip.FilePath, Layer.SourceTime, Cancellation);
        }

        Compositor.Render(Project, Layers, Target, Width, Height, (Clip, SourceTime) => Fetched.GetValueOrDefault((Clip, SourceTime)));
    }

    private static unsafe void Read(ID3D11Texture2D Texture, byte[] Buffer)
    {
        MappedSubresource Mapped;
        while (true)
        {
            lock (Gpu.Gate)
            {
                if (Gpu.Context.Map(Texture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out Mapped).Success)
                {
                    break;
                }
            }

            Thread.Yield();
        }

        try
        {
            Gpu.CountReadback();
            Texture2DDescription Description = Texture.Description;
            int Row = (int)Description.Width * 4;
            fixed (byte* Destination = Buffer)
            {
                for (int Line = 0; Line < Description.Height; Line++)
                {
                    System.Buffer.MemoryCopy((byte*)Mapped.DataPointer + Line * Mapped.RowPitch, Destination + Line * Row, Row, Row);
                }
            }
        }
        finally
        {
            lock (Gpu.Gate)
            {
                Gpu.Context.Unmap(Texture, 0);
            }
        }
    }
}
