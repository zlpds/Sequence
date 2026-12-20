using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using Sequence.App.Models;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Rect = System.Windows.Rect;

namespace Sequence.App.Engine;

internal sealed partial class Compositor : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Parameters
    {
        public Vector4 Destination;
        public Vector4 UvTop;
        public Vector4 UvBottom;
        public Vector4 Red;
        public Vector4 Green;
        public Vector4 Blue;
        public Vector4 Extra;
        public Vector4 Turn;
        public Vector4 Size;
    }


    internal const string ColorFunctions = """
        static const float M1 = 0.1593017578125;
        static const float M2 = 78.84375;
        static const float C1 = 0.8359375;
        static const float C2 = 18.8515625;
        static const float C3 = 18.6875;
        static const float3x3 Widen = float3x3(0.6274, 0.3293, 0.0433, 0.0691, 0.9195, 0.0114, 0.0164, 0.0880, 0.8956);
        static const float3x3 Narrow = float3x3(1.6605, -0.5876, -0.0728, -0.1246, 1.1329, -0.0083, -0.0182, -0.1006, 1.1187);

        float3 ToNits(float3 Encoded, float Code)
        {
            Encoded = saturate(Encoded);
            if (Code < 0.5) return pow(Encoded, 2.4) * 203;
            if (Code < 1.5)
            {
                float3 Raised = pow(Encoded, 1 / M2);
                return pow(max(Raised - C1, 0) / (C2 - C3 * Raised), 1 / M1) * 10000;
            }

            float3 Scene = lerp((exp((Encoded - 0.55991073) / 0.17883277) + 0.28466892) / 12, Encoded * Encoded / 3, step(Encoded, 0.5));
            return 1000 * pow(max(Scene, 0), 1.2);
        }

        float3 FromNits(float3 Nits, float Code)
        {
            Nits = max(Nits, 0);
            if (Code < 0.5) return pow(saturate(Nits / 203), 1 / 2.4);
            if (Code < 1.5)
            {
                float3 Level = pow(saturate(Nits / 10000), M1);
                return pow((C1 + C2 * Level) / (1 + C3 * Level), M2);
            }

            float3 Scene = pow(saturate(Nits / 1000), 1 / 1.2);
            return lerp(0.17883277 * log(max(12 * Scene - 0.28466892, 1e-6)) + 0.55991073, sqrt(3 * Scene), step(Scene, 1.0 / 12));
        }

        float3 Shoulder(float3 Nits)
        {
            float3 Relative = Nits / 203;
            return lerp(0.8 + 0.2 * (1 - exp(-(Relative - 0.8) / 0.2)), Relative, step(Relative, 0.8)) * 203;
        }

        float3 Translate(float3 Encoded, float From, float To, float Gamut)
        {
            if (From == To && Gamut == 0) return Encoded;
            float3 Nits = ToNits(Encoded, From);
            if (Gamut > 0.5) Nits = mul(Widen, Nits);
            else if (Gamut < -0.5) Nits = mul(Narrow, Nits);
            if (To < 0.5 && From > 0.5) Nits = Shoulder(Nits);
            return FromNits(Nits, To);
        }
        """;

    private const string Source = ColorFunctions + """
        cbuffer Layer : register(b0)
        {
            float4 Destination;
            float4 UvTop;
            float4 UvBottom;
            float4 Red;
            float4 Green;
            float4 Blue;
            float4 Extra;
            float4 Turn;
            float4 Size;
        };

        Texture2D Plane0 : register(t0);
        Texture2D Plane1 : register(t1);
        SamplerState Linear : register(s0);

        struct Vertex
        {
            float4 Position : SV_Position;
            float2 Uv : TEXCOORD0;
        };

        Vertex Place(uint Id : SV_VertexID)
        {
            float2 Corner = float2(Id & 1, Id >> 1);
            Vertex Out;
            float2 Ndc = float2(lerp(Destination.x, Destination.z, Corner.x), lerp(Destination.y, Destination.w, Corner.y));
            float2 Pixel = float2((Ndc.x + 1) * 0.5 * Size.x, (1 - Ndc.y) * 0.5 * Size.y);
            float2 Middle = Size.z > 0.5 ? Turn.zw : float2((Destination.x + Destination.z + 2) * 0.25 * Size.x, (2 - Destination.y - Destination.w) * 0.25 * Size.y);
            float2 Offset = Pixel - Middle;
            Pixel = Middle + float2(Offset.x * Turn.x - Offset.y * Turn.y, Offset.x * Turn.y + Offset.y * Turn.x);
            Out.Position = float4(Pixel.x / Size.x * 2 - 1, 1 - Pixel.y / Size.y * 2, 0, 1);
            Out.Uv = lerp(lerp(UvTop.xy, UvTop.zw, Corner.x), lerp(UvBottom.xy, UvBottom.zw, Corner.x), Corner.y);
            return Out;
        }

        float3 YuvAt(float2 Uv)
        {
            float4 Sample = float4(Plane0.Sample(Linear, Uv).r, Plane1.Sample(Linear, Uv).rg, 1);
            return float3(dot(Red, Sample), dot(Green, Sample), dot(Blue, Sample));
        }

        float4 Yuv(Vertex In) : SV_Target
        {
            float2 Dx = ddx(In.Uv) * 0.25;
            float2 Dy = ddy(In.Uv) * 0.25;
            float3 Color = (YuvAt(In.Uv - Dx - Dy) + YuvAt(In.Uv + Dx - Dy) + YuvAt(In.Uv - Dx + Dy) + YuvAt(In.Uv + Dx + Dy)) * 0.25;
            Color = Translate(saturate(Color), Extra.z, Extra.w, Size.w);
            return float4(saturate(Color + Extra.y) * Extra.x, Extra.x);
        }

        float4 Rgb(Vertex In) : SV_Target
        {
            float2 Dx = ddx(In.Uv) * 0.25;
            float2 Dy = ddy(In.Uv) * 0.25;
            float4 Color = (Plane0.Sample(Linear, In.Uv - Dx - Dy) + Plane0.Sample(Linear, In.Uv + Dx - Dy) + Plane0.Sample(Linear, In.Uv - Dx + Dy) + Plane0.Sample(Linear, In.Uv + Dx + Dy)) * 0.25;
            if (Color.a > 0) Color.rgb = Translate(Color.rgb / Color.a, Extra.z, Extra.w, Size.w) * Color.a;
            Color.rgb = saturate(Color.rgb + Extra.y * Color.a);
            return Color * Extra.x;
        }

        float Luma(Vertex In) : SV_Target
        {
            return dot(Plane0.Sample(Linear, In.Uv).rgb, Red.xyz) + Red.w;
        }

        float2 Chroma(Vertex In) : SV_Target
        {
            float3 Color = 0.5 * (Plane0.Sample(Linear, In.Uv - float2(Extra.z, 0)).rgb + Plane0.Sample(Linear, In.Uv).rgb);
            return float2(dot(Color, Green.xyz) + Green.w, dot(Color, Blue.xyz) + Blue.w);
        }

        float4 Blur(Vertex In) : SV_Target
        {
            float4 Sum = 0;
            [unroll] for (int Tap = -5; Tap <= 5; Tap++)
            {
                Sum += Plane0.Sample(Linear, In.Uv + Extra.zw * Tap);
            }

            return Sum / 11;
        }
        """;

    private readonly ID3D11VertexShader Vertex;
    private readonly ID3D11PixelShader YuvShader;
    private readonly ID3D11PixelShader RgbShader;
    private readonly ID3D11PixelShader BlurShader;
    private readonly ID3D11PixelShader LumaShader;
    private readonly ID3D11PixelShader ChromaShader;
    private readonly ID3D11Buffer Constants;
    private readonly ID3D11SamplerState Sampler;
    private readonly ID3D11BlendState Blend;
    private readonly ID3D11BlendState Opaque;
    private readonly ID3D11RasterizerState Rasterizer;
    private readonly FrameServer Frames;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<GpuFrame?>>> Images = new(StringComparer.OrdinalIgnoreCase);
    private readonly ID3D11Texture2D?[] BlurTextures = new ID3D11Texture2D?[2];
    private readonly ID3D11RenderTargetView?[] BlurTargets = new ID3D11RenderTargetView?[2];
    private readonly ID3D11ShaderResourceView?[] BlurViews = new ID3D11ShaderResourceView?[2];
    private (int Width, int Height) BlurSize;

    public Compositor(FrameServer Frames)
    {
        this.Frames = Frames;
        ID3D11Device Device = Gpu.Device;
        Vertex = Device.CreateVertexShader(Compile("Place", "vs_4_0"));
        YuvShader = Device.CreatePixelShader(Compile("Yuv", "ps_4_0"));
        RgbShader = Device.CreatePixelShader(Compile("Rgb", "ps_4_0"));
        BlurShader = Device.CreatePixelShader(Compile("Blur", "ps_4_0"));
        LumaShader = Device.CreatePixelShader(Compile("Luma", "ps_4_0"));
        ChromaShader = Device.CreatePixelShader(Compile("Chroma", "ps_4_0"));
        Constants = Device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<Parameters>(), BindFlags.ConstantBuffer, ResourceUsage.Default));
        Sampler = Device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
        BlendDescription Premultiplied = new(Vortice.Direct3D11.Blend.One, Vortice.Direct3D11.Blend.InverseSourceAlpha);
        Blend = Device.CreateBlendState(Premultiplied);
        Opaque = Device.CreateBlendState(BlendDescription.Opaque);
        Rasterizer = Device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid) { ScissorEnable = false });
        CreateLooks(Device);
        Gpu.Confirm();
    }

    public Func<TimelineClip, GpuFrame?>? TextImage { get; set; }

    public double ShownTime { get; private set; } = double.NaN;

    public static List<Demand> Demands(ProjectState Project, IEnumerable<Layer> Layers, double Ahead)
    {
        return RenderPlan.Everything(Layers)
            .Where(Layer => Layer.Clip.Kind == MediaKind.Video)
            .SelectMany(Layer => (double.IsNaN(Layer.BlendTime) ? [Layer.SourceTime] : new[] { Layer.SourceTime, Layer.BlendTime })
                .Select(Time => new Demand(Layer.Clip.FilePath, Time, Layer.Clip.IsFrozen ? 0 : Math.Clamp(Math.Abs(Ahead) * Layer.Clip.Speed, 0, 4) * Math.Sign(Ahead) * Layer.Direction)))
            .ToList();
    }

    public bool Render(ProjectState Project, IReadOnlyList<Layer> Layers, ID3D11RenderTargetView Target, int TargetWidth, int TargetHeight, Func<TimelineClip, double, GpuFrame?> Fetch)
    {
        bool Complete = true;
        ShownTime = double.NaN;
        Canvas = new Frame(Project, TargetWidth, TargetHeight, Fetch);
        lock (Gpu.Gate)
        {
            ID3D11DeviceContext Context = Gpu.Context;
            ID3D11RenderTargetView Screen = Target;
            Surface? Graded = Display && Output > 0 ? Rent() : null;
            Target = Graded?.Target ?? Target;
            Context.ClearRenderTargetView(Target, new Color4(0, 0, 0, Transparent ? 0 : 1));
            Prepare();
            foreach (Layer Layer in Layers)
            {
                Complete &= DrawLayer(Layer, Target);
            }

            if (Graded is not null)
            {
                Pass("Display", Screen, [Output], Graded.View);
                Return(Graded);
            }

            Context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
            Context.PSSetShaderResources(0, [null!, null!, null!]);
        }

        return Complete;
    }

    public bool Transparent { get; set; }

    private readonly record struct Frame(ProjectState Project, int Width, int Height, Func<TimelineClip, double, GpuFrame?> Fetch)
    {
        public double ScaleX => Width / (double)Project.CanvasWidth;
        public double ScaleY => Height / (double)Project.CanvasHeight;
    }

    private Frame Canvas;

    private void Prepare()
    {
        ID3D11DeviceContext Context = Gpu.Context;
        Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
        Context.VSSetShader(Vertex);
        Context.VSSetConstantBuffer(0, Constants);
        Context.PSSetConstantBuffer(0, Constants);
        Context.PSSetSampler(0, Sampler);
        Context.RSSetState(Rasterizer);
    }

    private GpuFrame? Picture0(Layer Layer) => Layer.Clip.Kind switch
    {
        MediaKind.Video => Canvas.Fetch(Layer.Clip, Layer.SourceTime),
        MediaKind.Image => Image(Layer.Clip.FilePath),
        MediaKind.Text => TextImage?.Invoke(Layer.Clip),
        _ => null
    };

    private bool DrawLayer(Layer Layer, ID3D11RenderTargetView Target)
    {
        if (Layer.Alpha <= 0)
        {
            return true;
        }

        if (Layer.Clip.Kind == MediaKind.Adjustment)
        {
            if (Layer.Look is { } Adjust)
            {
                Adjustment(Layer, Adjust, Target);
            }

            return true;
        }

        GpuFrame? Frame = Layer.Clip.Kind == MediaKind.Shape ? null : Picture0(Layer);
        if (Frame is null && Layer.Clip.Kind != MediaKind.Shape)
        {
            return Layer.Clip.Kind != MediaKind.Video || Frames.HasFailed(Layer.Clip.FilePath);
        }

        if (Layer.Clip.Kind == MediaKind.Video)
        {
            ShownTime = Frame!.Time;
        }

        bool Complete = true;
        if (Layer.Look is { } Look && (Look.NeedsSurface || Layer.Clip.Kind == MediaKind.Shape))
        {
            Complete = DrawLook(Layer, Look, Frame, Target);
        }
        else if (Frame is not null)
        {
            Gpu.Context.OMSetRenderTargets(Target);
            DrawPicture(Layer, Frame, Target, Layer.Alpha);
        }

        return Complete;
    }

    private static bool Revealing(TimelineClip Clip, GpuFrame Frame, double Local) =>
        Enumerable.Range(0, Frame.Units.Count).Any(Index => TextMotion.Piece(Clip, Index, Frame.Units.Count, Local) != TextMotion.Still);

    private Rect Bounds(Layer Layer, GpuFrame? Frame) => Layer.Clip.Kind == MediaKind.Text && Frame is not null
        ? new Rect(Layer.Destination.X - Frame.Width * Layer.Scale / 2, Layer.Destination.Y - Frame.Height * Layer.Scale / 2, Frame.Width * Layer.Scale, Frame.Height * Layer.Scale)
        : Layer.Destination;

    private void DrawPicture(Layer Layer, GpuFrame Frame, ID3D11RenderTargetView Target, double Alpha)
    {
        (int TargetWidth, int TargetHeight) = (Canvas.Width, Canvas.Height);
        Rect Destination = Scale(Bounds(Layer, Frame), Canvas.ScaleX, Canvas.ScaleY);
        if (Layer.Backdrop is { } Backdrop)
        {
            DrawBlurred(Frame, Scale(Backdrop, Canvas.ScaleX, Canvas.ScaleY), Alpha, Target, TargetWidth, TargetHeight);
        }

        System.Windows.Point? Pivot = Layer.Pivot is { } At ? new System.Windows.Point(At.X * Canvas.ScaleX, At.Y * Canvas.ScaleY) : null;
        if (Layer.Clip is { Kind: MediaKind.Text, HasTextMotion: true } Words && Frame.Units.Count > 0 && Revealing(Words, Frame, Layer.Local))
        {
            Rect Whole = Bounds(Layer, Frame);
            Pivot ??= new System.Windows.Point((Whole.X + Whole.Width / 2) * Canvas.ScaleX, (Whole.Y + Whole.Height / 2) * Canvas.ScaleY);
            for (int Index = 0; Index < Frame.Units.Count; Index++)
            {
                (double Grow, double Rise, double Shift, double Shown) = TextMotion.Piece(Words, Index, Frame.Units.Count, Layer.Local);
                if (Shown <= 0)
                {
                    continue;
                }

                Rect Unit = Frame.Units[Index];
                Rect Piece = new(Whole.X + Unit.X * Layer.Scale, Whole.Y + Unit.Y * Layer.Scale, Unit.Width * Layer.Scale, Unit.Height * Layer.Scale);
                Piece = new Rect(Piece.X + Piece.Width * (1 - Grow) / 2 + Shift * Words.FontSize * Layer.Scale, Piece.Y + Piece.Height * (1 - Grow) / 2 + Rise * Words.FontSize * Layer.Scale, Piece.Width * Grow, Piece.Height * Grow);
                Draw(Picture.Part(Frame, Unit), Scale(Piece, Canvas.ScaleX, Canvas.ScaleY), Alpha * Shown, 0, TargetWidth, TargetHeight, Blend, Layer.Rotation, Pivot);
            }

            return;
        }

        GpuFrame? Next = Layer.BlendWeight > 0 ? Canvas.Fetch(Layer.Clip, Layer.BlendTime) : null;
        if (Next is not null && Layer.Clip.OpticalFlow)
        {
            DrawFlow(Frame, Next, Layer.BlendWeight, Destination, Alpha, Target, Layer.Rotation, Pivot);
            return;
        }

        Draw(Picture.Of(Frame), Destination, Alpha, 0, TargetWidth, TargetHeight, Blend, Layer.Rotation, Pivot);
        if (Next is not null)
        {
            Draw(Picture.Of(Next), Destination, Alpha * Layer.BlendWeight, 0, TargetWidth, TargetHeight, Blend, Layer.Rotation, Pivot);
        }

        if (Frame.Spotlight is { } Lit && Layer.Clip.SpokenWord(Frame.Words.Count, Layer.Local) is int Word)
        {
            Rect Whole = Bounds(Layer, Frame);
            Rect Unit = Frame.Words[Word];
            Rect Piece = new(Whole.X + Unit.X * Layer.Scale, Whole.Y + Unit.Y * Layer.Scale, Unit.Width * Layer.Scale, Unit.Height * Layer.Scale);
            Pivot ??= new System.Windows.Point((Whole.X + Whole.Width / 2) * Canvas.ScaleX, (Whole.Y + Whole.Height / 2) * Canvas.ScaleY);
            Draw(Picture.Part(Lit, Unit), Scale(Piece, Canvas.ScaleX, Canvas.ScaleY), Alpha, 0, TargetWidth, TargetHeight, Blend, Layer.Rotation, Pivot);
        }
    }

    public void Split(ID3D11ShaderResourceView Canvas, ID3D11RenderTargetView Luma, ID3D11RenderTargetView Chroma, int Width, int Height, string Matrix, int Bits)
    {
        (double Kr, double Kb) = Matrix switch
        {
            "709" => (0.2126, 0.0722),
            "2020" => (0.2627, 0.0593),
            _ => (0.299, 0.114)
        };
        double Kg = 1 - Kr - Kb;
        double Unit = Bits > 8 ? 64.0 / 65535 : 1 / 255.0;
        double Top = Bits > 8 ? 1023 : 255;
        double LumaScale = 219 / 255.0 * Top * Unit;
        double ChromaScale = 224 / 255.0 * Top * Unit;
        float LumaFloor = (float)(16 / 255.0 * Top * Unit);
        float ChromaMiddle = (float)(128 / 255.0 * Top * Unit);
        Parameters Values = new()
        {
            Destination = new Vector4(-1, 1, 1, -1),
            UvTop = new Vector4(0, 0, 1, 0),
            UvBottom = new Vector4(0, 1, 1, 1),
            Red = new Vector4((float)(Kr * LumaScale), (float)(Kg * LumaScale), (float)(Kb * LumaScale), LumaFloor),
            Green = new Vector4((float)(-Kr / (2 * (1 - Kb)) * ChromaScale), (float)(-Kg / (2 * (1 - Kb)) * ChromaScale), (float)(0.5 * ChromaScale), ChromaMiddle),
            Blue = new Vector4((float)(0.5 * ChromaScale), (float)(-Kg / (2 * (1 - Kr)) * ChromaScale), (float)(-Kb / (2 * (1 - Kr)) * ChromaScale), ChromaMiddle),
            Extra = new Vector4(0, 0, 1f / Width, 0),
            Turn = Vector4.UnitX,
            Size = new Vector4(Width, Height, 0, 0)
        };
        lock (Gpu.Gate)
        {
            ID3D11DeviceContext Context = Gpu.Context;
            Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            Context.VSSetShader(Vertex);
            Context.VSSetConstantBuffer(0, Constants);
            Context.PSSetConstantBuffer(0, Constants);
            Context.PSSetSampler(0, Sampler);
            Context.RSSetState(Rasterizer);
            Context.OMSetBlendState(Opaque);
            Context.UpdateSubresource(in Values, Constants);
            Context.PSSetShaderResources(0, [Canvas]);
            Context.OMSetRenderTargets(Luma);
            Context.RSSetViewport(new Viewport(0, 0, Width, Height));
            Context.PSSetShader(LumaShader);
            Context.Draw(4, 0);
            Context.OMSetRenderTargets(Chroma);
            Context.RSSetViewport(new Viewport(0, 0, Width / 2, Height / 2));
            Context.PSSetShader(ChromaShader);
            Context.Draw(4, 0);
            Context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
            Context.PSSetShaderResources(0, [null!]);
        }
    }

    public void Dispose()
    {
        lock (Gpu.Gate)
        {
            foreach (Lazy<Task<GpuFrame?>> Image in Images.Values.Where(Image => Image.IsValueCreated))
            {
                Image.Value.ContinueWith(Done => Done.Result?.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
            }

            Images.Clear();
            ReleaseBlur();
            ReleaseLooks();
            ReleaseFlow();
            Vertex.Dispose();
            YuvShader.Dispose();
            RgbShader.Dispose();
            BlurShader.Dispose();
            LumaShader.Dispose();
            ChromaShader.Dispose();
            Constants.Dispose();
            Sampler.Dispose();
            Blend.Dispose();
            Opaque.Dispose();
            Rasterizer.Dispose();
        }
    }

    private readonly record struct Picture(ID3D11ShaderResourceView Plane0, ID3D11ShaderResourceView? Plane1, ColorMatrix Matrix, float Right, float Bottom, int Rotation, float Left = 0, float Top = 0, int Transfer = -1, bool Wide = false)
    {
        public static Picture Of(GpuFrame Frame) => new(Frame.Plane0, Frame.Plane1, Frame.Matrix, Frame.Width / (float)Frame.TextureWidth, Frame.Height / (float)Frame.TextureHeight, Frame.Rotation, 0, 0, Frame.Transfer, Frame.Wide);

        public static Picture Part(GpuFrame Frame, Rect Area) => new(Frame.Plane0, Frame.Plane1, Frame.Matrix,
            (float)(Area.Right / Frame.TextureWidth), (float)(Area.Bottom / Frame.TextureHeight), 0, (float)(Area.Left / Frame.TextureWidth), (float)(Area.Top / Frame.TextureHeight), Frame.Transfer, Frame.Wide);
    }

    public static int OutputOf(ProjectState Project) => Project.ColorSpace switch
    {
        "Rec. 2020 PQ" => 1,
        "Rec. 2020 HLG" => 2,
        _ => 0
    };

    private int Output => OutputOf(Canvas.Project);

    public bool Display { get; set; }

    private void Draw(Picture Frame, Rect Destination, double Alpha, double Brightness, int TargetWidth, int TargetHeight, ID3D11BlendState State, double Degrees = 0, System.Windows.Point? Pivot = null)
    {
        ID3D11DeviceContext Context = Gpu.Context;
        Context.RSSetViewport(new Viewport(0, 0, TargetWidth, TargetHeight));
        Context.OMSetBlendState(State);
        Context.PSSetShader(Frame.Plane1 is null ? RgbShader : YuvShader);
        Context.PSSetShaderResources(0, [Frame.Plane0, Frame.Plane1!]);
        float Right = Frame.Right;
        float Bottom = Frame.Bottom;
        float Left = Frame.Left;
        float Top = Frame.Top;
        Vector2[] Corners = Frame.Rotation switch
        {
            90 => [new(Left, Bottom), new(Left, Top), new(Right, Bottom), new(Right, Top)],
            180 => [new(Right, Bottom), new(Left, Bottom), new(Right, Top), new(Left, Top)],
            270 => [new(Right, Top), new(Right, Bottom), new(Left, Top), new(Left, Bottom)],
            _ => [new(Left, Top), new(Right, Top), new(Left, Bottom), new(Right, Bottom)]
        };
        Parameters Values = new()
        {
            Destination = new Vector4(
                (float)(Destination.Left / TargetWidth * 2 - 1),
                (float)(1 - Destination.Top / TargetHeight * 2),
                (float)(Destination.Right / TargetWidth * 2 - 1),
                (float)(1 - Destination.Bottom / TargetHeight * 2)),
            UvTop = new Vector4(Corners[0], Corners[1].X, Corners[1].Y),
            UvBottom = new Vector4(Corners[2], Corners[3].X, Corners[3].Y),
            Red = Frame.Matrix.Red,
            Green = Frame.Matrix.Green,
            Blue = Frame.Matrix.Blue,
            Extra = new Vector4((float)Alpha, (float)Brightness, Frame.Transfer < 0 ? Output : Frame.Transfer, Output),
            Turn = new Vector4((float)Math.Cos(Degrees * Math.PI / 180), (float)Math.Sin(Degrees * Math.PI / 180), (float)(Pivot?.X ?? 0), (float)(Pivot?.Y ?? 0)),
            Size = new Vector4(TargetWidth, TargetHeight, Pivot is null ? 0 : 1, Frame.Transfer < 0 ? 0 : (Output > 0) == Frame.Wide ? 0 : Output > 0 ? 1 : -1)
        };
        Context.UpdateSubresource(in Values, Constants);
        Context.Draw(4, 0);
    }

    private void DrawBlurred(GpuFrame Frame, Rect Backdrop, double Alpha, ID3D11RenderTargetView Target, int TargetWidth, int TargetHeight)
    {
        int Width = Math.Max(2, (int)Math.Ceiling(Backdrop.Width / 8));
        int Height = Math.Max(2, (int)Math.Ceiling(Backdrop.Height / 8));
        EnsureBlur(Width, Height);
        ID3D11DeviceContext Context = Gpu.Context;
        Context.OMSetRenderTargets(BlurTargets[0]!);
        Draw(Picture.Of(Frame), new Rect(0, 0, Width, Height), 1, 0, Width, Height, Opaque);
        for (int Pass = 0; Pass < 3; Pass++)
        {
            BlurPass(0, 1, new Vector2(1f / Width, 0), Width, Height);
            BlurPass(1, 0, new Vector2(0, 1f / Height), Width, Height);
        }

        Context.OMSetRenderTargets(Target);
        Draw(new Picture(BlurViews[0]!, null, ColorMatrix.Identity, 1, 1, 0), Backdrop, Alpha, -0.06, TargetWidth, TargetHeight, Blend);
    }

    private void BlurPass(int From, int To, Vector2 Step, int Width, int Height)
    {
        ID3D11DeviceContext Context = Gpu.Context;
        Context.PSSetShaderResources(0, [null!, null!]);
        Context.OMSetRenderTargets(BlurTargets[To]!);
        Context.RSSetViewport(new Viewport(0, 0, Width, Height));
        Context.OMSetBlendState(Opaque);
        Context.PSSetShader(BlurShader);
        Context.PSSetShaderResources(0, [BlurViews[From]!]);
        Parameters Values = new()
        {
            Destination = new Vector4(-1, 1, 1, -1),
            UvTop = new Vector4(0, 0, 1, 0),
            UvBottom = new Vector4(0, 1, 1, 1),
            Extra = new Vector4(1, 0, Step.X, Step.Y),
            Turn = Vector4.UnitX,
            Size = new Vector4(Width, Height, 0, 0)
        };
        Context.UpdateSubresource(in Values, Constants);
        Context.Draw(4, 0);
        Context.PSSetShaderResources(0, [null!]);
    }

    private void EnsureBlur(int Width, int Height)
    {
        if (BlurSize == (Width, Height))
        {
            return;
        }

        ReleaseBlur();
        BlurSize = (Width, Height);
        for (int Index = 0; Index < 2; Index++)
        {
            BlurTextures[Index] = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
            BlurTargets[Index] = Gpu.Device.CreateRenderTargetView(BlurTextures[Index]!);
            BlurViews[Index] = Gpu.Device.CreateShaderResourceView(BlurTextures[Index]!);
        }
    }

    private void ReleaseBlur()
    {
        for (int Index = 0; Index < 2; Index++)
        {
            BlurViews[Index]?.Dispose();
            BlurTargets[Index]?.Dispose();
            BlurTextures[Index]?.Dispose();
            (BlurViews[Index], BlurTargets[Index], BlurTextures[Index]) = (null, null, null);
        }

        BlurSize = default;
    }

    public int ImageLimit { get; set; }

    public void Warm(string FilePath) => _ = Loading(FilePath);

    private Task<GpuFrame?> Loading(string FilePath)
    {
        int Limit = ImageLimit;
        return Images.GetOrAdd($"{Limit}|{FilePath}", _ => new Lazy<Task<GpuFrame?>>(() => Task.Run(() => ImageLoader.Load(FilePath, Limit)))).Value;
    }

    private GpuFrame? Image(string FilePath) => Loading(FilePath).GetAwaiter().GetResult();

    private static Rect Scale(Rect Value, double ScaleX, double ScaleY) => new(Value.X * ScaleX, Value.Y * ScaleY, Value.Width * ScaleX, Value.Height * ScaleY);

    public static void Probe(ID3D11Device Device)
    {
        using ID3D11VertexShader Place = Device.CreateVertexShader(Compile("Place", "vs_4_0"));
        using ID3D11PixelShader Yuv = Device.CreatePixelShader(Compile("Yuv", "ps_4_0"));
        using ID3D11Texture2D Target = Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, 16, 16, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
    }

    private static byte[] Compile(string Entry, string Profile) => ShaderCache.Compile(Source, Entry, "Compositor.hlsl", Profile);
}
