using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public sealed class GraphView : FrameworkElement
{
    private const double Pad = 28;
    private const double Grab = 7;

    public static readonly DependencyProperty PropertyProperty = DependencyProperty.Register(nameof(Property), typeof(string), typeof(GraphView),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender, (Owner, _) => ((GraphView)Owner).Selected.Clear()));

    public static readonly DependencyProperty VelocityProperty = DependencyProperty.Register(nameof(Velocity), typeof(bool), typeof(GraphView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly HashSet<double> Selected = [];
    private (int Key, int Part)? Dragging;
    private (double Low, double High) Range = (0, 1);

    public GraphView()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public string Property
    {
        get => (string)GetValue(PropertyProperty);
        set => SetValue(PropertyProperty, value);
    }

    public bool Velocity
    {
        get => (bool)GetValue(VelocityProperty);
        set => SetValue(VelocityProperty, value);
    }

    private MainViewModel? Owner => DataContext as MainViewModel;

    private TimelineClip? Subject => Owner?.SelectedClip;

    private List<PropertyKeyframe> Keys => Subject?.Animation.Where(Key => Key.Property == Property).OrderBy(Key => Key.Time).ToList() ?? [];

    private double Duration => Math.Max(0.01, Subject?.Duration ?? 1);

    private double ValueAt(double Local) => Subject is { } Owned ? Owned.ValueAt(Property, Local, Owned.Get(Property)) : 0;

    private double Slope(double Local) => (ValueAt(Local + 0.005) - ValueAt(Local - 0.005)) / 0.01;

    private double Plot(double Local) => Velocity ? Slope(Local) : ValueAt(Local);

    private double X(double Time) => Pad + Time / Duration * Math.Max(1, ActualWidth - Pad * 2);

    private double Y(double Value) => ActualHeight - Pad - (Value - Range.Low) / Math.Max(1e-9, Range.High - Range.Low) * Math.Max(1, ActualHeight - Pad * 2);

    private double TimeOf(double At) => Math.Clamp((At - Pad) / Math.Max(1, ActualWidth - Pad * 2) * Duration, 0, Duration);

    private double ValueOf(double At) => Range.Low + (ActualHeight - Pad - At) / Math.Max(1, ActualHeight - Pad * 2) * (Range.High - Range.Low);

    public void Fit()
    {
        if (Subject is null || Property.Length == 0)
        {
            return;
        }

        List<double> Samples = Enumerable.Range(0, 201).Select(Step => Plot(Step / 200.0 * Duration)).ToList();
        if (!Velocity)
        {
            List<PropertyKeyframe> Ordered = Keys;
            for (int Index = 0; Index + 1 < Ordered.Count; Index++)
            {
                if (Ordered[Index].Easing == KeyEasing.Bezier)
                {
                    Samples.Add(Ordered[Index].Value + Curves.OutHandle(Ordered[Index], Ordered[Index + 1]).Value);
                    Samples.Add(Ordered[Index + 1].Value + Curves.InHandle(Ordered[Index], Ordered[Index + 1]).Value);
                }
            }
        }

        double Low = Samples.Min();
        double High = Samples.Max();
        double Margin = Math.Max(1e-3, (High - Low) * 0.12);
        Range = (Low - Margin, High + Margin);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext Context)
    {
        Brush Back = TryFindResource("InputBrush") as Brush ?? Brushes.Black;
        Brush Ink = TryFindResource("TextMutedBrush") as Brush ?? Brushes.Gray;
        Brush Accent = TryFindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue;
        Pen Grid = new(TryFindResource("LineBrush") as Brush ?? Brushes.DimGray, 1);
        Context.DrawRectangle(Back, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (Subject is null || Property.Length == 0)
        {
            Text(Context, "Pick an animated setting on the left", new Point(Pad, Pad), Ink);
            return;
        }

        for (int Line = 0; Line <= 4; Line++)
        {
            double Value = Range.Low + (Range.High - Range.Low) * Line / 4;
            Context.DrawLine(Grid, new Point(Pad, Y(Value)), new Point(ActualWidth - Pad, Y(Value)));
            Text(Context, Value.ToString("0.###", CultureInfo.InvariantCulture), new Point(2, Y(Value) - 14), Ink);
        }

        for (int Line = 0; Line <= 4; Line++)
        {
            double Time = Duration * Line / 4;
            Context.DrawLine(Grid, new Point(X(Time), Pad), new Point(X(Time), ActualHeight - Pad));
            Text(Context, $"{Time:0.00} s", new Point(X(Time) + 3, ActualHeight - Pad + 4), Ink);
        }

        StreamGeometry Curve = new();
        using (StreamGeometryContext Draw = Curve.Open())
        {
            int Steps = Math.Max(2, (int)ActualWidth);
            Draw.BeginFigure(new Point(X(0), Y(Plot(0))), false, false);
            for (int Step = 1; Step <= Steps; Step++)
            {
                double Time = Step / (double)Steps * Duration;
                Draw.LineTo(new Point(X(Time), Y(Plot(Time))), true, false);
            }
        }

        Curve.Freeze();
        Context.DrawGeometry(null, new Pen(Accent, 2), Curve);
        if (Owner is { } View)
        {
            double Playhead = View.PlayheadSeconds - Subject.Start;
            if (Playhead >= 0 && Playhead <= Duration)
            {
                Context.DrawLine(new Pen(Brushes.OrangeRed, 1), new Point(X(Playhead), Pad), new Point(X(Playhead), ActualHeight - Pad));
            }
        }

        List<PropertyKeyframe> Ordered = Keys;
        Pen Handle = new(Ink, 1);
        for (int Index = 0; Index < Ordered.Count; Index++)
        {
            PropertyKeyframe Key = Ordered[Index];
            Point Spot = new(X(Key.Time), Y(Velocity ? Slope(Key.Time) : Key.Value));
            if (!Velocity && Key.Easing == KeyEasing.Bezier && Index + 1 < Ordered.Count)
            {
                PropertyKeyframe Next = Ordered[Index + 1];
                (double OutTime, double OutValue) = Curves.OutHandle(Key, Next);
                (double InTime, double InValue) = Curves.InHandle(Key, Next);
                Point Out = new(X(Key.Time + OutTime), Y(Key.Value + OutValue));
                Point In = new(X(Next.Time - InTime), Y(Next.Value + InValue));
                Context.DrawLine(Handle, Spot, Out);
                Context.DrawLine(Handle, new Point(X(Next.Time), Y(Next.Value)), In);
                Context.DrawEllipse(Back, Handle, Out, 4, 4);
                Context.DrawEllipse(Back, Handle, In, 4, 4);
            }

            bool Chosen = Selected.Contains(Key.Time);
            Context.DrawRectangle(Chosen ? Accent : Back, new Pen(Chosen ? Brushes.White : Accent, 1.5), new Rect(Spot.X - 4, Spot.Y - 4, 8, 8));
        }
    }

    private void Text(DrawingContext Context, string Words, Point At, Brush Ink)
    {
        Context.DrawText(new FormattedText(Words, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip), At);
    }

    private (int Key, int Part)? Hit(Point At)
    {
        List<PropertyKeyframe> Ordered = Keys;
        for (int Index = 0; Index < Ordered.Count; Index++)
        {
            PropertyKeyframe Key = Ordered[Index];
            if (!Velocity && Key.Easing == KeyEasing.Bezier && Index + 1 < Ordered.Count)
            {
                PropertyKeyframe Next = Ordered[Index + 1];
                (double OutTime, double OutValue) = Curves.OutHandle(Key, Next);
                (double InTime, double InValue) = Curves.InHandle(Key, Next);
                if ((new Point(X(Key.Time + OutTime), Y(Key.Value + OutValue)) - At).Length < Grab)
                {
                    return (Index, 1);
                }

                if ((new Point(X(Next.Time - InTime), Y(Next.Value + InValue)) - At).Length < Grab)
                {
                    return (Index + 1, 2);
                }
            }

            if ((new Point(X(Key.Time), Y(Velocity ? Slope(Key.Time) : Key.Value)) - At).Length < Grab)
            {
                return (Index, 0);
            }
        }

        return null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs Event)
    {
        Focus();
        if (Owner is not { } View || Subject is null)
        {
            return;
        }

        Point At = Event.GetPosition(this);
        Dragging = Hit(At);
        if (Dragging is { Part: 0 } Picked)
        {
            double Time = Keys[Picked.Key].Time;
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                Selected.Clear();
            }

            Selected.Add(Time);
        }
        else if (Dragging is null && Event.ClickCount == 2 && !Velocity)
        {
            double Time = TimeOf(At.X);
            View.Checkpoint(() => Subject.Animation.Add(new PropertyKeyframe(Property, Time, ValueAt(Time))));
            View.NotifyAnimation();
        }
        else if (Dragging is null)
        {
            Selected.Clear();
        }

        if (Dragging is not null && !Velocity)
        {
            View.BeginGesture();
            CaptureMouse();
        }

        InvalidateVisual();
        Event.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs Event)
    {
        if (Dragging is not { } Grip || !IsMouseCaptured || Owner is not { } View)
        {
            Cursor = Hit(Event.GetPosition(this)) is null ? null : Cursors.Hand;
            return;
        }

        List<PropertyKeyframe> Ordered = Keys;
        if (Grip.Key >= Ordered.Count)
        {
            return;
        }

        Point At = Event.GetPosition(this);
        PropertyKeyframe Key = Ordered[Grip.Key];
        PropertyKeyframe Changed = Key;
        if (Grip.Part == 0)
        {
            double Low = Grip.Key > 0 ? Ordered[Grip.Key - 1].Time + 0.001 : 0;
            double High = Grip.Key + 1 < Ordered.Count ? Ordered[Grip.Key + 1].Time - 0.001 : Duration;
            double Time = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? Key.Time : Math.Clamp(TimeOf(At.X), Low, High);
            Selected.Remove(Key.Time);
            Selected.Add(Time);
            Changed = Key with { Time = Time, Value = ValueOf(At.Y) };
        }
        else if (Grip.Part == 1 && Grip.Key + 1 < Ordered.Count)
        {
            Changed = Key with { Easing = KeyEasing.Bezier, OutTime = Math.Clamp(TimeOf(At.X) - Key.Time, 0.001, Ordered[Grip.Key + 1].Time - Key.Time), OutValue = ValueOf(At.Y) - Key.Value };
        }
        else if (Grip.Part == 2 && Grip.Key > 0)
        {
            Changed = Key with { InTime = Math.Clamp(Key.Time - TimeOf(At.X), 0.001, Key.Time - Ordered[Grip.Key - 1].Time), InValue = ValueOf(At.Y) - Key.Value };
        }

        View.SetKeyframe(Key, Changed);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs Event)
    {
        if (Dragging is not null && IsMouseCaptured)
        {
            ReleaseMouseCapture();
            Owner?.EndGesture();
            Owner?.NotifyAnimation();
        }

        Dragging = null;
    }

    protected override void OnKeyDown(KeyEventArgs Event)
    {
        if (Event.Key is Key.Delete or Key.Back && Owner is { } View && Subject is { } Owned && Selected.Count > 0)
        {
            View.Checkpoint(() =>
            {
                foreach (PropertyKeyframe Key in Owned.Animation.Where(Key => Key.Property == Property && Selected.Contains(Key.Time)).ToList())
                {
                    Owned.Animation.Remove(Key);
                }
            });
            Selected.Clear();
            View.NotifyAnimation();
            InvalidateVisual();
            Event.Handled = true;
        }
    }

    public void SetEasing(KeyEasing Easing)
    {
        if (Owner is not { } View || Subject is not { } Owned)
        {
            return;
        }

        View.Checkpoint(() =>
        {
            foreach (PropertyKeyframe Key in Owned.Animation.Where(Key => Key.Property == Property && (Selected.Count == 0 || Selected.Contains(Key.Time))).ToList())
            {
                Owned.Animation[Owned.Animation.IndexOf(Key)] = Key with { Easing = Easing };
            }
        });
        View.NotifyAnimation();
        Fit();
    }
}
