using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sequence.App.Models;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Sequence.App.Engine;

internal static class ImageLoader
{
    private static readonly ThreadLocal<DataTemplate> CardTemplate = new(() =>
        (DataTemplate)((ResourceDictionary)Application.LoadComponent(new Uri("/Sequence;component/Themes/TextCard.xaml", UriKind.Relative)))["TextCardTemplate"]);

    private static readonly Lazy<Dispatcher> TextThread = new(() =>
    {
        TaskCompletionSource<Dispatcher> Ready = new();
        Thread Worker = new(() =>
        {
            Ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        { IsBackground = true, Name = "Text renderer" };
        Worker.SetApartmentState(ApartmentState.STA);
        Worker.Start();
        return Ready.Task.Result;
    });

    public static Task<T> OnTextThread<T>(Func<T> Work) => TextThread.Value.InvokeAsync(Work).Task;

    public static Task<GpuFrame?> TextAsync(TimelineClip Clip)
    {
        TimelineClip Snapshot = Clip.Clone();
        return OnTextThread(() => Text(Snapshot));
    }

    public static GpuFrame? Load(string FilePath, int Limit = 0)
    {
        try
        {
            Uri Source = new(FilePath, UriKind.Absolute);
            int Wide;
            int Tall;
            using (FileStream Header = File.OpenRead(FilePath))
            {
                BitmapFrame Probe = BitmapDecoder.Create(Header, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                (Wide, Tall) = (Probe.PixelWidth, Probe.PixelHeight);
            }

            BitmapSource Decoded;
            if (Limit > 0 && Math.Max(Wide, Tall) > Limit)
            {
                BitmapImage Scaled = new();
                Scaled.BeginInit();
                Scaled.UriSource = Source;
                Scaled.CacheOption = BitmapCacheOption.OnLoad;
                Scaled.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (Wide >= Tall)
                {
                    Scaled.DecodePixelWidth = Limit;
                }
                else
                {
                    Scaled.DecodePixelHeight = Limit;
                }

                Scaled.EndInit();
                Decoded = Scaled;
            }
            else
            {
                Decoded = BitmapFrame.Create(Source, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            }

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
            ContentTemplate = Application.Current?.Dispatcher.CheckAccess() == true && Application.Current.TryFindResource("TextCardTemplate") is DataTemplate Shared ? Shared : CardTemplate.Value
        };
        Card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Card.Arrange(new Rect(Card.DesiredSize));
        Card.UpdateLayout();
        int Width = Math.Max(1, (int)Math.Ceiling(Card.ActualWidth));
        int Height = Math.Max(1, (int)Math.Ceiling(Card.ActualHeight));
        RenderTargetBitmap Bitmap = new(Width, Height, 96, 96, PixelFormats.Pbgra32);
        Bitmap.Render(Card);
        List<Rect> Units = [];
        List<Rect> Spoken = [];
        if (Card.ContentTemplate?.FindName("Words", Card) is Controls.OutlinedText Words)
        {
            GeneralTransform Place = Words.TransformToAncestor(Card);
            Units = Clip.HasTextMotion ? Words.Units(Clip.TextRevealUnit).Select(Place.TransformBounds).ToList() : [];
            Spoken = Clip.TextKaraoke ? Words.Units(TextUnit.Word).Select(Place.TransformBounds).ToList() : [];
        }

        GpuFrame? Lit = null;
        if (Spoken.Count > 0)
        {
            TimelineClip Highlight = Opaque(Clip);
            (Highlight.TextColor, Highlight.TextGradient, Highlight.TextBackgroundOpacity, Highlight.TextKaraoke) = (Clip.TextHighlightColor, false, 0, false);
            Lit = Upload(Render(Highlight, Width, Height));
        }

        return Upload(Bitmap, Units, Spoken, Lit);
    }

    private static RenderTargetBitmap Render(TimelineClip Clip, int Width, int Height)
    {
        ContentPresenter Card = new()
        {
            Content = Clip,
            ContentTemplate = Application.Current?.Dispatcher.CheckAccess() == true && Application.Current.TryFindResource("TextCardTemplate") is DataTemplate Shared ? Shared : CardTemplate.Value
        };
        Card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Card.Arrange(new Rect(0, 0, Width, Height));
        Card.UpdateLayout();
        RenderTargetBitmap Bitmap = new(Width, Height, 96, 96, PixelFormats.Pbgra32);
        Bitmap.Render(Card);
        return Bitmap;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TimelineClip, Tuple<int, string>> Keys = [];

    public static string TextKey(TimelineClip Clip)
    {
        if (Keys.TryGetValue(Clip, out Tuple<int, string>? Known) && Known.Item1 == Clip.Revision)
        {
            return Known.Item2;
        }

        string Key = BuildKey(Clip);
        Keys.AddOrUpdate(Clip, Tuple.Create(Clip.Revision, Key));
        return Key;
    }

    private static string BuildKey(TimelineClip Clip) => string.Join('|', Clip.Text, Clip.FontFamily, Clip.FontSize, Clip.TextColor, Clip.TextBold, Clip.TextItalic,
        Clip.TextAlignment, Clip.TextBackground, Clip.TextBackgroundColor, Clip.TextBackgroundOpacity, Clip.TextPadding, Clip.TextOutline, Clip.Outline,
        Clip.TextTracking, Clip.TextLineSpacing, Clip.TextKerning, Clip.TextGradient, Clip.TextColor2, Clip.TextGradientAngle, Clip.TextOutlineColor, Clip.TextStroke2, Clip.TextStroke2Color,
        Clip.TextShadow, Clip.TextShadowColor, Clip.TextShadowOpacity, Clip.TextShadowBlur, Clip.TextShadowDistance, Clip.TextShadowAngle, Clip.HasTextMotion ? Clip.TextRevealUnit.ToString() : "", Clip.TextKaraoke ? Clip.TextHighlightColor : "");

    private static TimelineClip Opaque(TimelineClip Clip)
    {
        TimelineClip Copy = Clip.Clone();
        Copy.TextOpacity = 1;
        return Copy;
    }

    private static unsafe GpuFrame Upload(BitmapSource Source, IReadOnlyList<Rect>? Units = null, IReadOnlyList<Rect>? Words = null, GpuFrame? Spotlight = null)
    {
        int Width = Source.PixelWidth;
        int Height = Source.PixelHeight;
        nuint Size = (nuint)Width * (nuint)Height * 4;
        void* Pixels = System.Runtime.InteropServices.NativeMemory.Alloc(Size);
        try
        {
            Source.CopyPixels(Int32Rect.Empty, (nint)Pixels, (int)Size, Width * 4);
            ID3D11Texture2D Texture = Gpu.Device.CreateTexture2D(
                new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)Width, (uint)Height, 1, 1, BindFlags.ShaderResource, ResourceUsage.Immutable),
                [new SubresourceData(Pixels, (uint)Width * 4)]);
            return new GpuFrame(Texture, Width, Height, ColorMatrix.Identity) { IsFirst = true, IsLast = true, Units = Units ?? [], Words = Words ?? [], Spotlight = Spotlight };
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.Free(Pixels);
        }
    }
}
