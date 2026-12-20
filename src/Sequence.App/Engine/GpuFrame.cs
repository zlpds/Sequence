using System.Numerics;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Sequence.App.Engine;

internal sealed class GpuFrame : IDisposable
{
    public GpuFrame(ID3D11Texture2D Texture, int Width, int Height, ColorMatrix Matrix)
    {
        this.Texture = Texture;
        this.Width = Width;
        this.Height = Height;
        this.Matrix = Matrix;
        Texture2DDescription Description = Texture.Description;
        TextureWidth = (int)Description.Width;
        TextureHeight = (int)Description.Height;
        (Format Luma, Format Chroma, int BytesPerPixel) = Description.Format switch
        {
            Format.NV12 => (Format.R8_UNorm, Format.R8G8_UNorm, 1),
            Format.P010 => (Format.R16_UNorm, Format.R16G16_UNorm, 2),
            _ => (Description.Format, Format.Unknown, 4)
        };
        IsYuv = Chroma != Format.Unknown;
        Plane0 = Gpu.Device.CreateShaderResourceView(Texture, new ShaderResourceViewDescription(Texture, Vortice.Direct3D.ShaderResourceViewDimension.Texture2D, Luma));
        Plane1 = IsYuv ? Gpu.Device.CreateShaderResourceView(Texture, new ShaderResourceViewDescription(Texture, Vortice.Direct3D.ShaderResourceViewDimension.Texture2D, Chroma)) : null;
        Bytes = (long)TextureWidth * TextureHeight * BytesPerPixel * (IsYuv ? 3 : 2) / 2;
    }

    public ID3D11Texture2D Texture { get; }
    public ID3D11ShaderResourceView Plane0 { get; }
    public ID3D11ShaderResourceView? Plane1 { get; }
    public int Width { get; }
    public int Height { get; }
    public int TextureWidth { get; }
    public int TextureHeight { get; }
    public bool IsYuv { get; }
    public ColorMatrix Matrix { get; }
    public long Bytes { get; }
    public double Time { get; init; }
    public double Duration { get; init; }
    public int Rotation { get; init; }
    public bool IsFirst { get; init; }
    public IReadOnlyList<System.Windows.Rect> Units { get; init; } = [];
    public IReadOnlyList<System.Windows.Rect> Words { get; init; } = [];
    public GpuFrame? Spotlight { get; init; }
    public int Transfer { get; init; }
    public bool Wide { get; init; }
    public bool IsLast { get; set; }
    public long LastUsed { get; set; }

    public bool Covers(double Seconds) => (IsFirst || Seconds >= Time - Tolerance) && (IsLast || Seconds < Time + Duration - Tolerance);

    public void Dispose()
    {
        Spotlight?.Dispose();
        Plane1?.Dispose();
        Plane0.Dispose();
        Texture.Dispose();
    }

    public const double Tolerance = 0.0005;
}

internal readonly record struct ColorMatrix(Vector4 Red, Vector4 Green, Vector4 Blue)
{
    public static readonly ColorMatrix Identity = new(Vector4.UnitX, Vector4.UnitY, Vector4.UnitZ);

    public static ColorMatrix Yuv(double Kr, double Kb, bool FullRange, int Bits)
    {
        double Scale = Bits > 8 ? 65535.0 / ((1 << Bits) - 1) / 64 : 1;
        double Max = Bits > 8 ? 1023 : 255;
        double LumaGain = FullRange ? 1 : Max / (219 * Max / 255);
        double LumaOffset = FullRange ? 0 : 16 / 255.0;
        double ChromaGain = FullRange ? 1 : Max / (224 * Max / 255);
        double Kg = 1 - Kr - Kb;
        double RedV = 2 * (1 - Kr);
        double BlueU = 2 * (1 - Kb);
        double GreenU = -BlueU * Kb / Kg;
        double GreenV = -RedV * Kr / Kg;
        double Y = LumaGain * Scale;
        double C = ChromaGain * Scale;
        double Offset = -LumaOffset * LumaGain;
        double Half = 0.5 * ChromaGain;
        Vector4 Row(double U, double V) => new((float)Y, (float)(U * C), (float)(V * C), (float)(Offset - (U + V) * Half));
        return new ColorMatrix(Row(0, RedV), Row(GreenU, GreenV), Row(BlueU, 0));
    }
}
