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
    private readonly ID3D11ShaderResourceView CanvasView;
    private readonly ID3D11Texture2D? Luma;
    private readonly ID3D11Texture2D? Chroma;
    private readonly ID3D11RenderTargetView? LumaTarget;
    private readonly ID3D11RenderTargetView? ChromaTarget;
    private readonly ID3D11Texture2D[][] Staging = new ID3D11Texture2D[Ring][];

    public OffscreenRenderer(ProjectState Project, IReadOnlyDictionary<TimelineClip, GpuFrame?> Texts, bool AllowHardware = true, bool Nv12 = false, bool Deep = false, bool Alpha = false, bool GpuEncoder = false)
    {
        if (!Gpu.Start())
        {
            throw new InvalidOperationException($"The video engine couldn't start. {Gpu.Failure}");
        }

        this.Project = Project;
        this.Nv12 = Nv12 && !Alpha;
        this.Deep = this.Nv12 && (Deep || Compositor.OutputOf(Project) > 0);
        Nv12 = this.Nv12;
        Width = Project.CanvasWidth + (Project.CanvasWidth & 1);
        Height = Project.CanvasHeight + (Project.CanvasHeight & 1);
        Frames = new FrameServer(Config.ExportCacheMegabytes * 1024L * 1024, ThreadPriority.BelowNormal) { AllowHardware = AllowHardware, PreferSoftware = GpuEncoder ? Light : null };
        Compositor = new Compositor(Frames) { TextImage = Clip => Texts.GetValueOrDefault(Clip), Transparent = Alpha };
        ID3D11Device Device = Gpu.Device;
        Canvas = Device.CreateTexture2D(new Texture2DDescription(this.Deep ? Format.R16G16B16A16_Float : Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        Target = Device.CreateRenderTargetView(Canvas);
        CanvasView = Device.CreateShaderResourceView(Canvas);
        if (Nv12)
        {
            Luma = Device.CreateTexture2D(new Texture2DDescription(this.Deep ? Format.R16_UNorm : Format.R8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget));
            Chroma = Device.CreateTexture2D(new Texture2DDescription(this.Deep ? Format.R16G16_UNorm : Format.R8G8_UNorm, (uint)Width / 2, (uint)Height / 2, 1, 1, BindFlags.RenderTarget));
            LumaTarget = Device.CreateRenderTargetView(Luma);
            ChromaTarget = Device.CreateRenderTargetView(Chroma);
        }

        ID3D11Texture2D[] Sources = Nv12 ? [Luma!, Chroma!] : [Canvas];
        for (int Index = 0; Index < Ring; Index++)
        {
            Staging[Index] = Sources.Select(Source =>
            {
                Texture2DDescription Description = Source.Description;
                return Device.CreateTexture2D(new Texture2DDescription(Description.Format, Description.Width, Description.Height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            }).ToArray();
        }
    }

    // A graphics card decodes one stream at a fixed pace, so while it also encodes, light H.264 goes faster on the idle processor.
    private bool Light(string FilePath) => Project.Assets.FirstOrDefault(Asset => Asset.FilePath == FilePath) is { VideoCodec: "h264" } Asset
        && Asset.Width * Asset.Height <= Config.LightDecodePixels && Environment.ProcessorCount >= 8;

    public int Width { get; }
    public int Height { get; }
    public string? DecodeError => Frames.LastError;
    public bool Nv12 { get; }
    public bool Deep { get; }
    public int FrameBytes => Nv12 ? Width * Height * 3 / 2 * (Deep ? 2 : 1) : Width * Height * 4;

    public static Dictionary<TimelineClip, GpuFrame?> RasterizeTexts(ProjectState Project)
    {
        if (!Gpu.Start())
        {
            return [];
        }

        return Project.EveryClip.Where(Clip => Clip.Kind == MediaKind.Text).ToDictionary(Clip => Clip, ImageLoader.Text);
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
                Draw(Times[Index], Cancellation);
                Stage(Staging[Index % Ring]);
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
        Draw(Time, Cancellation);
        Stage(Staging[0]);
        Read(Staging[0], Buffer);
        return Buffer;
    }

    public void Dispose()
    {
        Frames.Dispose();
        Compositor.Dispose();
        lock (Gpu.Gate)
        {
            foreach (ID3D11Texture2D Texture in Staging.SelectMany(Set => Set))
            {
                Texture.Dispose();
            }

            LumaTarget?.Dispose();
            ChromaTarget?.Dispose();
            Luma?.Dispose();
            Chroma?.Dispose();
            CanvasView.Dispose();
            Target.Dispose();
            Canvas.Dispose();
        }
    }

    private void Draw(double Time, CancellationToken Cancellation)
    {
        List<Layer> Layers = RenderPlan.At(Project, Time);
        List<Demand> Demands = Compositor.Demands(Project, Layers, Config.ExportLookaheadSeconds);
        Frames.Want(Demands);
        Dictionary<(TimelineClip, double), GpuFrame?> Fetched = [];
        foreach (Layer Layer in RenderPlan.Everything(Layers).Where(Layer => Layer.Clip.Kind == MediaKind.Video))
        {
            Fetched[(Layer.Clip, Layer.SourceTime)] = Frames.Wait(Layer.Clip.FilePath, Layer.SourceTime, Cancellation);
            if (!double.IsNaN(Layer.BlendTime))
            {
                Fetched[(Layer.Clip, Layer.BlendTime)] = Frames.Wait(Layer.Clip.FilePath, Layer.BlendTime, Cancellation);
            }
        }

        Compositor.Render(Project, Layers, Target, Width, Height, (Clip, SourceTime) => Fetched.GetValueOrDefault((Clip, SourceTime)));
        if (Nv12)
        {
            Compositor.Split(CanvasView, LumaTarget!, ChromaTarget!, Width, Height, Compositor.OutputOf(Project) > 0 ? "2020" : Project.ColorSpace == "Rec. 709" ? "709" : "601", Deep ? 10 : 8);
        }
    }

    private void Stage(ID3D11Texture2D[] Targets)
    {
        lock (Gpu.Gate)
        {
            ID3D11Texture2D[] Sources = Nv12 ? [Luma!, Chroma!] : [Canvas];
            for (int Plane = 0; Plane < Sources.Length; Plane++)
            {
                Gpu.Context.CopyResource(Targets[Plane], Sources[Plane]);
            }
        }
    }

    private static unsafe void Read(ID3D11Texture2D[] Planes, byte[] Buffer)
    {
        Gpu.CountReadback();
        int Offset = 0;
        foreach (ID3D11Texture2D Plane in Planes)
        {
            MappedSubresource Mapped;
            while (true)
            {
                lock (Gpu.Gate)
                {
                    if (Gpu.Context.Map(Plane, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.DoNotWait, out Mapped).Success)
                    {
                        break;
                    }
                }

                Thread.Yield();
            }

            try
            {
                Texture2DDescription Description = Plane.Description;
                int Row = (int)Description.Width * Description.Format switch
                {
                    Format.B8G8R8A8_UNorm or Format.R16G16_UNorm => 4,
                    Format.R8G8_UNorm or Format.R16_UNorm => 2,
                    _ => 1
                };
                fixed (byte* Destination = Buffer)
                {
                    for (int Line = 0; Line < Description.Height; Line++)
                    {
                        System.Buffer.MemoryCopy((byte*)Mapped.DataPointer + Line * Mapped.RowPitch, Destination + Offset + Line * Row, Row, Row);
                    }
                }

                Offset += Row * (int)Description.Height;
            }
            finally
            {
                lock (Gpu.Gate)
                {
                    Gpu.Context.Unmap(Plane, 0);
                }
            }
        }
    }
}
