using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Sequence.App.Models;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Rect = System.Windows.Rect;

namespace Sequence.App.Engine;

internal sealed partial class Compositor
{
    private const int MaximumPaths = 16;
    private const int MaximumPoints = 2048;

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct EffectValues
    {
        public Vector4 Info;
        public fixed float Values[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ShapeValues
    {
        public Vector4 Fill;
        public Vector4 Stroke;
        public Vector4 Extra;
        public fixed float PathInfo[MaximumPaths * 4];
        public fixed float PathStyle[MaximumPaths * 4];
        public fixed float Points[MaximumPoints * 2];
    }

    internal const string LookHeader = """
        cbuffer Effect : register(b1)
        {
            float4 Info;
            float4 V[8];
        };

        cbuffer Shapes : register(b2)
        {
            float4 Fill;
            float4 Stroke;
            float4 ShapeExtra;
            float4 PathInfo[16];
            float4 PathStyle[16];
            float4 Points[1024];
        };

        Texture2D Plane0 : register(t0);
        Texture2D Plane1 : register(t1);
        Texture3D Cube : register(t2);
        SamplerState Linear : register(s0);

        struct Vertex
        {
            float4 Position : SV_Position;
            float2 Uv : TEXCOORD0;
        };

        float P(int Index) { return V[Index >> 2][Index & 3]; }
        float4 Here(Vertex In) { return Plane0.Load(int3(In.Position.xy, 0)); }
        float2 UvOf(Vertex In) { return In.Position.xy / Info.xy; }
        float LumaOf(float3 Color) { return dot(Color, float3(0.2126, 0.7152, 0.0722)); }
        float3 Unpremultiply(float4 Color) { return Color.a > 0 ? Color.rgb / Color.a : 0; }
        float4 Source(float2 Uv) { return Plane0.Sample(Linear, Uv); }
        float Parameter(int Index) { return P(Index); }
        float Time() { return Info.z; }
        float PixelScale() { return Info.w; }
        float2 PixelSize() { return 1 / Info.xy; }
        """;

    private const string LookSource = ColorFunctions + LookHeader + """

        float4 Display(Vertex In) : SV_Target
        {
            float4 Color = Here(In);
            float3 Nits = mul(Narrow, ToNits(Color.rgb, P(0)));
            return float4(FromNits(Shoulder(Nits), 0), 1);
        }

        float4 Plain(Vertex In) : SV_Target { return Here(In); }

        float4 Over(Vertex In) : SV_Target { return Here(In) * P(0); }

        float4 Blur(Vertex In) : SV_Target
        {
            float Radius = P(0);
            float2 Direction = float2(P(1), P(2));
            if (Radius < 0.5) return Here(In);
            float Sigma = Radius / 2.5;
            float Step = max(1, Radius / 12);
            float2 Uv = UvOf(In);
            float4 Sum = 0;
            float Weights = 0;
            [loop] for (int Tap = -12; Tap <= 12; Tap++)
            {
                float Offset = Tap * Step;
                float Weight = exp(-Offset * Offset / (2 * Sigma * Sigma));
                Sum += Plane0.SampleLevel(Linear, Uv + Direction * Offset / Info.xy, 0) * Weight;
                Weights += Weight;
            }

            return Sum / Weights;
        }

        float4 Bright(Vertex In) : SV_Target
        {
            float4 Color = Here(In);
            float Level = LumaOf(Unpremultiply(Color));
            return Color * smoothstep(P(0) - 0.05, P(0) + 0.05, Level);
        }

        float4 AddMix(Vertex In) : SV_Target
        {
            float4 Base = Here(In);
            float4 Light = Plane1.Load(int3(In.Position.xy, 0)) * P(2);
            return float4(Base.rgb + Light.rgb, saturate(Base.a + Light.a));
        }

        float4 Sharpen(Vertex In) : SV_Target
        {
            float4 Base = Here(In);
            float4 Soft = Plane1.Load(int3(In.Position.xy, 0));
            return float4(clamp(Base.rgb + (Base.rgb - Soft.rgb) * P(0), 0, Base.a), Base.a);
        }

        float Hash(float2 At)
        {
            float3 Mixed = frac(float3(At.xyx) * 0.1031);
            Mixed += dot(Mixed, Mixed.yzx + 33.33);
            return frac((Mixed.x + Mixed.y) * Mixed.z);
        }

        float4 Grain(Vertex In) : SV_Target
        {
            float4 Color = Here(In);
            float2 Cell = floor(In.Position.xy / max(1, P(1) * Info.w));
            float Noise = Hash(Cell + frac(Info.z * 7.31) * 913.7) - 0.5;
            return float4(clamp(Color.rgb + Noise * P(0) * Color.a, 0, Color.a), Color.a);
        }

        float4 Vignette(Vertex In) : SV_Target
        {
            float4 Color = Here(In);
            float Aspect = Info.x / Info.y;
            float2 Offset = (UvOf(In) - 0.5) * float2(Aspect, 1);
            float Distance = length(Offset) / length(float2(Aspect, 1) * 0.5);
            float Shade = 1 - P(0) * smoothstep(P(1), P(1) + P(2), Distance);
            return float4(Color.rgb * Shade, Color.a);
        }

        float4 Distort(Vertex In) : SV_Target
        {
            float Aspect = Info.x / Info.y;
            float2 Uv = UvOf(In);
            float2 Offset = (Uv - 0.5) * float2(Aspect, 1);
            float Reach = dot(Offset, Offset) / (0.25 * (Aspect * Aspect + 1));
            Offset *= 1 - P(0) * 0.5 * Reach;
            Uv = Offset / float2(Aspect, 1) + 0.5;
            float Wavelength = max(1, P(2) * Info.w);
            Uv.x += P(1) * Info.w / Info.x * sin(6.2831853 * (In.Position.y / Wavelength + Info.z * P(3)));
            if (any(Uv < 0) || any(Uv > 1)) return 0;
            return Plane0.SampleLevel(Linear, Uv, 0);
        }

        float4 Chromatic(Vertex In) : SV_Target
        {
            float2 Uv = UvOf(In);
            float2 Shift = (Uv - 0.5) * 2 * P(0) * Info.w / Info.xy;
            float4 Red = Plane0.SampleLevel(Linear, Uv + Shift, 0);
            float4 Middle = Plane0.SampleLevel(Linear, Uv, 0);
            float4 Blue = Plane0.SampleLevel(Linear, Uv - Shift, 0);
            return float4(Red.r, Middle.g, Blue.b, max(Middle.a, max(Red.a, Blue.a)));
        }

        float3 HueSaturation(float3 Color)
        {
            float High = max(Color.r, max(Color.g, Color.b));
            float Low = min(Color.r, min(Color.g, Color.b));
            float Range = High - Low;
            float Hue = 0;
            if (Range > 1e-5)
            {
                if (High == Color.r) Hue = (Color.g - Color.b) / Range;
                else if (High == Color.g) Hue = 2 + (Color.b - Color.r) / Range;
                else Hue = 4 + (Color.r - Color.g) / Range;
                Hue = frac(Hue / 6 + 1) * 360;
            }

            return float3(Hue, High > 0 ? Range / High : 0, LumaOf(Color));
        }

        float Band(float Value, float Low, float High, float Soft)
        {
            return smoothstep(Low - Soft, Low, Value) * (1 - smoothstep(High, High + Soft, Value));
        }

        float4 Grade(Vertex In) : SV_Target
        {
            float4 Source = Here(In);
            if (Source.a <= 0) return Source;
            float3 Original = Source.rgb / Source.a;
            float3 Color = Original * exp2(P(0));
            Color *= float3(1 + P(1) * 0.25, 1 - P(2) * 0.25, 1 - P(1) * 0.25);
            float3 Lift = P(5) + float3(P(6), P(7), P(8));
            float3 Gamma = P(9) + float3(P(10), P(11), P(12));
            float3 Gain = P(13) + float3(P(14), P(15), P(16));
            Color = Color * (1 + Gain);
            Color = Color + Lift * (1 - Color);
            Color = pow(max(Color, 0), 1 / max(0.05, 1 + Gamma));
            Color = (Color - 0.5) * (1 + P(3)) + 0.5;
            float Level = LumaOf(Color);
            Color = saturate(Level + (Color - Level) * P(4));
            float3 At = Color * (255.0 / 256.0) + 0.5 / 256.0;
            Color = float3(Plane1.SampleLevel(Linear, float2(At.r, 0.5), 0).r, Plane1.SampleLevel(Linear, float2(At.g, 0.5), 0).g, Plane1.SampleLevel(Linear, float2(At.b, 0.5), 0).b);
            float Key = 1;
            if (P(17) > 0.5)
            {
                float3 Hsl = HueSaturation(Original);
                float Soft = P(24);
                float Distance = abs(frac((Hsl.x - P(18)) / 360 + 0.5) - 0.5) * 360;
                Key = (1 - smoothstep(P(19) * 0.5, P(19) * 0.5 + Soft * 60 + 0.001, Distance))
                    * Band(Hsl.y, P(20), P(21), Soft * 0.2 + 0.001)
                    * Band(Hsl.z, P(22), P(23), Soft * 0.2 + 0.001);
            }

            if (P(25) > 0.5) return float4(Key.xxx * Source.a, Source.a);
            return float4(lerp(Original, Color, Key) * Source.a, Source.a);
        }

        float4 Lut(Vertex In) : SV_Target
        {
            float4 Source = Here(In);
            if (Source.a <= 0) return Source;
            float3 Original = saturate(Source.rgb / Source.a);
            float Size = Info.z;
            float3 Graded = Cube.SampleLevel(Linear, Original * ((Size - 1) / Size) + 0.5 / Size, 0).rgb;
            return float4(lerp(Original, Graded, P(0)) * Source.a, Source.a);
        }

        float4 Key(Vertex In) : SV_Target
        {
            float4 Source = Here(In);
            if (Source.a <= 0) return Source;
            float3 Color = Source.rgb / Source.a;
            float3 Hsl = HueSaturation(Color);
            float Distance = abs(frac((Hsl.x - P(0)) / 360 + 0.5) - 0.5) * 2;
            float Keyed = smoothstep(P(1), P(1) + P(2) + 0.001, Distance);
            float Strength = smoothstep(0.08, 0.3, Hsl.y);
            float Alpha = lerp(1, Keyed, Strength);
            float Near = (1 - smoothstep(P(1), P(1) + 0.35, Distance)) * Strength * P(3);
            Color = lerp(Color, Hsl.zzz, Near);
            float Kept = Source.a * Alpha;
            return float4(Color * Kept, Kept);
        }

        float2 PointAt(int Index)
        {
            float4 Pair = Points[Index >> 1];
            return (Index & 1) ? Pair.zw : Pair.xy;
        }

        float Distance(float2 At, int First, int Count)
        {
            float2 Start = PointAt(First);
            float Nearest = dot(At - Start, At - Start);
            float Sign = 1;
            [loop] for (int Index = 0; Index < Count; Index++)
            {
                float2 A = PointAt(First + Index);
                float2 B = PointAt(First + (Index + Count - 1) % Count);
                float2 Edge = B - A;
                float2 Reach = At - A;
                float2 Gap = Reach - Edge * saturate(dot(Reach, Edge) / max(1e-6, dot(Edge, Edge)));
                Nearest = min(Nearest, dot(Gap, Gap));
                bool3 Crossing = bool3(At.y >= A.y, At.y < B.y, Edge.x * Reach.y > Edge.y * Reach.x);
                if (all(Crossing) || all(!Crossing)) Sign = -Sign;
            }

            return Sign * sqrt(Nearest);
        }

        float Coverage(float2 At)
        {
            int Count = (int)ShapeExtra.y;
            float Total = PathStyle[0].w < 0.5 ? 0 : 1;
            [loop] for (int Path = 0; Path < Count; Path++)
            {
                float Signed = Distance(At, (int)PathInfo[Path].x, (int)PathInfo[Path].y) - PathStyle[Path].y;
                float Feather = max(1, PathStyle[Path].x);
                float Amount = saturate(0.5 - Signed / Feather) * PathStyle[Path].z;
                if (PathInfo[Path].z > 0.5) Amount = 1 - Amount;
                int Mode = (int)PathStyle[Path].w;
                if (Mode == 0) Total = max(Total, Amount);
                else if (Mode == 1) Total *= 1 - Amount;
                else Total = min(Total, Amount);
            }

            return Total;
        }

        float4 Mask(Vertex In) : SV_Target
        {
            float Amount = Coverage(In.Position.xy);
            return lerp(Plane1.Load(int3(In.Position.xy, 0)), Here(In), Amount);
        }

        float Combined(float2 At)
        {
            int Count = (int)ShapeExtra.y;
            float Result = 1e9;
            [loop] for (int Path = 0; Path < Count; Path++)
            {
                float Next = Distance(At, (int)PathInfo[Path].x, (int)PathInfo[Path].y);
                int Operation = (int)PathInfo[Path].w;
                if (Path == 0 || Operation == 0) Result = min(Result, Next);
                else if (Operation == 1) Result = max(Result, -Next);
                else if (Operation == 2) Result = max(Result, Next);
                else Result = max(min(Result, Next), -max(Result, Next));
            }

            return Result;
        }

        float4 Shape(Vertex In) : SV_Target
        {
            float Signed = Combined(In.Position.xy);
            float Inside = saturate(0.5 - Signed);
            float4 Color = Fill * Inside;
            float Width = ShapeExtra.x;
            if (Width > 0)
            {
                float Line = saturate(Width * 0.5 + 0.5 - abs(Signed));
                Color = Stroke * Line + Color * (1 - Stroke.a * Line);
            }

            return Color;
        }

        float4 ModelMask(Vertex In) : SV_Target
        {
            float Cover = Plane1.Load(int3(In.Position.xy, 0)).r;
            if (P(0) > 0.5) Cover = 1 - Cover;
            Cover = lerp(1, Cover, P(1));
            if (P(2) > 0.5) Cover = 1 - Cover;
            return Here(In) * Cover;
        }

        float4 Matte(Vertex In) : SV_Target
        {
            float4 Layer = Here(In);
            float4 Cut = Plane1.Load(int3(In.Position.xy, 0));
            int Mode = (int)P(0);
            float Amount = Mode <= 2 ? Cut.a : LumaOf(Cut.rgb);
            if (Mode == 2 || Mode == 4) Amount = 1 - Amount;
            return Layer * Amount;
        }

        float3 Mix(float3 Base, float3 Top, int Mode)
        {
            if (Mode == 1) return min(1, Base + Top);
            if (Mode == 2) return Base * Top;
            if (Mode == 3) return Base + Top - Base * Top;
            if (Mode == 4) return lerp(2 * Base * Top, 1 - 2 * (1 - Base) * (1 - Top), step(0.5, Base));
            if (Mode == 5) return (1 - 2 * Top) * Base * Base + 2 * Top * Base;
            if (Mode == 6) return min(Base, Top);
            if (Mode == 7) return max(Base, Top);
            if (Mode == 8) return abs(Base - Top);
            return Top;
        }

        float4 Blend(Vertex In) : SV_Target
        {
            float4 Base = Plane1.Load(int3(In.Position.xy, 0));
            float4 Top = Here(In) * P(1);
            if (Top.a <= 0) return Base;
            float3 Under = Base.a > 0 ? Base.rgb / Base.a : 0;
            float3 Mixed = (1 - Base.a) * (Top.rgb / Top.a) + Base.a * Mix(Under, Top.rgb / Top.a, (int)P(0));
            return float4(Top.a * Mixed + (1 - Top.a) * Base.rgb, Top.a + Base.a * (1 - Top.a));
        }
        """;

    private sealed class Surface(ID3D11Texture2D Texture, ID3D11RenderTargetView Target, ID3D11ShaderResourceView View) : IDisposable
    {
        public ID3D11Texture2D Texture { get; } = Texture;
        public ID3D11RenderTargetView Target { get; } = Target;
        public ID3D11ShaderResourceView View { get; } = View;

        public void Dispose()
        {
            View.Dispose();
            Target.Dispose();
            Texture.Dispose();
        }
    }

    private readonly Dictionary<string, ID3D11PixelShader> LookShaders = [];
    private readonly Dictionary<string, ID3D11PixelShader?> PluginShaders = [];
    private readonly List<Surface> Pool = [];
    private readonly List<Surface> Rented = [];
    private readonly Dictionary<int, (ID3D11Texture2D Texture, ID3D11ShaderResourceView View)> CurveTextures = [];
    private readonly Dictionary<string, (ID3D11Texture3D Texture, ID3D11ShaderResourceView View, int Size)?> CubeTextures = new(StringComparer.OrdinalIgnoreCase);
    private ID3D11Buffer EffectConstants = null!;
    private ID3D11BlendState Additive = null!;
    private ID3D11Buffer ShapeConstants = null!;
    private (int Width, int Height) PoolSize;
    private ID3D11Texture2D? BackdropTexture;
    private ID3D11ShaderResourceView? BackdropView;

    public Format SurfaceFormat { get; set; } = Format.R16G16B16A16_Float;

    private void CreateLooks(ID3D11Device Device)
    {
        foreach (string Entry in new[] { "Display", "Plain", "Over", "Blur", "Bright", "AddMix", "Sharpen", "Grain", "Vignette", "Distort", "Chromatic", "Grade", "Lut", "Key", "Mask", "Shape", "Matte", "Blend", "ModelMask" })
        {
            LookShaders[Entry] = Device.CreatePixelShader(ShaderCache.Compile(LookSource, Entry, "Looks.hlsl", "ps_4_0"));
        }

        Additive = Device.CreateBlendState(new BlendDescription(Vortice.Direct3D11.Blend.One, Vortice.Direct3D11.Blend.One));
        EffectConstants = Device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<EffectValues>(), BindFlags.ConstantBuffer, ResourceUsage.Default));
        ShapeConstants = Device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<ShapeValues>(), BindFlags.ConstantBuffer, ResourceUsage.Default));
    }

    public void Warm()
    {
        using ID3D11Texture2D Texture = Gpu.Device.CreateTexture2D(new Texture2DDescription(SurfaceFormat, 16, 16, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        using ID3D11RenderTargetView Target = Gpu.Device.CreateRenderTargetView(Texture);
        using ID3D11Texture2D Source = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm, 16, 16, 1, 1, BindFlags.ShaderResource));
        using ID3D11ShaderResourceView View = Gpu.Device.CreateShaderResourceView(Source);
        foreach (ID3D11PixelShader Shader in LookShaders.Values.Concat([YuvShader, RgbShader, BlurShader, LumaShader, ChromaShader]))
        {
            Draw(Shader);
        }

        foreach (EffectDefinition Definition in EffectCatalog.BuiltIn.Concat(Transitions.Definitions).Where(Definition => Definition.Shader is not null))
        {
            lock (Gpu.Gate)
            {
                if (PluginShader(Definition) is { } Shader)
                {
                    Draw(Shader);
                }
            }
        }

        void Draw(ID3D11PixelShader Shader)
        {
            lock (Gpu.Gate)
            {
                ID3D11DeviceContext Context = Gpu.Context;
                Prepare();
                Context.PSSetConstantBuffer(1, EffectConstants);
                Context.PSSetConstantBuffer(2, ShapeConstants);
                Context.OMSetRenderTargets(Target);
                Context.RSSetViewport(new Viewport(0, 0, 16, 16));
                Context.OMSetBlendState(Opaque);
                Context.PSSetShader(Shader);
                Context.PSSetShaderResources(0, [View, View]);
                Context.Draw(4, 0);
                Context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
                Context.PSSetShaderResources(0, [null!, null!]);
                Context.Flush();
            }
        }
    }

    private void ReleaseLooks()
    {
        foreach (ID3D11PixelShader Shader in LookShaders.Values)
        {
            Shader.Dispose();
        }

        foreach (ID3D11PixelShader? Shader in PluginShaders.Values)
        {
            Shader?.Dispose();
        }

        foreach ((ID3D11Texture2D Texture, ID3D11ShaderResourceView View) in CurveTextures.Values)
        {
            View.Dispose();
            Texture.Dispose();
        }

        foreach ((ID3D11Texture3D Texture, ID3D11ShaderResourceView View, int _) in CubeTextures.Values.Where(Item => Item.HasValue).Select(Item => Item!.Value))
        {
            View.Dispose();
            Texture.Dispose();
        }

        ReleasePool();
        foreach ((ID3D11Texture2D Texture, ID3D11ShaderResourceView View) in MaskTextures.Values)
        {
            View.Dispose();
            Texture.Dispose();
        }

        MaskTextures.Clear();
        Additive?.Dispose();
        EffectConstants?.Dispose();
        ShapeConstants?.Dispose();
    }

    private void ReleasePool()
    {
        foreach (Surface Item in Pool.Concat(Rented))
        {
            Item.Dispose();
        }

        Pool.Clear();
        Rented.Clear();
        BackdropView?.Dispose();
        BackdropTexture?.Dispose();
        (BackdropView, BackdropTexture) = (null, null);
    }

    public void Reserve(int Width, int Height, int Count)
    {
        List<Surface> Made = [];
        for (int Index = 0; Index < Count; Index++)
        {
            ID3D11Texture2D Texture = Gpu.Device.CreateTexture2D(new Texture2DDescription(SurfaceFormat, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
            Made.Add(new Surface(Texture, Gpu.Device.CreateRenderTargetView(Texture), Gpu.Device.CreateShaderResourceView(Texture)));
        }

        lock (Gpu.Gate)
        {
            if (PoolSize != (Width, Height) && Rented.Count == 0)
            {
                ReleasePool();
                PoolSize = (Width, Height);
            }

            foreach (Surface Item in Made)
            {
                if (PoolSize == (Width, Height) && Pool.Count + Rented.Count < Count)
                {
                    Gpu.Context.ClearRenderTargetView(Item.Target, new Color4(0, 0, 0, 0));
                    Pool.Add(Item);
                }
                else
                {
                    Item.Dispose();
                }
            }
        }
    }

    private Surface Rent()
    {
        if (PoolSize != (Canvas.Width, Canvas.Height))
        {
            ReleasePool();
            PoolSize = (Canvas.Width, Canvas.Height);
        }

        Surface Item;
        if (Pool.Count > 0)
        {
            Item = Pool[^1];
            Pool.RemoveAt(Pool.Count - 1);
        }
        else
        {
            ID3D11Texture2D Texture = Gpu.Device.CreateTexture2D(new Texture2DDescription(SurfaceFormat, (uint)Canvas.Width, (uint)Canvas.Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
            Item = new Surface(Texture, Gpu.Device.CreateRenderTargetView(Texture), Gpu.Device.CreateShaderResourceView(Texture));
        }

        Rented.Add(Item);
        Gpu.Context.ClearRenderTargetView(Item.Target, new Color4(0, 0, 0, 0));
        return Item;
    }

    private void Return(Surface? Item)
    {
        if (Item is not null && Rented.Remove(Item))
        {
            Pool.Add(Item);
        }
    }

    private unsafe void Pass(string Shader, ID3D11RenderTargetView To, ReadOnlySpan<float> Values, ID3D11ShaderResourceView? First, ID3D11ShaderResourceView? Second = null, ID3D11ShaderResourceView? Cube = null, double Time = 0, ID3D11BlendState? State = null, ID3D11PixelShader? Custom = null)
    {
        ID3D11DeviceContext Context = Gpu.Context;
        Context.PSSetShaderResources(0, [null!, null!, null!]);
        Context.OMSetRenderTargets(To);
        Context.RSSetViewport(new Viewport(0, 0, Canvas.Width, Canvas.Height));
        Context.OMSetBlendState(State ?? Opaque);
        Context.PSSetShader(Custom ?? LookShaders[Shader]);
        Parameters Full = new()
        {
            Destination = new Vector4(-1, 1, 1, -1),
            UvTop = new Vector4(0, 0, 1, 0),
            UvBottom = new Vector4(0, 1, 1, 1),
            Turn = Vector4.UnitX,
            Size = new Vector4(Canvas.Width, Canvas.Height, 0, 0)
        };
        Context.UpdateSubresource(in Full, Constants);
        EffectValues Effect = new() { Info = new Vector4(Canvas.Width, Canvas.Height, (float)Time, (float)Canvas.ScaleX) };
        for (int Index = 0; Index < Math.Min(32, Values.Length); Index++)
        {
            Effect.Values[Index] = Values[Index];
        }

        Context.UpdateSubresource(in Effect, EffectConstants);
        Context.PSSetConstantBuffer(1, EffectConstants);
        Context.PSSetConstantBuffer(2, ShapeConstants);
        Context.PSSetShaderResources(0, [First!, Second!, Cube!]);
        Context.Draw(4, 0);
        Context.PSSetShaderResources(0, [null!, null!, null!]);
    }

    private bool DrawLook(Layer Layer, Look Look, GpuFrame? Frame, ID3D11RenderTargetView Target)
    {
        Surface Work = Rent();
        if (Look.Smear.Count > 0)
        {
            foreach (Layer Sample in Look.Smear)
            {
                Surface Single = Rent();
                DrawBody(Sample, Frame, Single);
                Pass("Over", Work.Target, [1f / Look.Smear.Count], Single.View, State: Additive);
                Return(Single);
                Prepare();
            }
        }
        else
        {
            DrawBody(Layer, Frame, Work);
        }

        (Work, bool Complete) = Finish(Layer, Look, Work, Bounds(Layer, Frame), false);
        if (Look.Blend == BlendMode.Normal)
        {
            Pass("Over", Target, [(float)Layer.Alpha], Work.View, State: Blend);
        }
        else
        {
            ID3D11ShaderResourceView Under = Backdrop(Target);
            Pass("Blend", Target, [(float)Look.Blend, (float)Layer.Alpha], Work.View, Under);
        }

        Return(Work);
        Prepare();
        return Complete;
    }

    private void DrawBody(Layer Layer, GpuFrame? Frame, Surface Work)
    {
        Gpu.Context.OMSetRenderTargets(Work.Target);
        if (Layer.Clip.Kind == MediaKind.Shape)
        {
            DrawShape(Layer, Work);
        }
        else
        {
            DrawPicture(Layer, Frame!, Work.Target, 1);
        }
    }

    private void Adjustment(Layer Layer, Look Look, ID3D11RenderTargetView Target)
    {
        Surface Work = Rent();
        Pass("Plain", Work.Target, [], Backdrop(Target));
        (Work, _) = Finish(Layer, Look, Work, Layer.Destination, true);
        Pass("Over", Target, [(float)Layer.Alpha], Work.View, State: Blend);
        Return(Work);
        Prepare();
    }

    private (Surface Work, bool Complete) Finish(Layer Layer, Look Look, Surface Work, Rect Area, bool Adjusting)
    {
        bool Complete = true;
        List<MaskShape> EffectMasks = Look.Masks.Where(Mask => Mask.ForEffects || Adjusting).ToList();
        Surface? Untouched = null;
        if (Adjusting && EffectMasks.Count > 0)
        {
            Untouched = Rent();
            Pass("Plain", Untouched.Target, [], Work.View);
        }

        foreach (EffectPass Effect in Look.Effects)
        {
            Surface Before = Work;
            Work = RunEffect(Effect, Work, Layer.Local);
            if (Effect.Effect.LimitToMask && !Adjusting && EffectMasks.Count > 0)
            {
                Surface Limited = Rent();
                LoadShapes(Layer, EffectMasks, Area);
                Pass("Mask", Limited.Target, [], Work.View, Before.View);
                Return(Work);
                Work = Limited;
            }

            if (Effect.Effect.LimitToMask && !Adjusting)
            {
                foreach (ModelMask Mask in Look.Models.Where(Mask => Mask.ForEffects))
                {
                    Surface Cover = Coverage(Layer, Mask, Area);
                    Surface Inside = Rent();
                    Pass("ModelMask", Inside.Target, [Mask.Invert ? 1 : 0, (float)Mask.Opacity, 0], Work.View, Cover.View);
                    Surface Outside = Rent();
                    Pass("ModelMask", Outside.Target, [Mask.Invert ? 1 : 0, (float)Mask.Opacity, 1], Before.View, Cover.View);
                    Surface Joined = Rent();
                    Pass("AddMix", Joined.Target, [0, 0, 1], Inside.View, Outside.View);
                    Return(Cover);
                    Return(Inside);
                    Return(Outside);
                    Return(Work);
                    Work = Joined;
                }
            }

            if (Before != Work)
            {
                Return(Before);
            }
        }

        List<MaskShape> Cut = Adjusting ? EffectMasks : Look.Masks.Where(Mask => !Mask.ForEffects).ToList();
        if (Cut.Count > 0)
        {
            Surface Masked = Rent();
            LoadShapes(Layer, Cut, Area);
            Pass("Mask", Masked.Target, [], Work.View, Untouched?.View);
            Return(Work);
            Work = Masked;
        }

        Return(Untouched);
        foreach (ModelMask Mask in Adjusting ? [] : Look.Models.Where(Mask => !Mask.ForEffects))
        {
            Surface Cover = Coverage(Layer, Mask, Area);
            Surface Kept = Rent();
            Pass("ModelMask", Kept.Target, [Mask.Invert ? 1 : 0, (float)Mask.Opacity, 0], Work.View, Cover.View);
            Return(Cover);
            Return(Work);
            Work = Kept;
        }

        if (Look.Matte != MatteMode.None)
        {
            Surface Cutout = Rent();
            foreach (Layer Item in Look.MatteLayers)
            {
                Prepare();
                Complete &= DrawLayer(Item, Cutout.Target);
            }

            Surface Matted = Rent();
            Pass("Matte", Matted.Target, [(float)Look.Matte], Work.View, Cutout.View);
            Return(Cutout);
            Return(Work);
            Work = Matted;
        }

        return (Work, Complete);
    }

    private Surface RunEffect(EffectPass Effect, Surface Work, double Time)
    {
        float[] Values = Effect.Values;
        double Scale = Canvas.ScaleX;
        switch (Effect.Effect.Kind)
        {
            case "Blur":
                return Blurred(Work, Values[0] * Scale);
            case "Glow":
            {
                Surface Bright = Rent();
                Pass("Bright", Bright.Target, [Values[0]], Work.View);
                Surface Soft = Blurred(Bright, Values[1] * Scale);
                Return(Bright);
                Surface Lit = Rent();
                Pass("AddMix", Lit.Target, [0, 0, Values[2]], Work.View, Soft.View);
                Return(Soft);
                return Lit;
            }
            case "Sharpen":
            {
                Surface Soft = Blurred(Work, Values[1] * Scale);
                Surface Sharp = Rent();
                Pass("Sharpen", Sharp.Target, [Values[0]], Work.View, Soft.View);
                Return(Soft);
                return Sharp;
            }
            case "Color":
            {
                Surface Graded = Rent();
                Pass("Grade", Graded.Target, Values, Work.View, CurveTexture(Effect.Effect));
                return Graded;
            }
            case "Lut":
            {
                if (CubeTexture(Effect.Effect.Path) is not { } Cube)
                {
                    return Work;
                }

                Surface Graded = Rent();
                Pass("Lut", Graded.Target, Values, Work.View, null, Cube.View, Cube.Size);
                return Graded;
            }
            case "Grain" or "Vignette" or "Distort" or "Chromatic" or "Key":
            {
                Surface Output = Rent();
                Pass(Effect.Effect.Kind, Output.Target, Values, Work.View, Time: Time);
                return Output;
            }
            default:
            {
                if (PluginShader(Effect.Effect.Definition) is not { } Shader)
                {
                    return Work;
                }

                Surface Output = Rent();
                Pass("", Output.Target, Values, Work.View, Time: Time, Custom: Shader);
                return Output;
            }
        }
    }

    private readonly Dictionary<(string Key, int Index), (ID3D11Texture2D Texture, ID3D11ShaderResourceView View)> MaskTextures = [];
    private readonly Queue<(string Key, int Index)> MaskOrder = new();

    private unsafe ID3D11ShaderResourceView MaskTexture(ModelMask Mask)
    {
        if (MaskTextures.TryGetValue((Mask.Key, Mask.Index), out (ID3D11Texture2D Texture, ID3D11ShaderResourceView View) Known))
        {
            return Known.View;
        }

        ReadOnlySpan<byte> Frame = Mask.File.Frame(Mask.Index);
        ID3D11Texture2D Texture;
        fixed (byte* Data = Frame)
        {
            Texture = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R8_UNorm, (uint)Mask.File.Width, (uint)Mask.File.Height, 1, 1, BindFlags.ShaderResource), [new SubresourceData(Data, (uint)Mask.File.Width)]);
        }

        ID3D11ShaderResourceView View = Gpu.Device.CreateShaderResourceView(Texture);
        MaskTextures[(Mask.Key, Mask.Index)] = (Texture, View);
        MaskOrder.Enqueue((Mask.Key, Mask.Index));
        while (MaskOrder.Count > 8 && MaskOrder.Dequeue() is var Oldest && MaskTextures.Remove(Oldest, out (ID3D11Texture2D Texture, ID3D11ShaderResourceView View) Stale))
        {
            Stale.View.Dispose();
            Stale.Texture.Dispose();
        }

        return View;
    }

    private Surface Coverage(Layer Layer, ModelMask Mask, Rect Area)
    {
        Surface Cover = Rent();
        Gpu.Context.OMSetRenderTargets(Cover.Target);
        System.Windows.Point? Pivot = Layer.Pivot is { } At ? new System.Windows.Point(At.X * Canvas.ScaleX, At.Y * Canvas.ScaleY) : null;
        Draw(new Picture(MaskTexture(Mask), null, ColorMatrix.Identity, 1, 1, 0), Scale(Area, Canvas.ScaleX, Canvas.ScaleY), 1, 0, Canvas.Width, Canvas.Height, Opaque, Layer.Rotation, Pivot);
        if (Mask.Feather <= 0)
        {
            return Cover;
        }

        Surface Soft = Blurred(Cover, Mask.Feather * Canvas.ScaleX);
        Return(Cover);
        return Soft;
    }

    private Surface Blurred(Surface Work, double Radius)
    {
        Surface Across = Rent();
        Pass("Blur", Across.Target, [(float)Radius, 1, 0], Work.View);
        Surface Down = Rent();
        Pass("Blur", Down.Target, [(float)Radius, 0, 1], Across.View);
        Return(Across);
        return Down;
    }

    private ID3D11ShaderResourceView Backdrop(ID3D11RenderTargetView Target)
    {
        using ID3D11Resource Resource = Target.Resource;
        using ID3D11Texture2D Texture = Resource.QueryInterface<ID3D11Texture2D>();
        Texture2DDescription Description = Texture.Description;
        if (BackdropTexture is null || BackdropTexture.Description.Width != Description.Width || BackdropTexture.Description.Height != Description.Height || BackdropTexture.Description.Format != Description.Format)
        {
            BackdropView?.Dispose();
            BackdropTexture?.Dispose();
            BackdropTexture = Gpu.Device.CreateTexture2D(new Texture2DDescription(Description.Format, Description.Width, Description.Height, 1, 1, BindFlags.ShaderResource));
            BackdropView = Gpu.Device.CreateShaderResourceView(BackdropTexture);
        }

        Gpu.Context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        Gpu.Context.CopyResource(BackdropTexture, Texture);
        return BackdropView!;
    }

    private Point ToTarget(Layer Layer, Rect Area, double X, double Y)
    {
        Point At = new(Area.X + X * Area.Width, Area.Y + Y * Area.Height);
        if (Layer.Rotation != 0)
        {
            At = new RenderPlan.Transform(Layer.Pivot ?? new Point(Area.X + Area.Width / 2, Area.Y + Area.Height / 2), 1, Layer.Rotation, 0, 0).Map(At);
        }

        return new Point(At.X * Canvas.ScaleX, At.Y * Canvas.ScaleY);
    }

    private unsafe void LoadShapes(Layer Layer, IReadOnlyList<MaskShape> Masks, Rect Area)
    {
        ShapeValues Values = new();
        int Written = 0;
        int Paths = 0;
        foreach (MaskShape Mask in Masks.Take(MaximumPaths))
        {
            int Count = Math.Min(Mask.Line.Count, MaximumPoints - Written);
            if (Count < 3)
            {
                continue;
            }

            for (int Index = 0; Index < Count; Index++)
            {
                Point At = ToTarget(Layer, Area, Mask.Line[Index].X, Mask.Line[Index].Y);
                Values.Points[(Written + Index) * 2] = (float)At.X;
                Values.Points[(Written + Index) * 2 + 1] = (float)At.Y;
            }

            Values.PathInfo[Paths * 4] = Written;
            Values.PathInfo[Paths * 4 + 1] = Count;
            Values.PathInfo[Paths * 4 + 2] = Mask.Invert ? 1 : 0;
            Values.PathStyle[Paths * 4] = (float)(Mask.Feather * Canvas.ScaleX);
            Values.PathStyle[Paths * 4 + 1] = (float)(Mask.Expansion * Canvas.ScaleX);
            Values.PathStyle[Paths * 4 + 2] = (float)Mask.Opacity;
            Values.PathStyle[Paths * 4 + 3] = (float)Mask.Mode;
            Written += Count;
            Paths++;
        }

        Values.Extra = new Vector4(0, Paths, 0, 0);
        Gpu.Context.UpdateSubresource(in Values, ShapeConstants);
    }

    private unsafe void DrawShape(Layer Layer, Surface Work)
    {
        if (Layer.Clip.Shape is not { } Style)
        {
            return;
        }

        ShapeValues Values = new();
        int Written = 0;
        int Paths = 0;
        foreach (ShapePath Path in Style.Paths.Take(MaximumPaths))
        {
            List<(double X, double Y)> Line = Path.Kind switch
            {
                ShapeKind.Rectangle when Path.Corner > 0 => Outline.Rounded(Path.Corner, Style.Width, Style.Height),
                ShapeKind.Ellipse => Outline.Flatten(ClipMask.Ellipse(0.5, 0.5, 0.5, 0.5), 16),
                _ => Outline.Flatten(Path.Points)
            };
            int Count = Math.Min(Line.Count, MaximumPoints - Written);
            if (Count < 3)
            {
                continue;
            }

            for (int Index = 0; Index < Count; Index++)
            {
                Point At = ToTarget(Layer, Layer.Destination, Line[Index].X, Line[Index].Y);
                Values.Points[(Written + Index) * 2] = (float)At.X;
                Values.Points[(Written + Index) * 2 + 1] = (float)At.Y;
            }

            Values.PathInfo[Paths * 4] = Written;
            Values.PathInfo[Paths * 4 + 1] = Count;
            Values.PathInfo[Paths * 4 + 3] = (float)Path.Operation;
            Written += Count;
            Paths++;
        }

        Values.Fill = Premultiplied(Style.Fill, Style.FillOpacity, Output);
        Values.Stroke = Premultiplied(Style.Stroke, 1, Output);
        Values.Extra = new Vector4((float)(Style.StrokeWidth * Canvas.ScaleX * Layer.Clip.ValueAt("Zoom", Layer.Local, Layer.Clip.Zoom)), Paths, 0, 0);
        Gpu.Context.UpdateSubresource(in Values, ShapeConstants);
        Pass("Shape", Work.Target, [], null);
    }

    private static Vector4 Premultiplied(string Hex, double Opacity, int Output)
    {
        Vector4 Plain = Premultiplied(Hex, Opacity);
        if (Output == 0 || Plain.W <= 0)
        {
            return Plain;
        }

        Vector3 Encoded = HdrColor.Encode(new Vector3(Plain.X, Plain.Y, Plain.Z) / Plain.W, Output);
        return new Vector4(Encoded * Plain.W, Plain.W);
    }

    private static Vector4 Premultiplied(string Hex, double Opacity)
    {
        System.Windows.Media.Color Color;
        try
        {
            Color = (System.Windows.Media.Color)ColorConverter.ConvertFromString(Hex);
        }
        catch (FormatException)
        {
            Color = System.Windows.Media.Colors.White;
        }

        float Alpha = (float)(Color.A / 255.0 * Math.Clamp(Opacity, 0, 1));
        return new Vector4(Color.R / 255f * Alpha, Color.G / 255f * Alpha, Color.B / 255f * Alpha, Alpha);
    }

    private unsafe ID3D11ShaderResourceView CurveTexture(ClipEffect Effect)
    {
        int Key = Look.CurveHash(Effect);
        if (CurveTextures.TryGetValue(Key, out (ID3D11Texture2D Texture, ID3D11ShaderResourceView View) Cached))
        {
            return Cached.View;
        }

        if (CurveTextures.Count > 64)
        {
            foreach ((ID3D11Texture2D Texture, ID3D11ShaderResourceView View) in CurveTextures.Values)
            {
                View.Dispose();
                Texture.Dispose();
            }

            CurveTextures.Clear();
        }

        double[] Master = CurveMath.Table(Effect.Curves.GetValueOrDefault("Master"));
        double[] Red = CurveMath.Table(Effect.Curves.GetValueOrDefault("Red"));
        double[] Green = CurveMath.Table(Effect.Curves.GetValueOrDefault("Green"));
        double[] Blue = CurveMath.Table(Effect.Curves.GetValueOrDefault("Blue"));
        Half[] Data = new Half[256 * 4];
        for (int Index = 0; Index < 256; Index++)
        {
            int Level = (int)Math.Round(Master[Index] * 255);
            Data[Index * 4] = (Half)Red[Level];
            Data[Index * 4 + 1] = (Half)Green[Level];
            Data[Index * 4 + 2] = (Half)Blue[Level];
            Data[Index * 4 + 3] = (Half)Master[Index];
        }

        fixed (Half* Pixels = Data)
        {
            ID3D11Texture2D Texture = Gpu.Device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, 256, 1, 1, 1, BindFlags.ShaderResource, ResourceUsage.Immutable),
                [new SubresourceData(Pixels, 256 * 8)]);
            ID3D11ShaderResourceView View = Gpu.Device.CreateShaderResourceView(Texture);
            CurveTextures[Key] = (Texture, View);
            return View;
        }
    }

    private unsafe (ID3D11ShaderResourceView View, int Size)? CubeTexture(string FilePath)
    {
        if (FilePath.Length == 0)
        {
            return null;
        }

        if (!CubeTextures.TryGetValue(FilePath, out (ID3D11Texture3D Texture, ID3D11ShaderResourceView View, int Size)? Cached))
        {
            Cached = null;
            if (CubeLut.Load(FilePath) is { } Table)
            {
                Half[] Data = new Half[Table.Size * Table.Size * Table.Size * 4];
                for (int Index = 0; Index < Table.Size * Table.Size * Table.Size; Index++)
                {
                    Data[Index * 4] = (Half)Table.Values[Index * 3];
                    Data[Index * 4 + 1] = (Half)Table.Values[Index * 3 + 1];
                    Data[Index * 4 + 2] = (Half)Table.Values[Index * 3 + 2];
                    Data[Index * 4 + 3] = (Half)1;
                }

                fixed (Half* Pixels = Data)
                {
                    ID3D11Texture3D Texture = Gpu.Device.CreateTexture3D(new Texture3DDescription(Format.R16G16B16A16_Float, (uint)Table.Size, (uint)Table.Size, (uint)Table.Size, 1, BindFlags.ShaderResource, ResourceUsage.Immutable),
                        [new SubresourceData(Pixels, (uint)Table.Size * 8, (uint)(Table.Size * Table.Size * 8))]);
                    Cached = (Texture, Gpu.Device.CreateShaderResourceView(Texture), Table.Size);
                }
            }

            CubeTextures[FilePath] = Cached;
        }

        return Cached is { } Found ? (Found.View, Found.Size) : null;
    }

    private ID3D11PixelShader? PluginShader(EffectDefinition? Definition)
    {
        if (Definition?.Shader is not { } Code)
        {
            return null;
        }

        if (!PluginShaders.TryGetValue(Definition.Kind, out ID3D11PixelShader? Shader))
        {
            try
            {
                string Wrapped = ColorFunctions + LookHeader + "\n#line 1 \"" + Definition.Kind + "\"\n" + Code + "\nfloat4 PluginMain(Vertex In) : SV_Target { return Effect(UvOf(In), Here(In)); }\n";
                Shader = Gpu.Device.CreatePixelShader(ShaderCache.Compile(Wrapped, "PluginMain", $"{Definition.Kind}.hlsl", "ps_4_0"));
            }
            catch (Exception Error) when (Error is SharpGen.Runtime.SharpGenException or InvalidOperationException)
            {
                Shader = null;
                ShaderErrors[Definition.Kind] = Error.Message;
            }

            PluginShaders[Definition.Kind] = Shader;
        }

        return Shader;
    }

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> ShaderErrors = new();
}
