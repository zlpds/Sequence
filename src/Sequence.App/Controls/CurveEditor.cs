using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public sealed class CurveEditor : FrameworkElement
{
    public static readonly DependencyProperty GradeProperty = DependencyProperty.Register(nameof(Grade), typeof(ClipEffect), typeof(CurveEditor),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ChannelProperty = DependencyProperty.Register(nameof(Channel), typeof(string), typeof(CurveEditor),
        new FrameworkPropertyMetadata("Master", FrameworkPropertyMetadataOptions.AffectsRender));

    private int Dragging = -1;

    public CurveEditor()
    {
        Height = 150;
        Focusable = false;
        Cursor = Cursors.Cross;
        ToolTip = "Click to add a point, drag to move it, right-click a point to remove it";
    }

    public ClipEffect? Grade
    {
        get => (ClipEffect?)GetValue(GradeProperty);
        set => SetValue(GradeProperty, value);
    }

    public string Channel
    {
        get => (string)GetValue(ChannelProperty);
        set => SetValue(ChannelProperty, value);
    }

    private List<CurvePoint> Points => Grade?.Curves.GetValueOrDefault(Channel) is { Count: >= 2 } Stored ? [.. Stored] : [new(0, 0), new(1, 1)];

    private Color Tint => Channel switch
    {
        "Red" => Color.FromRgb(0xFF, 0x6B, 0x6B),
        "Green" => Color.FromRgb(0x6B, 0xE0, 0x7A),
        "Blue" => Color.FromRgb(0x6B, 0xA8, 0xFF),
        _ => Color.FromRgb(0xE8, 0xE8, 0xE8)
    };

    protected override void OnRender(DrawingContext Context)
    {
        double Width = ActualWidth;
        double Height = ActualHeight;
        Brush Back = TryFindResource("InputBrush") as Brush ?? Brushes.Black;
        Pen Grid = new(TryFindResource("LineBrush") as Brush ?? Brushes.DimGray, 1);
        Context.DrawRectangle(Back, Grid, new Rect(0, 0, Width, Height));
        for (int Line = 1; Line < 4; Line++)
        {
            Context.DrawLine(Grid, new Point(Width * Line / 4, 0), new Point(Width * Line / 4, Height));
            Context.DrawLine(Grid, new Point(0, Height * Line / 4), new Point(Width, Height * Line / 4));
        }

        double[] Table = CurveMath.Table(Points, 128);
        StreamGeometry Curve = new();
        using (StreamGeometryContext Draw = Curve.Open())
        {
            Draw.BeginFigure(new Point(0, Height * (1 - Table[0])), false, false);
            for (int Index = 1; Index < Table.Length; Index++)
            {
                Draw.LineTo(new Point(Width * Index / (Table.Length - 1), Height * (1 - Table[Index])), true, false);
            }
        }

        Curve.Freeze();
        Brush Stroke = new SolidColorBrush(Tint);
        Context.DrawGeometry(null, new Pen(Stroke, 1.5), Curve);
        foreach (CurvePoint Point in Points)
        {
            Context.DrawEllipse(Back, new Pen(Stroke, 1.5), new Point(Point.X * Width, (1 - Point.Y) * Height), 4, 4);
        }
    }

    private int Near(Point At)
    {
        List<CurvePoint> Current = Points;
        for (int Index = 0; Index < Current.Count; Index++)
        {
            if (Math.Abs(Current[Index].X * ActualWidth - At.X) < 8 && Math.Abs((1 - Current[Index].Y) * ActualHeight - At.Y) < 8)
            {
                return Index;
            }
        }

        return -1;
    }

    private CurvePoint ToCurve(Point At) => new(Math.Clamp(At.X / Math.Max(1, ActualWidth), 0, 1), Math.Clamp(1 - At.Y / Math.Max(1, ActualHeight), 0, 1));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs Event)
    {
        if (Grade is null || DataContext is not EffectView)
        {
            return;
        }

        Point At = Event.GetPosition(this);
        Dragging = Near(At);
        if (Dragging < 0)
        {
            List<CurvePoint> Current = Points;
            Current.Add(ToCurve(At));
            Current.Sort((Left, Right) => Left.X.CompareTo(Right.X));
            Dragging = Current.IndexOf(ToCurve(At));
            Commit(Current);
        }

        CaptureMouse();
        Event.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs Event)
    {
        if (Dragging < 0 || !IsMouseCaptured)
        {
            return;
        }

        List<CurvePoint> Current = Points;
        CurvePoint Moved = ToCurve(Event.GetPosition(this));
        double Low = Dragging == 0 ? 0 : Dragging == Current.Count - 1 ? 1 : Current[Dragging - 1].X + 0.01;
        double High = Dragging == 0 ? 0 : Dragging == Current.Count - 1 ? 1 : Current[Dragging + 1].X - 0.01;

        Current[Dragging] = Moved with { X = Math.Clamp(Moved.X, Low, High) };
        Commit(Current);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs Event)
    {
        Dragging = -1;
        ReleaseMouseCapture();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs Event)
    {
        List<CurvePoint> Current = Points;
        int Index = Near(Event.GetPosition(this));
        if (Index > 0 && Index < Current.Count - 1)
        {
            ((MainViewModel)Window.GetWindow(this)!.DataContext).BeginGesture();
            Current.RemoveAt(Index);
            Commit(Current);
            ((MainViewModel)Window.GetWindow(this)!.DataContext).EndGesture();
        }

        Event.Handled = true;
    }

    private void Commit(List<CurvePoint> Current)
    {
        if (Grade is not null && Window.GetWindow(this)?.DataContext is MainViewModel Owner)
        {
            Owner.SetCurve(Grade, Channel, Current);
            InvalidateVisual();
        }
    }
}
