using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sequence.App.Models;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Sequence.App.Engine;

internal static class ImageLoader
{
    private static readonly ThreadLocal<DataTemplate> CardTemplate = new(() =>
        (DataTemplate)((ResourceDictionary)Application.LoadComponent(new Uri("/Sequence;component/Themes/TextCard.xaml", UriKind.Relative)))["TextCardTemplate"]);

    public static GpuFrame? Load(string FilePath)
    {
        try
        {
            BitmapFrame Decoded = BitmapFrame.Create(new Uri(FilePath, UriKind.Absolute), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            return Upload(new FormatConvertedBitmap(Decoded, PixelFormats.Pbgra32, null, 0));
        }
        catch (Exception Error) when (Error is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static GpuFrame? Text(TimelineClip Clip)
    {
        ContentPresenter Card = new()
        {
            Content = Opaque(Clip),
            ContentTemplate = Application.Current?.TryFindResource("TextCardTemplate") as DataTemplate ?? CardTemplate.Value
        };
        Card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Card.Arrange(new Rect(Card.DesiredSize));
        Card.UpdateLayout();
        int Width = Math.Max(1, (int)Math.Ceiling(Card.ActualWidth));
        int Height = Math.Max(1, (int)Math.Ceiling(Card.ActualHeight));
        RenderTargetBitmap Bitmap = new(Width, Height, 96, 96, PixelFormats.Pbgra32);
        Bitmap.Render(Card);
        List<Rect> Units = [];
        if (Clip.TextReveal != TextReveal.None && Card.ContentTemplate?.FindName("Words", Card) is Controls.OutlinedText Words)
        {
            GeneralTransform Place = Words.TransformToAncestor(Card);
            Units = Words.Units(Clip.TextRevealUnit).Select(Place.TransformBounds).ToList();
        }

        return Upload(Bitmap, Units);
    }

    public static string TextKey(TimelineClip Clip) => string.Join('|', Clip.Text, Clip.FontFamily, Clip.FontSize, Clip.TextColor, Clip.TextBold, Clip.TextItalic,
        Clip.TextAlignment, Clip.TextBackground, Clip.TextBackgroundColor, Clip.TextBackgroundOpacity, Clip.TextPadding, Clip.TextOutline, Clip.Outline,
        Clip.TextTracking, Clip.TextLineSpacing, Clip.TextKerning, Clip.TextGradient, Clip.TextColor2, Clip.TextGradientAngle, Clip.TextOutlineColor, Clip.TextStroke2, Clip.TextStroke2Color,
        Clip.TextShadow, Clip.TextShadowColor, Clip.TextShadowOpacity, Clip.TextShadowBlur, Clip.TextShadowDistance, Clip.TextShadowAngle, Clip.TextReveal == TextReveal.None ? "" : Clip.TextRevealUnit.ToString());

    private static TimelineClip Opaque(TimelineClip Clip)
    {
        TimelineClip Copy = Clip.Clone();
        Copy.TextOpacity = 1;
        return Copy;
    }

    private static unsafe GpuFrame Upload(BitmapSource Source, IReadOnlyList<Rect>? Units = null)
    {
        int Width = Source.PixelWidth;
        int Height = Source.PixelHeight;
        byte[] Pixels = new byte[Width * Height * 4];
        Source.CopyPixels(Pixels, Width * 4, 0);
        fixed (byte* Data = Pixels)
        {
            ID3D11Texture2D Texture = Gpu.Device.CreateTexture2D(
                new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.ShaderResource, ResourceUsage.Immutable),
                [new SubresourceData(Data, (uint)Width * 4)]);
            return new GpuFrame(Texture, Width, Height, ColorMatrix.Identity) { IsFirst = true, IsLast = true, Units = Units ?? [] };
        }
    }
}
