using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using Sequence.App.Models;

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

public sealed class LabelBrushConverter : IValueConverter
{
    private static readonly Dictionary<string, Brush> Brushes = Config.LabelColors.ToDictionary(Item => Item.Name, Item =>
    {
        SolidColorBrush Paint = new((Color)ColorConverter.ConvertFromString(Item.Color));
        Paint.Freeze();
        return (Brush)Paint;
    });

    public object Convert(object Value, Type TargetType, object Parameter, CultureInfo Culture) => Of(Value as string ?? "");

    public static Brush Of(string Label) => Brushes.TryGetValue(Label, out Brush? Paint) ? Paint : System.Windows.Media.Brushes.Transparent;

    public object ConvertBack(object Value, Type TargetType, object Parameter, CultureInfo Culture) => Binding.DoNothing;
}

public sealed class EnumLabelConverter : IValueConverter
{
    public object Convert(object Value, Type TargetType, object Parameter, CultureInfo Culture) => Words(Value);

    public static string Words(object Value)
    {
        string Name = Value.ToString() ?? "";
        StringBuilder Label = new(Name.Length + 4);
        for (int Index = 0; Index < Name.Length; Index++)
        {
            if (Index > 0 && char.IsUpper(Name[Index]) && char.IsLower(Name[Index - 1]))
            {
                Label.Append(' ').Append(char.ToLowerInvariant(Name[Index]));
                continue;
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
    public static readonly DependencyProperty TrackingProperty = DependencyProperty.Register(nameof(Tracking), typeof(double), typeof(OutlinedText), new FrameworkPropertyMetadata(0d, Layout));
    public static readonly DependencyProperty LineSpacingProperty = DependencyProperty.Register(nameof(LineSpacing), typeof(double), typeof(OutlinedText), new FrameworkPropertyMetadata(1d, Layout));
    public static readonly DependencyProperty KerningProperty = DependencyProperty.Register(nameof(Kerning), typeof(bool), typeof(OutlinedText), new FrameworkPropertyMetadata(true, Layout));
    public static readonly DependencyProperty GradientProperty = DependencyProperty.Register(nameof(Gradient), typeof(Brush), typeof(OutlinedText), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty GradientAngleProperty = DependencyProperty.Register(nameof(GradientAngle), typeof(double), typeof(OutlinedText), new FrameworkPropertyMetadata(90d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty OutlineBrushProperty = DependencyProperty.Register(nameof(OutlineBrush), typeof(Brush), typeof(OutlinedText), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SecondStrokeProperty = DependencyProperty.Register(nameof(SecondStroke), typeof(double), typeof(OutlinedText), new FrameworkPropertyMetadata(0d, Layout));
    public static readonly DependencyProperty SecondStrokeBrushProperty = DependencyProperty.Register(nameof(SecondStrokeBrush), typeof(Brush), typeof(OutlinedText), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ShadowSpaceProperty = DependencyProperty.Register(nameof(ShadowSpace), typeof(double), typeof(OutlinedText), new FrameworkPropertyMetadata(0d, Layout));

    private Geometry? Shape;
    private readonly List<(Rect Box, int Line, int Word)> Glyphs = [];

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double Outline { get => (double)GetValue(OutlineProperty); set => SetValue(OutlineProperty, value); }
    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public FontStyle FontStyle { get => (FontStyle)GetValue(FontStyleProperty); set => SetValue(FontStyleProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public TextAlignment TextAlignment { get => (TextAlignment)GetValue(TextAlignmentProperty); set => SetValue(TextAlignmentProperty, value); }
    public double Tracking { get => (double)GetValue(TrackingProperty); set => SetValue(TrackingProperty, value); }
    public double LineSpacing { get => (double)GetValue(LineSpacingProperty); set => SetValue(LineSpacingProperty, value); }
    public bool Kerning { get => (bool)GetValue(KerningProperty); set => SetValue(KerningProperty, value); }
    public Brush? Gradient { get => (Brush?)GetValue(GradientProperty); set => SetValue(GradientProperty, value); }
    public double GradientAngle { get => (double)GetValue(GradientAngleProperty); set => SetValue(GradientAngleProperty, value); }
    public Brush OutlineBrush { get => (Brush)GetValue(OutlineBrushProperty); set => SetValue(OutlineBrushProperty, value); }
    public double SecondStroke { get => (double)GetValue(SecondStrokeProperty); set => SetValue(SecondStrokeProperty, value); }
    public Brush SecondStrokeBrush { get => (Brush)GetValue(SecondStrokeBrushProperty); set => SetValue(SecondStrokeBrushProperty, value); }
    public double ShadowSpace { get => (double)GetValue(ShadowSpaceProperty); set => SetValue(ShadowSpaceProperty, value); }

    private double Edge => Outline + SecondStroke + ShadowSpace;

    public IReadOnlyList<Rect> Units(TextUnit Unit)
    {
        double Grow = Outline + SecondStroke;
        List<(Rect Box, int Line)> Pieces = Unit switch
        {
            TextUnit.Character => Glyphs.Select(Glyph => (Glyph.Box, Glyph.Line)).ToList(),
            TextUnit.Word => Glyphs.GroupBy(Glyph => Glyph.Word).Select(Group => (Group.Select(Glyph => Glyph.Box).Aggregate(Rect.Union), Group.First().Line)).ToList(),
            _ => Glyphs.GroupBy(Glyph => Glyph.Line).Select(Group => (Group.Select(Glyph => Glyph.Box).Aggregate(Rect.Union), Group.Key)).ToList()
        };
        List<Rect> Result = [];
        for (int Index = 0; Index < Pieces.Count; Index++)
        {
            (Rect Box, int Line) = Pieces[Index];
            bool SameBefore = Unit != TextUnit.Line && Index > 0 && Pieces[Index - 1].Line == Line;
            bool SameAfter = Unit != TextUnit.Line && Index + 1 < Pieces.Count && Pieces[Index + 1].Line == Line;
            double Left = SameBefore ? (Pieces[Index - 1].Box.Right + Box.Left) / 2 : Box.Left - Grow;
            double Right = SameAfter ? (Box.Right + Pieces[Index + 1].Box.Left) / 2 : Box.Right + Grow;
            double Top = Unit == TextUnit.Line && Index > 0 ? (Pieces[Index - 1].Box.Bottom + Box.Top) / 2 : Box.Top - Grow;
            double Bottom = Unit == TextUnit.Line && Index + 1 < Pieces.Count ? (Box.Bottom + Pieces[Index + 1].Box.Top) / 2 : Box.Bottom + Grow;
            Result.Add(new Rect(Left, Top, Math.Max(1, Right - Left), Math.Max(1, Bottom - Top)));
        }

        return Result;
    }

    protected override Size MeasureOverride(Size Available)
    {
        Typeface Face = new(FontFamily, FontStyle, FontWeight, FontStretches.Normal);
        double Dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Make(string Words) => new(Words, CultureInfo.CurrentUICulture, FlowDirection, Face, FontSize, Brushes.White, Dip);
        string[] Lines = (Text ?? "").Replace("\r\n", "\n").Split('\n');
        double LineHeight = FontSize * FontFamily.LineSpacing * LineSpacing;
        bool Spaced = Tracking != 0 || !Kerning;
        List<(FormattedText Full, double[] Lefts, double Width)> Laid = [];
        foreach (string Line in Lines)
        {
            FormattedText Full = Make(Line);
            double[] Lefts = new double[Line.Length];
            double Cursor = 0;
            for (int Index = 0; Index < Line.Length; Index++)
            {
                double Natural = Kerning ? (Full.BuildHighlightGeometry(new Point(0, 0), Index, 1)?.Bounds.X ?? Cursor) : Cursor;
                Lefts[Index] = Natural + Tracking * Index;
                Cursor += Make(Line[Index].ToString()).WidthIncludingTrailingWhitespace;
            }

            double Width = Line.Length == 0 ? 0 : Spaced ? Lefts[^1] + Make(Line[^1].ToString()).WidthIncludingTrailingWhitespace : Full.WidthIncludingTrailingWhitespace;
            Laid.Add((Full, Lefts, Width));
        }

        double Widest = Laid.Select(Line => Line.Width).DefaultIfEmpty(0).Max();
        GeometryGroup Group = new() { FillRule = FillRule.Nonzero };
        Glyphs.Clear();
        int Word = 0;
        for (int Row = 0; Row < Lines.Length; Row++)
        {
            (FormattedText Full, double[] Lefts, double Width) = Laid[Row];
            double Shift = TextAlignment switch
            {
                TextAlignment.Left => 0,
                TextAlignment.Right => Widest - Width,
                _ => (Widest - Width) / 2
            };
            Point Origin = new(Edge + Shift, Edge + Row * LineHeight + (LineHeight - Full.Height) / 2);
            if (Spaced)
            {
                for (int Index = 0; Index < Lines[Row].Length; Index++)
                {
                    Group.Children.Add(Make(Lines[Row][Index].ToString()).BuildGeometry(new Point(Origin.X + Lefts[Index], Origin.Y)));
                }
            }
            else
            {
                Group.Children.Add(Full.BuildGeometry(Origin));
            }

            bool InWord = false;
            for (int Index = 0; Index < Lines[Row].Length; Index++)
            {
                if (char.IsWhiteSpace(Lines[Row][Index]))
                {
                    InWord = false;
                    continue;
                }

                if (!InWord)
                {
                    Word++;
                    InWord = true;
                }

                double Advance = Index + 1 < Lefts.Length ? Lefts[Index + 1] - Lefts[Index] - Tracking : Make(Lines[Row][Index].ToString()).WidthIncludingTrailingWhitespace;
                Glyphs.Add((new Rect(Origin.X + Lefts[Index], Origin.Y, Math.Max(1, Advance), Full.Height), Row, Word));
            }

            Word++;
        }

        Shape = Group;
        return new Size(Math.Ceiling(Widest) + 1 + Edge * 2, Math.Max(LineHeight * Lines.Length, 1) + Edge * 2);
    }

    protected override void OnRender(DrawingContext Context)
    {
        Context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Shape is null)
        {
            return;
        }

        if (SecondStroke > 0)
        {
            Context.DrawGeometry(null, new Pen(SecondStrokeBrush, (Outline + SecondStroke) * 2) { LineJoin = PenLineJoin.Round }, Shape);
        }

        if (Outline > 0)
        {
            Context.DrawGeometry(null, new Pen(OutlineBrush, Outline * 2) { LineJoin = PenLineJoin.Round }, Shape);
        }

        Brush Fill = Foreground;
        if (Gradient is SolidColorBrush Second && Foreground is SolidColorBrush First)
        {
            double Angle = GradientAngle * Math.PI / 180;
            Vector Direction = new(Math.Cos(Angle) / 2, Math.Sin(Angle) / 2);
            Fill = new LinearGradientBrush(First.Color, Second.Color, new Point(0.5 - Direction.X, 0.5 - Direction.Y), new Point(0.5 + Direction.X, 0.5 + Direction.Y));
        }

        Context.DrawGeometry(Fill, null, Shape);
    }
}

public sealed class SumConverter : IMultiValueConverter
{
    public object Convert(object[] Values, Type TargetType, object Parameter, CultureInfo Culture) => Values.OfType<double>().Sum();

    public object[] ConvertBack(object Value, Type[] TargetTypes, object Parameter, CultureInfo Culture) => throw new NotSupportedException();
}

public sealed class ThumbnailConverter : IValueConverter
{
    public object? Convert(object Value, Type TargetType, object Parameter, CultureInfo Culture) => Value is string FilePath ? Load(FilePath) : null;

    public static BitmapImage? Load(string FilePath)
    {
        if (!File.Exists(FilePath))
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
    public object Convert(object Value, Type TargetType, object Parameter, CultureInfo Culture) =>
        Describe((Application.Current?.MainWindow?.DataContext as ViewModels.MainViewModel)?.SelectedClip, Value as string ?? "");

    public static string Describe(Models.TimelineClip? Clip, string Property)
    {
        string[] Parts = Property.Split(':');
        if (Parts.Length == 3 && Parts[0] == "fx")
        {
            Models.EffectDefinition? Definition = Clip?.Effects.FirstOrDefault(Effect => Effect.Id.ToString("N") == Parts[1])?.Definition;
            return $"{Definition?.Name ?? "Effect"} {(Definition?.Parameter(Parts[2])?.Label ?? Parts[2]).ToLowerInvariant()}";
        }

        if (Parts.Length == 3 && Parts[0] == "mask")
        {
            return $"{Clip?.Masks.FirstOrDefault(Mask => Mask.Id.ToString("N") == Parts[1])?.Name ?? "Mask"} {Parts[2].ToLowerInvariant()}";
        }

        string Label = ViewModels.MainViewModel.Label(Property);
        return Label.Length == 0 ? Property : char.ToUpperInvariant(Label[0]) + Label[1..];
    }

    public object ConvertBack(object Value, Type TargetType, object Parameter, CultureInfo Culture) => Binding.DoNothing;
}
