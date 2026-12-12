using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Sequence.App.Controls;

public sealed class SpectrumView : FrameworkElement
{
    private float[] Bins = [];
    private float[] Held = [];

    public void Show(float[]? Next)
    {
        Bins = Next ?? [];
        if (Held.Length != Bins.Length)
        {
            Held = [.. Bins];
        }

        for (int Index = 0; Index < Bins.Length; Index++)
        {
            Held[Index] = Math.Max(Bins[Index], Held[Index] - 0.6f);
        }

        InvalidateVisual();
    }

    private double X(double Frequency) => Math.Log10(Math.Clamp(Frequency, 20, 20000) / 20) / 3 * ActualWidth;

    private double Y(double Decibels) => Math.Clamp(-Decibels / 96, 0, 1) * ActualHeight;

    protected override void OnRender(DrawingContext Context)
    {
        Context.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
        Pen Grid = new(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), 1);
        Brush Ink = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
        double Dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (double Frequency in new[] { 50, 100, 200, 500, 1000, 2000, 5000, 10000 })
        {
            Context.DrawLine(Grid, new Point(X(Frequency), 0), new Point(X(Frequency), ActualHeight));
            string Label = Frequency >= 1000 ? $"{Frequency / 1000:0}k" : $"{Frequency:0}";
            Context.DrawText(new FormattedText(Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Ink, Dip), new Point(X(Frequency) + 2, ActualHeight - 14));
        }

        foreach (double Level in new[] { -24, -48, -72 })
        {
            Context.DrawLine(Grid, new Point(0, Y(Level)), new Point(ActualWidth, Y(Level)));
            Context.DrawText(new FormattedText($"{Level} dB", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Ink, Dip), new Point(2, Y(Level) - 14));
        }

        if (Bins.Length < 2)
        {
            return;
        }

        double Resolution = 48000.0 / (Bins.Length * 2);
        Context.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x60, 0x4D, 0x9D, 0xFF)), new Pen(new SolidColorBrush(Color.FromRgb(0x4D, 0x9D, 0xFF)), 1.2), Curve(Bins, Resolution, true));
        Context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xE1, 0x4D)), 1), Curve(Held, Resolution, false));
    }

    private StreamGeometry Curve(float[] Levels, double Resolution, bool Closed)
    {
        StreamGeometry Shape = new();
        using (StreamGeometryContext Draw = Shape.Open())
        {
            Draw.BeginFigure(new Point(0, ActualHeight), Closed, Closed);
            double Last = -1;
            for (int Bin = 1; Bin < Levels.Length; Bin++)
            {
                double At = X(Bin * Resolution);
                if (At - Last < 1.5 && Bin + 1 < Levels.Length)
                {
                    continue;
                }

                Draw.LineTo(new Point(At, Y(Levels[Bin])), true, false);
                Last = At;
            }

            Draw.LineTo(new Point(ActualWidth, ActualHeight), true, false);
        }

        Shape.Freeze();
        return Shape;
    }
}
