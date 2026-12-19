using System.Numerics;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Rect = System.Windows.Rect;

namespace Sequence.App.Engine;

internal sealed partial class Compositor
{
    private const string FlowSource = """
        cbuffer Effect : register(b1)
        {
            float4 Info;
            float4 V[8];
        };

        Texture2D First : register(t0);
        Texture2D Second : register(t1);
        Texture2D Motion : register(t2);
        SamplerState Linear : register(s0);

        struct Vertex
        {
            float4 Position : SV_Position;
            float2 Uv : TEXCOORD0;
        };

        float P(int Index) { return V[Index >> 2][Index & 3]; }
        float2 UvOf(Vertex In) { return In.Position.xy / Info.xy; }

        float Luma(Vertex In) : SV_Target
        {
            return dot(First.SampleLevel(Linear, UvOf(In), 0).rgb, float3(0.2126, 0.7152, 0.0722));
        }

        float Down(Vertex In) : SV_Target
        {
            return First.SampleLevel(Linear, UvOf(In), 0).r;
        }

        float4 Gradient(Vertex In) : SV_Target
        {
            float2 Uv = UvOf(In);
            float2 Pixel = 1 / Info.xy;
            float Dx = First.SampleLevel(Linear, Uv + float2(Pixel.x, 0), 0).r - First.SampleLevel(Linear, Uv - float2(Pixel.x, 0), 0).r;
            float Dy = First.SampleLevel(Linear, Uv + float2(0, Pixel.y), 0).r - First.SampleLevel(Linear, Uv - float2(0, Pixel.y), 0).r;
            return float4(First.SampleLevel(Linear, Uv, 0).r, Dx * 0.5, Dy * 0.5, 0);
        }

        float2 Track(Vertex In) : SV_Target
        {
            float2 Pixel = 1 / Info.xy;
            float2 Uv = UvOf(In);
            float2 Flow = P(0) > 0.5 ? Motion.SampleLevel(Linear, Uv, 0).xy * 2 : 0;
            [loop] for (int Step = 0; Step < (int)P(1); Step++)
            {
                float Gxx = 1e-5, Gxy = 0, Gyy = 1e-5, Bx = 0, By = 0;
                [unroll] for (int Y = -2; Y <= 2; Y++)
                {
                    [unroll] for (int X = -2; X <= 2; X++)
                    {
                        float2 At = Uv + float2(X, Y) * Pixel;
                        float4 Here = First.SampleLevel(Linear, At, 0);
                        float It = Second.SampleLevel(Linear, At + Flow * Pixel, 0).r - Here.x;
                        float Weight = exp(-(X * X + Y * Y) / 6.0);
                        Gxx += Weight * Here.y * Here.y;
                        Gxy += Weight * Here.y * Here.z;
                        Gyy += Weight * Here.z * Here.z;
                        Bx += Weight * Here.y * It;
                        By += Weight * Here.z * It;
                    }
                }

                float Det = Gxx * Gyy - Gxy * Gxy;
                if (Det < 1e-8) break;
                Flow -= clamp(float2(Gyy * Bx - Gxy * By, Gxx * By - Gxy * Bx) / Det, -2, 2);
            }

            return Flow;
        }

        float2 Smooth(Vertex In) : SV_Target
        {
            float2 Pixel = 1 / Info.xy;
            float2 Uv = UvOf(In);
            float Centre = First.SampleLevel(Linear, Uv, 0).x;
            float2 Sum = 0;
            float Weights = 0;
            [unroll] for (int Y = -2; Y <= 2; Y++)
            {
                [unroll] for (int X = -2; X <= 2; X++)
                {
                    float2 At = Uv + float2(X, Y) * Pixel;
                    float Difference = First.SampleLevel(Linear, At, 0).x - Centre;
                    float Weight = exp(-(X * X + Y * Y) / 4.0 - Difference * Difference * 300);
                    Sum += Motion.SampleLevel(Linear, At, 0).xy * Weight;
                    Weights += Weight;
                }
            }

            return Sum / Weights;
        }

        float4 Warp(Vertex In) : SV_Target
        {
            float2 Uv = UvOf(In);
            float T = P(0);
            float2 Flow = Motion.SampleLevel(Linear, Uv, 0).xy / float2(P(1), P(2));
            float4 From = First.SampleLevel(Linear, Uv - T * Flow, 0);
            float4 To = Second.SampleLevel(Linear, Uv + (1 - T) * Flow, 0);
            float4 Plain = lerp(First.SampleLevel(Linear, Uv, 0), Second.SampleLevel(Linear, Uv, 0), T);
            return lerp(lerp(From, To, T), Plain, smoothstep(0.12, 0.35, length(From.rgb - To.rgb)));
        }
        """;

    private sealed class FlowSet : IDisposable
    {
        public required Surface From { get; init; }
        public required Surface To { get; init; }
        public required Surface Warped { get; init; }
        public required List<(Surface Gradient, Surface Later, Surface Track, Surface Smooth, int Width, int Height)> Levels { get; init; }

        public void Dispose()
        {
            From.Dispose();
            To.Dispose();
            Warped.Dispose();
            foreach ((Surface Gradient, Surface Later, Surface Track, Surface Smooth, _, _) in Levels)
            {
                Gradient.Dispose();
                Later.Dispose();
                Track.Dispose();
                Smooth.Dispose();
            }
        }
    }

    private readonly Dictionary<string, ID3D11PixelShader> FlowShaders = [];
    private FlowSet? Flows;
    private (int Width, int Height) FlowSize;

    private static Surface MakeSurface(Format Kind, int Width, int Height)
    {
        ID3D11Texture2D Texture = Gpu.Device.CreateTexture2D(new Texture2DDescription(Kind, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        return new Surface(Texture, Gpu.Device.CreateRenderTargetView(Texture), Gpu.Device.CreateShaderResourceView(Texture));
    }

    private FlowSet EnsureFlow(int Width, int Height)
    {
        if (Flows is not null && FlowSize == (Width, Height))
        {
            return Flows;
        }

        if (FlowShaders.Count == 0)
        {
            foreach (string Entry in new[] { "Luma", "Down", "Gradient", "Track", "Smooth", "Warp" })
            {
                FlowShaders[Entry] = Gpu.Device.CreatePixelShader(ShaderCache.Compile(FlowSource, Entry, "Flow.hlsl", "ps_4_0"));
            }
        }

        Flows?.Dispose();
        List<(Surface, Surface, Surface, Surface, int, int)> Levels = [];
        int LevelWidth = Math.Max(8, Width / Config.FlowDownscale);
        int LevelHeight = Math.Max(8, Height / Config.FlowDownscale);
        for (int Level = 0; Level < Config.FlowLevels && LevelWidth >= 8 && LevelHeight >= 8; Level++)
        {
            Levels.Add((MakeSurface(Format.R16G16B16A16_Float, LevelWidth, LevelHeight), MakeSurface(Format.R16_Float, LevelWidth, LevelHeight),
                MakeSurface(Format.R16G16_Float, LevelWidth, LevelHeight), MakeSurface(Format.R16G16_Float, LevelWidth, LevelHeight), LevelWidth, LevelHeight));
            (LevelWidth, LevelHeight) = (LevelWidth / 2, LevelHeight / 2);
        }

        Flows = new FlowSet
        {
            From = MakeSurface(SurfaceFormat, Width, Height),
            To = MakeSurface(SurfaceFormat, Width, Height),
            Warped = MakeSurface(SurfaceFormat, Width, Height),
            Levels = Levels
        };
        FlowSize = (Width, Height);
        return Flows;
    }

    private void ReleaseFlow()
    {
        Flows?.Dispose();
        Flows = null;
        foreach (ID3D11PixelShader Shader in FlowShaders.Values)
        {
            Shader.Dispose();
        }

        FlowShaders.Clear();
    }

    private unsafe void FlowPass(string Shader, Surface To, int Width, int Height, ReadOnlySpan<float> Values, ID3D11ShaderResourceView? First, ID3D11ShaderResourceView? Second = null, ID3D11ShaderResourceView? Motion = null)
    {
        ID3D11DeviceContext Context = Gpu.Context;
        Context.PSSetShaderResources(0, [null!, null!, null!]);
        Context.OMSetRenderTargets(To.Target);
        Context.RSSetViewport(new Viewport(0, 0, Width, Height));
        Context.OMSetBlendState(Opaque);
        Context.PSSetShader(FlowShaders[Shader]);
        Parameters Full = new()
        {
            Destination = new Vector4(-1, 1, 1, -1),
            UvTop = new Vector4(0, 0, 1, 0),
            UvBottom = new Vector4(0, 1, 1, 1),
            Turn = Vector4.UnitX,
            Size = new Vector4(Width, Height, 0, 0)
        };
        Context.UpdateSubresource(in Full, Constants);
        EffectValues Effect = new() { Info = new Vector4(Width, Height, 0, 1) };
        for (int Index = 0; Index < Values.Length; Index++)
        {
            Effect.Values[Index] = Values[Index];
        }

        Context.UpdateSubresource(in Effect, EffectConstants);
        Context.PSSetConstantBuffer(1, EffectConstants);
        Context.PSSetShaderResources(0, [First!, Second!, Motion!]);
        Context.Draw(4, 0);
        Context.PSSetShaderResources(0, [null!, null!, null!]);
    }

    private void DrawFlow(GpuFrame Frame, GpuFrame Next, double Weight, Rect Destination, double Alpha, ID3D11RenderTargetView Target, double Degrees, System.Windows.Point? Pivot)
    {
        bool Sideways = Frame.Rotation is 90 or 270;
        double Wide = Sideways ? Frame.Height : Frame.Width;
        double Tall = Sideways ? Frame.Width : Frame.Height;
        int Width = (int)Math.Clamp(Math.Round(Destination.Width), 64, Math.Max(64, Wide));
        int Height = Math.Max(16, (int)Math.Round(Width * Tall / Wide));
        FlowSet Set = EnsureFlow(Width, Height);
        ID3D11DeviceContext Context = Gpu.Context;
        Context.OMSetRenderTargets(Set.From.Target);
        Draw(Picture.Of(Frame), new Rect(0, 0, Width, Height), 1, 0, Width, Height, Opaque);
        Context.OMSetRenderTargets(Set.To.Target);
        Draw(Picture.Of(Next), new Rect(0, 0, Width, Height), 1, 0, Width, Height, Opaque);
        Context.OMSetRenderTargets((ID3D11RenderTargetView)null!);

        List<(Surface Gradient, Surface Later, Surface Track, Surface Smooth, int Width, int Height)> Levels = Set.Levels;
        for (int Level = 0; Level < Levels.Count; Level++)
        {
            (Surface Gradient, Surface Luma, _, Surface Spare, int LevelWidth, int LevelHeight) = Levels[Level];
            FlowPass(Level == 0 ? "Luma" : "Down", Spare, LevelWidth, LevelHeight, [], Level == 0 ? Set.From.View : Levels[Level - 1].Smooth.View);
            FlowPass(Level == 0 ? "Luma" : "Down", Luma, LevelWidth, LevelHeight, [], Level == 0 ? Set.To.View : Levels[Level - 1].Later.View);
        }

        for (int Level = 0; Level < Levels.Count; Level++)
        {
            FlowPass("Gradient", Levels[Level].Gradient, Levels[Level].Width, Levels[Level].Height, [], Levels[Level].Smooth.View);
        }

        for (int Level = Levels.Count - 1; Level >= 0; Level--)
        {
            (Surface Gradient, Surface Luma, Surface Track, Surface Smooth, int LevelWidth, int LevelHeight) = Levels[Level];
            ID3D11ShaderResourceView? Coarser = Level + 1 < Levels.Count ? Levels[Level + 1].Smooth.View : null;
            FlowPass("Track", Track, LevelWidth, LevelHeight, [Coarser is null ? 0 : 1, Config.FlowIterations], Gradient.View, Luma.View, Coarser);
            FlowPass("Smooth", Smooth, LevelWidth, LevelHeight, [], Gradient.View, null, Track.View);
        }

        FlowPass("Warp", Set.Warped, Width, Height, [(float)Weight, Levels[0].Width, Levels[0].Height], Set.From.View, Set.To.View, Levels[0].Smooth.View);
        Prepare();
        Context.OMSetRenderTargets(Target);
        Draw(new Picture(Set.Warped.View, null, ColorMatrix.Identity, 1, 1, 0), Destination, Alpha, 0, Canvas.Width, Canvas.Height, Blend, Degrees, Pivot);
    }
}
