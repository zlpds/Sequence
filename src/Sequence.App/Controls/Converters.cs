using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Sequence.App.Controls;

public sealed class ScaleConverter : IMultiValueConverter
{
    public object Convert(object[] Values, Type TargetType, object Parameter, CultureInfo Culture)
    {
        if (Values.Any(Value => Value is not (double or int)))
        {
            return 0d;
        }

        double Offset = Values.Length > 2 ? System.Convert.ToDouble(Values[1], Culture) : 0;
        return Math.Max(0, (System.Convert.ToDouble(Values[0], Culture) - Offset) * System.Convert.ToDouble(Values[^1], Culture));
    }

    public object[] ConvertBack(object Value, Type[] TargetTypes, object Parameter, CultureInfo Culture) => throw new NotSupportedException();
}

public sealed class InvertConverter : IValueConverter
{
    public object Convert(object Value, Type TargetType, object Parameter, CultureInfo Culture) => Value switch
    {
        bool Flag => !Flag,
        double Number => 1 - Number,
        _ => Value
    };

    public object ConvertBack(object Value, Type TargetType, object Parameter, CultureInfo Culture) => Convert(Value, TargetType, Parameter, Culture);
}

public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object Value, Type TargetType, object Parameter, CultureInfo Culture) => Value?.ToString() == Parameter?.ToString();

    public object ConvertBack(object Value, Type TargetType, object Parameter, CultureInfo Culture)
    {
        if (Value is not true)
        {
            return Binding.DoNothing;
        }

        return TargetType.IsEnum ? Enum.Parse(TargetType, Parameter.ToString()!) : Parameter;
    }
}

public sealed class EnumLabelConverter : IValueConverter
{
    public object Convert(object Value, Type TargetType, object Parameter, CultureInfo Culture)
    {
        string Name = Value.ToString() ?? "";
        StringBuilder Label = new(Name.Length + 4);
        for (int Index = 0; Index < Name.Length; Index++)
        {
            if (Index > 0 && char.IsUpper(Name[Index]) && char.IsLower(Name[Index - 1]))
            {
                Label.Append(' ');
            }

            Label.Append(Name[Index]);
        }

        return Label.ToString();
    }

    public object ConvertBack(object Value, Type TargetType, object Parameter, CultureInfo Culture) => throw new NotSupportedException();
}

public sealed class UniformThicknessConverter : IValueConverter
{
    public object Convert(object Value, Type TargetType, object Parameter, CultureInfo Culture)
    {
        return Value is double Number ? new Thickness(Number) : new Thickness();
    }

    public object ConvertBack(object Value, Type TargetType, object Parameter, CultureInfo Culture) => throw new NotSupportedException();
}

public sealed class ColorOpacityConverter : IMultiValueConverter
{
    public object Convert(object[] Values, Type TargetType, object Parameter, CultureInfo Culture)
    {
        if (Values.Length < 3 || Values[0] is not string ColorText || Values[1] is not double Opacity || Values[2] is not true)
        {
            return Brushes.Transparent;
        }

        Color Color = (Color)ColorConverter.ConvertFromString(ColorText);
        SolidColorBrush Brush = new(Color) { Opacity = Math.Clamp(Opacity, 0, 1) };
        Brush.Freeze();
        return Brush;
    }

    public object[] ConvertBack(object Value, Type[] TargetTypes, object Parameter, CultureInfo Culture) => throw new NotSupportedException();
}

public sealed class WaveformConverter : IMultiValueConverter
{
    private const int MaximumPoints = 1500;

    public object Convert(object[] Values, Type TargetType, object Parameter, CultureInfo Culture)
    {
        if (Values.Length < 3 || Values[0] is not float[] Peaks || Values[1] is not double InPoint || Values[2] is not double OutPoint)
        {
            return Geometry.Empty;
        }

        int First = Math.Clamp((int)(InPoint * Config.PeaksPerSecond), 0, Peaks.Length);
        int Last = Math.Clamp((int)Math.Ceiling(OutPoint * Config.PeaksPerSecond), First, Peaks.Length);
        int Count = Last - First;
        if (Count < 2)
        {
            return Geometry.Empty;
        }

        int Stride = Math.Max(1, Count / MaximumPoints);
        List<Point> Upper = [];
        for (int Index = First; Index < Last; Index += Stride)
        {
            float Peak = 0;
            for (int Offset = Index; Offset < Math.Min(Last, Index + Stride); Offset++)
            {
                Peak = Math.Max(Peak, Peaks[Offset]);
            }

            Upper.Add(new Point(Index - First, -Math.Max(Peak, 0.01)));
        }

        StreamGeometry Shape = new();
        using (StreamGeometryContext Context = Shape.Open())
        {
            Context.BeginFigure(new Point(0, 0), true, true);
            Context.PolyLineTo(Upper, false, false);
            Context.PolyLineTo(Upper.AsEnumerable().Reverse().Select(Point => new Point(Point.X, -Point.Y)).ToList(), false, false);
            Context.BeginFigure(new Point(0, -1), false, false);
            Context.LineTo(new Point(Count, 1), false, false);
        }

        Shape.Freeze();
        return Shape;
    }

    public object[] ConvertBack(object Value, Type[] TargetTypes, object Parameter, CultureInfo Culture) => throw new NotSupportedException();
}

public sealed class AnchorCanvas : Canvas
{
    protected override Size ArrangeOverride(Size ArrangeSize)
    {
        foreach (UIElement Child in InternalChildren)
        {
            double Left = GetLeft(Child);
            double Top = GetTop(Child);
            Size Desired = Child.DesiredSize;
            Point Corner = new((double.IsNaN(Left) ? 0 : Left) - Desired.Width / 2, (double.IsNaN(Top) ? 0 : Top) - Desired.Height / 2);
            Child.Arrange(new Rect(Corner, Desired));
        }

        return ArrangeSize;
    }
}

public sealed class OutlinedText : FrameworkElement
{
    private const FrameworkPropertyMetadataOptions Layout = FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(OutlinedText), new FrameworkPropertyMetadata("", Layout));
    public static readonly DependencyProperty OutlineProperty = DependencyProperty.Register(nameof(Outline), typeof(double), typeof(OutlinedText), new FrameworkPropertyMetadata(0d, Layout));
    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(OutlinedText), new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, Layout));
    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(OutlinedText), new FrameworkPropertyMetadata(12d, Layout));
    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(OutlinedText), new FrameworkPropertyMetadata(FontWeights.Normal, Layout));
    public static readonly DependencyProperty FontStyleProperty = TextElement.FontStyleProperty.AddOwner(typeof(OutlinedText), new FrameworkPropertyMetadata(FontStyles.Normal, Layout));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(OutlinedText), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TextAlignmentProperty = Block.TextAlignmentProperty.AddOwner(typeof(OutlinedText), new FrameworkPropertyMetadata(TextAlignment.Center, Layout));

    private Geometry? Shape;

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double Outline { get => (double)GetValue(OutlineProperty); set => SetValue(OutlineProperty, value); }
    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public FontStyle FontStyle { get => (FontStyle)GetValue(FontStyleProperty); set => SetValue(FontStyleProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public TextAlignment TextAlignment { get => (TextAlignment)GetValue(TextAlignmentProperty); set => SetValue(TextAlignmentProperty, value); }

    protected override Size MeasureOverride(Size Available)
    {
        Typeface Face = new(FontFamily, FontStyle, FontWeight, FontStretches.Normal);
        FormattedText Formatted = new(Text ?? "", CultureInfo.CurrentUICulture, FlowDirection, Face, FontSize, Foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        Formatted.MaxTextWidth = Math.Ceiling(Formatted.WidthIncludingTrailingWhitespace) + 1;
        Formatted.TextAlignment = TextAlignment;
        Shape = Formatted.BuildGeometry(new Point(Outline, Outline));
        return new Size(Formatted.MaxTextWidth + Outline * 2, Formatted.Height + Outline * 2);
    }

    protected override void OnRender(DrawingContext Context)
    {
        Context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Shape is null)
        {
            return;
        }

        if (Outline > 0)
        {
            Context.DrawGeometry(null, new Pen(Brushes.Black, Outline * 2) { LineJoin = PenLineJoin.Round }, Shape);
        }

        Context.DrawGeometry(Foreground, null, Shape);
    }
}

public sealed class ThumbnailConverter : IValueConverter
{
    public object? Convert(object Value, Type TargetType, object Parameter, CultureInfo Culture)
    {
        if (Value is not string FilePath || !File.Exists(FilePath))
        {
            return null;
        }

        try
        {
            BitmapImage Image = new();
            Image.BeginInit();
            Image.UriSource = new Uri(FilePath, UriKind.Absolute);
            Image.DecodePixelWidth = 480;
            Image.CacheOption = BitmapCacheOption.OnLoad;
            Image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            Image.EndInit();
            Image.Freeze();
            return Image;
        }
        catch (Exception Exception) when (Exception is IOException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public object ConvertBack(object Value, Type TargetType, object Parameter, CultureInfo Culture) => throw new NotSupportedException();
}

public sealed class PropertyLabelConverter : IValueConverter
{
    public object Convert(object Value, Type TargetType, object Parameter, CultureInfo Culture)
    {
        string Property = Value as string ?? "";
        if (!Models.TimelineClip.IsScoped(Property))
        {
            return Property;
        }

        string[] Parts = Property.Split(':');
        Models.TimelineClip? Clip = (Application.Current?.MainWindow?.DataContext as ViewModels.MainViewModel)?.SelectedClip;
        string Owner = Parts[0] == "fx"
            ? Clip?.Effects.FirstOrDefault(Effect => Effect.Id.ToString("N") == Parts[1])?.Definition?.Name ?? "Effect"
            : Clip?.Masks.FirstOrDefault(Mask => Mask.Id.ToString("N") == Parts[1])?.Name ?? "Mask";
        return $"{Owner} {Parts[2]}";
    }

    public object ConvertBack(object Value, Type TargetType, object Parameter, CultureInfo Culture) => Binding.DoNothing;
}
