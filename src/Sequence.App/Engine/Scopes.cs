using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Sequence.App.Engine;

public enum ScopeKind
{
    Waveform,
    Parade,
    Vectorscope,
    Histogram
}

internal sealed class Scopes : IDisposable
{
    public const int SamplesAcross = 320;
    public const int SamplesDown = 180;

    [StructLayout(LayoutKind.Sequential)]
    private struct Settings
    {
        public Vector4 Source;
        public Vector4 Target;
        public Vector4 Mode;
    }

    private const string Code = """
        cbuffer Settings : register(b0)
        {
            float4 Source;
            float4 Target;
            float4 Mode;
        };

        Texture2D Frame : register(t0);
        Texture2D Density : register(t1);

        struct Dot
        {
            float4 Position : SV_Position;
            float4 Color : COLOR0;
        };

        float Luma(float3 Color) { return dot(Color, float3(0.2126, 0.7152, 0.0722)); }

        Dot Scatter(uint Id : SV_VertexID)
        {
            int Kind = (int)Mode.x;
            uint Channel = Kind == 1 || Kind == 3 ? Id % 3 : 0;
            uint Sample = Kind == 1 || Kind == 3 ? Id / 3 : Id;
            uint Column = Sample % (uint)Source.z;
            uint Row = Sample / (uint)Source.z;
            int2 Pixel = int2((Column + 0.5) * Source.x / Source.z, (Row + 0.5) * Source.y / Source.w);
            float4 Picture = Frame.Load(int3(Pixel, 0));
            float3 Color = Picture.a > 0 ? saturate(Picture.rgb / max(Picture.a, 1e-4)) : 0;
            float Across = Column / Source.z;
            float2 Where;
            float3 Tint = 1;
            if (Kind == 0)
            {
                Where = float2(Across, Luma(Color));
            }
            else if (Kind == 1)
            {
                Where = float2((Channel + Across) / 3, Color[Channel]);
                Tint = Channel == 0 ? float3(1, 0.25, 0.25) : Channel == 1 ? float3(0.25, 1, 0.25) : float3(0.3, 0.45, 1);
            }
            else if (Kind == 2)
            {
                float Y = Luma(Color);
                float U = (Color.b - Y) / 1.8556;
                float V = (Color.r - Y) / 1.5748;
                Where = float2(0.5 + U * 0.9, 0.5 + V * 0.9);
                Tint = lerp(float3(1, 1, 1), Color, 0.6);
            }
            else
            {
                Where = float2(Color[Channel], 0.5);
                Tint = Channel == 0 ? float3(1, 0, 0) : Channel == 1 ? float3(0, 1, 0) : float3(0, 0, 1);
            }

            Dot Out;
            Out.Position = float4(Where.x * 2 - 1, Where.y * 2 - 1, 0, 1);
            Out.Color = float4(Tint, 1);
            return Out;
        }

        float4 Splat(Dot In) : SV_Target { return In.Color; }

        float4 Place(uint Id : SV_VertexID) : SV_Position
        {
            float2 Corner = float2(Id & 1, Id >> 1);
            return float4(Corner.x * 2 - 1, 1 - Corner.y * 2, 0, 1);
        }

        float4 Show(float4 Position : SV_Position) : SV_Target
        {
            int Kind = (int)Mode.x;
            float2 Uv = Position.xy / Target.xy;
            float3 Grid = 0;
            float Line = 1.5 / Target.y;
            if (Kind == 2)
            {
                float2 Middle = Uv - 0.5;
                float Radius = length(Middle * float2(Target.x / Target.y, 1));
                Grid += (abs(Radius - 0.45) < Line ? 0.25 : 0) + (abs(Middle.x) < Line * 0.5 || abs(Middle.y) < Line * 0.5 ? 0.12 : 0);
            }
            else if (Kind != 3)
            {
                float Level = 1 - Uv.y;
                Grid += frac(Level * 4 + Line * 2) < Line * 4 ? 0.18 : 0;
                if (Kind == 1) Grid += abs(frac(Uv.x * 3 + 0.5) - 0.5) < Line ? 0.18 : 0;
            }

            if (Kind == 3)
            {
                float3 Count = Density.Load(int3(Uv.x * Target.z, 0, 0)).rgb;
                float3 Height = log2(1 + Count) / log2(1 + Mode.y / 32);
                float3 Fill = step(1 - Uv.y, Height);
                return float4(saturate(Fill * 0.8 + Grid), 1);
            }

            float2 At = Uv * Target.zw;
            float3 Glow = Density.Load(int3(At, 0)).rgb;
            float3 Shade = 1 - exp(-Glow * Mode.z);
            return float4(saturate(Shade + Grid * 0.6), 1);
        }
        """;

    private readonly ID3D11VertexShader ScatterShader;
    private readonly ID3D11PixelShader SplatShader;
    private readonly ID3D11VertexShader PlaceShader;
    private readonly ID3D11PixelShader ShowShader;
    private readonly ID3D11Buffer Constants;
    private readonly ID3D11BlendState Additive;
    private readonly ID3D11BlendState Opaque;
    private ID3D11Texture2D? Accumulation;
    private ID3D11RenderTargetView? AccumulationTarget;
    private ID3D11ShaderResourceView? AccumulationView;
    private (int Width, int Height) AccumulationSize;

    public Scopes()
    {
        ID3D11Device Device = Gpu.Device;
        ScatterShader = Device.CreateVertexShader(Compiler.Compile(Code, "Scatter", "Scopes.hlsl", "vs_4_0").ToArray());
        SplatShader = Device.CreatePixelShader(Compiler.Compile(Code, "Splat", "Scopes.hlsl", "ps_4_0").ToArray());
        PlaceShader = Device.CreateVertexShader(Compiler.Compile(Code, "Place", "Scopes.hlsl", "vs_4_0").ToArray());
        ShowShader = Device.CreatePixelShader(Compiler.Compile(Code, "Show", "Scopes.hlsl", "ps_4_0").ToArray());
        Constants = Device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<Settings>(), BindFlags.ConstantBuffer, ResourceUsage.Default));
        Additive = Device.CreateBlendState(new BlendDescription(Blend.One, Blend.One));
        Opaque = Device.CreateBlendState(BlendDescription.Opaque);
        Gpu.Confirm();
    }

    public void Draw(ID3D11ShaderResourceView Source, int SourceWidth, int SourceHeight, ID3D11RenderTargetView Target, int Width, int Height, ScopeKind Kind)
    {
        lock (Gpu.Gate)
        {
            ID3D11DeviceContext Context = Gpu.Context;
            (int AccumulateWidth, int AccumulateHeight) = Kind == ScopeKind.Histogram ? (256, 1) : (Width, Height);
            Ensure(AccumulateWidth, AccumulateHeight);
            int Points = SamplesAcross * SamplesDown * (Kind is ScopeKind.Parade or ScopeKind.Histogram ? 3 : 1);
            Settings Values = new()
            {
                Source = new Vector4(SourceWidth, SourceHeight, SamplesAcross, SamplesDown),
                Target = new Vector4(Width, Height, AccumulateWidth, AccumulateHeight),
                Mode = new Vector4((float)Kind, SamplesAcross * SamplesDown, Kind == ScopeKind.Vectorscope ? 0.9f : 1.6f, 0)
            };
            Context.UpdateSubresource(in Values, Constants);
            Context.ClearRenderTargetView(AccumulationTarget!, new Color4(0, 0, 0, 0));
            Context.IASetPrimitiveTopology(PrimitiveTopology.PointList);
            Context.VSSetShader(ScatterShader);
            Context.VSSetConstantBuffer(0, Constants);
            Context.VSSetShaderResources(0, [Source]);
            Context.PSSetShader(SplatShader);
            Context.OMSetBlendState(Additive);
            Context.OMSetRenderTargets(AccumulationTarget!);
            Context.RSSetViewport(new Viewport(0, 0, AccumulateWidth, AccumulateHeight));
            Context.Draw((uint)Points, 0);
            Context.VSSetShaderResources(0, [null!]);

            Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            Context.VSSetShader(PlaceShader);
            Context.PSSetShader(ShowShader);
            Context.PSSetConstantBuffer(0, Constants);
            Context.OMSetBlendState(Opaque);
            Context.OMSetRenderTargets(Target);
            Context.RSSetViewport(new Viewport(0, 0, Width, Height));
            Context.PSSetShaderResources(0, [null!, AccumulationView!]);
            Context.Draw(4, 0);
            Context.PSSetShaderResources(0, [null!, null!]);
            Context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        }
    }

    private void Ensure(int Width, int Height)
    {
        if (AccumulationSize == (Width, Height) && Accumulation is not null)
        {
            return;
        }

        Release();
        Format Layout = Gpu.Device.CheckFormatSupport(Format.R32G32B32A32_Float).HasFlag(FormatSupport.Blendable) ? Format.R32G32B32A32_Float : Format.R16G16B16A16_Float;
        Accumulation = Gpu.Device.CreateTexture2D(new Texture2DDescription(Layout, (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        AccumulationTarget = Gpu.Device.CreateRenderTargetView(Accumulation);
        AccumulationView = Gpu.Device.CreateShaderResourceView(Accumulation);
        AccumulationSize = (Width, Height);
    }

    private void Release()
    {
        AccumulationView?.Dispose();
        AccumulationTarget?.Dispose();
        Accumulation?.Dispose();
        (AccumulationView, AccumulationTarget, Accumulation) = (null, null, null);
    }

    public void Dispose()
    {
        lock (Gpu.Gate)
        {
            Release();
            ScatterShader.Dispose();
            SplatShader.Dispose();
            PlaceShader.Dispose();
            ShowShader.Dispose();
            Constants.Dispose();
            Additive.Dispose();
            Opaque.Dispose();
        }
    }
}
