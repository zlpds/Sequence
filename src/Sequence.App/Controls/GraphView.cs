using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public sealed record GraphChannel(string Property, string Label, bool IsAnimated);

public sealed class GraphView : FrameworkElement
{
    private const double Gutter = 52;
    private const double Ruler = 22;
    private const double Edge = 10;
    private const double Grab = 7;
    private const double Slope = 0.005;

    public static readonly IReadOnlyList<(KeyEasing Easing, string Name, string Hint)> Easings =
    [
        (KeyEasing.Linear, "Linear", "Constant speed to the next key"),
        (KeyEasing.Smooth, "Smooth", "Eases out of this key and into the next"),
        (KeyEasing.EaseIn, "Ease in", "Starts slowly and speeds up into the next key"),
        (KeyEasing.EaseOut, "Ease out", "Starts fast and slows down into the next key"),
        (KeyEasing.Bezier, "Bézier", "Shape the curve yourself with handles"),
        (KeyEasing.Hold, "Hold", "Keeps the value, then jumps at the next key"),
        (KeyEasing.Overshoot, "Overshoot", "Goes past the next key and settles back"),
        (KeyEasing.Elastic, "Elastic", "Springs past the next key a few times"),
        (KeyEasing.Bounce, "Bounce", "Bounces against the next key like a dropped ball")
    ];

    private static readonly Brush[] Palette = new[] { "#539BF5", "#E5534B", "#57AB5A", "#C69026", "#B083F0", "#39C5CF" }.Select(Frozen).ToArray();
    private static readonly Brush Shade = Frozen("#30000000");
    private static readonly Pen PlayheadPen = new(Frozen("#FF5A36"), 1);

    private readonly DrawingVisual Playhead = new();
    private readonly TranslateTransform PlayheadShift = new();
    private readonly Dictionary<string, (double Low, double High)> Ranges = [];
    private IReadOnlyList<GraphChannel> Channels = [];
    private HashSet<PropertyKeyframe> Selected = [];
    private (double From, double To) Span = (0, 1);
    private (double Low, double High) Band = (-0.08, 1.08);
    private string? Active;
    private Drag? Dragging;
    private PropertyKeyframe? Hovered;
    private bool VelocityValue;
    private double DrawnHeight = -1;

    private enum Grip
    {
        Keys,
        Out,
        In,
        Box,
        Pan,
        Scrub
    }

    private sealed record Drag(Grip Grip, Point Start, string Property, PropertyKeyframe? Key, Dictionary<PropertyKeyframe, PropertyKeyframe> Moving,
        (double From, double To) Span, (double Low, double High) Band, HashSet<PropertyKeyframe> Kept)
    {
        public Point At { get; set; } = Start;
    }

    public GraphView()
    {
        Focusable = true;
        ClipToBounds = true;
        Playhead.Transform = PlayheadShift;
        AddVisualChild(Playhead);
    }

    public event Action? SelectionChanged;

    public IReadOnlyCollection<PropertyKeyframe> Selection => Selected;

    public bool Velocity
    {
        get => VelocityValue;
        set
        {
            VelocityValue = value;
            Fit();
            SelectionChanged?.Invoke();
        }
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int Index) => Playhead;

    private MainViewModel? Owner => DataContext as MainViewModel;

    private TimelineClip? Subject => Owner?.SelectedClip;

    private double Duration => Math.Max(0.01, Subject?.Duration ?? 1);

    private double Frame => Owner?.FrameSeconds ?? 1 / 30.0;

    private Rect Plot => new(Gutter, Ruler, Math.Max(1, ActualWidth - Gutter - Edge), Math.Max(1, ActualHeight - Ruler - Edge));

    private PropertyKeyframe[] Keys(string Property) => Subject?.KeysFor(Property) ?? [];

    public void Show(IReadOnlyList<GraphChannel> Shown)
    {
        bool Same = Shown.Select(Channel => Channel.Property).SequenceEqual(Channels.Select(Channel => Channel.Property));
        Channels = Shown;
        if (Active is null || Shown.All(Channel => Channel.Property != Active))
        {
            Active = Shown.FirstOrDefault()?.Property;
        }

        Selected.RemoveWhere(Key => Shown.All(Channel => Channel.Property != Key.Property));
        if (!Same)
        {
            Fit();
        }

        InvalidateVisual();
    }

    public void Fit()
    {
        Ranges.Clear();
        List<PropertyKeyframe> Framing = Selected.Count > 1 ? [.. Selected] : [];
        if (Framing.Count > 1 && Framing.Max(Key => Key.Time) - Framing.Min(Key => Key.Time) > Frame)
        {
            double First = Framing.Min(Key => Key.Time);
            double Last = Framing.Max(Key => Key.Time);
            double Margin = (Last - First) * 0.1;
            Span = (First - Margin, Last + Margin);
        }
        else
        {
            Span = (-Duration * 0.04, Duration * 1.04);
        }

        foreach (GraphChannel Channel in Channels)
        {
            Ranges[Channel.Property] = Measure(Channel.Property);
        }

        Band = (-0.08, 1.08);
        InvalidateVisual();
    }

    private (double Low, double High) Measure(string Property)
    {
        double Base = Subject?.Get(Property) ?? 0;
        List<double> Samples = Enumerable.Range(0, 201).Select(Step => Sample(Property, Step / 200.0 * Duration, Base)).ToList();
        PropertyKeyframe[] Ordered = Keys(Property);
        if (!Velocity)
        {
            Samples.AddRange(Ordered.Select(Key => Key.Value));
            for (int Index = 0; Index + 1 < Ordered.Length; Index++)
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
        if (High - Low < 1e-6)
        {
            double Pad = Math.Max(0.5, Math.Abs(Low) * 0.5);
            return (Low - Pad, High + Pad);
        }

        return (Low, High);
    }

    private double Sample(string Property, double Local, double Base)
    {
        if (Subject is not { } Clip)
        {
            return 0;
        }

        return Velocity
            ? (Clip.ValueAt(Property, Local + Slope, Base) - Clip.ValueAt(Property, Local - Slope, Base)) / (2 * Slope)
            : Clip.ValueAt(Property, Local, Base);
    }

    private (double Low, double High) RangeOf(string Property) => Ranges.TryGetValue(Property, out (double Low, double High) Range) ? Range : Ranges[Property] = Measure(Property);

    private double X(double Time) => Plot.Left + (Time - Span.From) / Math.Max(1e-9, Span.To - Span.From) * Plot.Width;

    private double TimeOf(double At) => Span.From + (At - Plot.Left) / Plot.Width * (Span.To - Span.From);

    private double Norm(string Property, double Value)
    {
        (double Low, double High) = RangeOf(Property);
        return (Value - Low) / Math.Max(1e-12, High - Low);
    }

    private double Y(string Property, double Value) => Plot.Bottom - (Norm(Property, Value) - Band.Low) / Math.Max(1e-9, Band.High - Band.Low) * Plot.Height;

    private double NormOf(double At) => Band.Low + (Plot.Bottom - At) / Plot.Height * (Band.High - Band.Low);

    private double ValueOf(string Property, double At)
    {
        (double Low, double High) = RangeOf(Property);
        return Low + NormOf(At) * (High - Low);
    }

    private Point Spot(PropertyKeyframe Key) => new(X(Key.Time), Y(Key.Property, Velocity ? Sample(Key.Property, Key.Time, Key.Value) : Key.Value));

    private (Point Out, Point In)? Handles(PropertyKeyframe Key)
    {
        PropertyKeyframe[] Ordered = Keys(Key.Property);
        int Index = Array.IndexOf(Ordered, Key);
        if (Velocity || Index < 0)
        {
            return null;
        }

        Point Out = new(double.NaN, 0);
        Point In = new(double.NaN, 0);
        if (Key.Easing == KeyEasing.Bezier && Index + 1 < Ordered.Length)
        {
            (double Time, double Value) = Curves.OutHandle(Key, Ordered[Index + 1]);
            Out = new Point(X(Key.Time + Time), Y(Key.Property, Key.Value + Value));
        }

        if (Index > 0 && Ordered[Index - 1].Easing == KeyEasing.Bezier)
        {
            (double Time, double Value) = Curves.InHandle(Ordered[Index - 1], Key);
            In = new Point(X(Key.Time - Time), Y(Key.Property, Key.Value + Value));
        }

        return (Out, In);
    }

    public void MovePlayhead()
    {
        if (Owner is not { } View || Subject is not { } Clip)
        {
            Playhead.Opacity = 0;
            return;
        }

        double At = X(View.PlayheadSeconds - Clip.Start);
        Playhead.Opacity = At >= Plot.Left && At <= Plot.Right ? 1 : 0;
        PlayheadShift.X = At;
    }

    private void DrawPlayhead()
    {
        if (DrawnHeight != ActualHeight)
        {
            DrawnHeight = ActualHeight;
            using DrawingContext Context = Playhead.RenderOpen();
            Context.DrawLine(PlayheadPen, new Point(0, Ruler - 6), new Point(0, ActualHeight - Edge));
            StreamGeometry Head = new();
            using (StreamGeometryContext Path = Head.Open())
            {
                Path.BeginFigure(new Point(-5, Ruler - 10), true, true);
                Path.LineTo(new Point(5, Ruler - 10), true, false);
                Path.LineTo(new Point(0, Ruler - 4), true, false);
            }

            Head.Freeze();
            Context.DrawGeometry(PlayheadPen.Brush, null, Head);
        }

        MovePlayhead();
    }

    protected override void OnRender(DrawingContext Context)
    {
        Brush Back = Find("InputBrush", Brushes.Black);
        Brush Ink = Find("TextMutedBrush", Brushes.Gray);
        Brush Bright = Find("TextBrush", Brushes.White);
        Pen Grid = new(Find("LineBrush", Brushes.DimGray), 1);
        Context.DrawRectangle(Back, null, new Rect(RenderSize));
        DrawPlayhead();
        if (Subject is not { } Clip)
        {
            Text(Context, "Select a clip on the timeline to see its animation", new Point(16, 16), Ink, 12);
            return;
        }

        if (Channels.Count == 0)
        {
            Text(Context, "Pick a setting on the left to see its curve", new Point(16, 16), Ink, 12);
            return;
        }

        Rect Area = Plot;
        Context.PushClip(new RectangleGeometry(new Rect(Area.Left, 0, Area.Width, ActualHeight)));
        if (X(0) > Area.Left)
        {
            Context.DrawRectangle(Shade, null, new Rect(Area.Left, Area.Top, Math.Min(Area.Width, X(0) - Area.Left), Area.Height));
        }

        if (X(Duration) < Area.Right)
        {
            double From = Math.Max(Area.Left, X(Duration));
            Context.DrawRectangle(Shade, null, new Rect(From, Area.Top, Area.Right - From, Area.Height));
        }

        double TimeStep = NiceStep((Span.To - Span.From) * 80 / Area.Width, Frame);
        for (double Time = Math.Ceiling(Span.From / TimeStep) * TimeStep; Time <= Span.To; Time += TimeStep)
        {
            Context.DrawLine(Grid, new Point(X(Time), Area.Top), new Point(X(Time), Area.Bottom));
            Text(Context, Seconds(Time, TimeStep), new Point(X(Time) + 3, 4), Ink);
        }

        Context.Pop();
        string Lead = Active ?? Channels[0].Property;
        (double Low, double High) = RangeOf(Lead);
        double Bottom = Low + Band.Low * (High - Low);
        double Top = Low + Band.High * (High - Low);
        double ValueStep = NiceStep((Top - Bottom) * 40 / Area.Height, 0);
        int Places = Math.Clamp(-(int)Math.Floor(Math.Log10(ValueStep)), 0, 6);
        Brush LeadInk = Channels.Count > 1 ? Colour(Lead) : Ink;
        for (double Value = Math.Ceiling(Bottom / ValueStep) * ValueStep; Value <= Top; Value += ValueStep)
        {
            double At = Y(Lead, Value);
            Context.DrawLine(Grid, new Point(Area.Left, At), new Point(Area.Right, At));
            Text(Context, (Math.Abs(Value) < ValueStep / 2 ? 0 : Value).ToString("F" + Places, CultureInfo.InvariantCulture), new Point(4, At - 7), LeadInk);
        }

        Context.DrawLine(Grid, new Point(Area.Left, Area.Top), new Point(Area.Right, Area.Top));
        Context.PushClip(new RectangleGeometry(Area));
        foreach (GraphChannel Channel in Channels.OrderBy(Channel => Channel.Property == Lead))
        {
            DrawCurve(Context, Clip, Channel.Property, Channel.Property == Lead ? 2 : 1.25);
        }

        Pen HandleLine = new(Ink, 1);
        foreach (GraphChannel Channel in Channels)
        {
            Brush Tint = Colour(Channel.Property);
            foreach (PropertyKeyframe Key in Keys(Channel.Property))
            {
                Point At = Spot(Key);
                bool Chosen = Selected.Contains(Key);
                if (Chosen && Handles(Key) is ({ } Out, { } In))
                {
                    foreach (Point Handle in new[] { Out, In }.Where(Handle => !double.IsNaN(Handle.X)))
                    {
                        Context.DrawLine(HandleLine, At, Handle);
                        Context.DrawEllipse(Back, new Pen(Tint, 1.5), Handle, 4, 4);
                    }
                }

                double Size = Key == Hovered ? 6 : 5;
                Context.DrawGeometry(Chosen ? Tint : Back, new Pen(Chosen ? Bright : Tint, 1.5), DiamondAt(At, Size));
            }
        }

        if (Channels.All(Channel => Keys(Channel.Property).Length == 0) && !Velocity)
        {
            Text(Context, "Not animated yet. Double-click the graph to add the first keyframe.", new Point(Area.Left + 12, Area.Bottom - 22), Ink, 12);
        }

        if (Dragging is { Grip: Grip.Box } Box)
        {
            Brush Fill = Find("AccentBrush", Brushes.DodgerBlue).Clone();
            Fill.Opacity = 0.15;
            Context.DrawRectangle(Fill, new Pen(Find("AccentBrush", Brushes.DodgerBlue), 1), new Rect(Box.Start, Box.At));
        }

        Context.Pop();
        if (Channels.Count > 1)
        {
            for (int Index = 0; Index < Channels.Count; Index++)
            {
                double Row = Area.Top + 6 + Index * 15;
                Context.DrawRectangle(Colour(Channels[Index].Property), null, new Rect(Area.Left + 8, Row + 6, 12, 2));
                Text(Context, Channels[Index].Label, new Point(Area.Left + 24, Row), Channels[Index].Property == Lead ? Bright : Ink);
            }
        }

        PropertyKeyframe? Reading = Dragging is { Grip: Grip.Keys, Key: { } Grabbed } Moving && Moving.Moving.TryGetValue(Grabbed, out PropertyKeyframe? Now) ? Now : Hovered;
        if (Reading is not null && Keys(Reading.Property).Contains(Reading))
        {
            Point At = Spot(Reading);
            string Label = $"{Reading.Time:0.00} s   {Reading.Value.ToString("0.###", CultureInfo.InvariantCulture)}";
            FormattedText Words = Format(Label, Bright, 11);
            Point Corner = new(Math.Min(At.X + 10, ActualWidth - Words.Width - 10), Math.Max(Area.Top + 2, At.Y - 26));
            Context.DrawRoundedRectangle(Find("PanelBrush", Brushes.Black), new Pen(Find("LineStrongBrush", Brushes.Gray), 1), new Rect(Corner.X - 5, Corner.Y - 2, Words.Width + 10, Words.Height + 4), 3, 3);
            Context.DrawText(Words, Corner);
        }
    }

    private void DrawCurve(DrawingContext Context, TimelineClip Clip, string Property, double Thickness)
    {
        double Base = Clip.Get(Property);
        int Steps = Math.Max(2, (int)(Plot.Width / 2));
        StreamGeometry Curve = new();
        using (StreamGeometryContext Path = Curve.Open())
        {
            for (int Step = 0; Step <= Steps; Step++)
            {
                double Time = Span.From + Step / (double)Steps * (Span.To - Span.From);
                Point At = new(X(Time), Y(Property, Sample(Property, Time, Base)));
                if (Step == 0)
                {
                    Path.BeginFigure(At, false, false);
                }
                else
                {
                    Path.LineTo(At, true, false);
                }
            }
        }

        Curve.Freeze();
        Context.DrawGeometry(null, new Pen(Colour(Property), Thickness), Curve);
    }

    private Brush Colour(string Property)
    {
        if (Channels.Count == 1)
        {
            return Find("AccentBrush", Palette[0]);
        }

        int Index = 0;
        while (Index < Channels.Count && Channels[Index].Property != Property)
        {
            Index++;
        }

        return Palette[Index % Palette.Length];
    }

    private static Geometry DiamondAt(Point At, double Size)
    {
        StreamGeometry Shape = new();
        using (StreamGeometryContext Path = Shape.Open())
        {
            Path.BeginFigure(new Point(At.X, At.Y - Size), true, true);
            Path.LineTo(new Point(At.X + Size, At.Y), true, false);
            Path.LineTo(new Point(At.X, At.Y + Size), true, false);
            Path.LineTo(new Point(At.X - Size, At.Y), true, false);
        }

        Shape.Freeze();
        return Shape;
    }

    public static double NiceStep(double Raw, double Frame)
    {
        double Power = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(Raw, 1e-9))));
        double Step = new[] { 1, 2, 5, 10 }.Select(Factor => Factor * Power).First(Candidate => Candidate >= Raw);
        return Frame > 0 ? Math.Max(Frame, Math.Round(Step / Frame) * Frame) : Step;
    }

    private static string Seconds(double Time, double Step) => Math.Abs(Time) < 1e-9 ? "0 s" : Step >= 1 ? $"{Time:0} s" : $"{Time:0.##} s";

    private Brush Find(string Key, Brush Fallback) => TryFindResource(Key) as Brush ?? Fallback;

    private static Brush Frozen(string Colour)
    {
        SolidColorBrush Brush = new((Color)ColorConverter.ConvertFromString(Colour));
        Brush.Freeze();
        return Brush;
    }

    private FormattedText Format(string Words, Brush Ink, double Size) =>
        new(Words, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), Size, Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void Text(DrawingContext Context, string Words, Point At, Brush Ink, double Size = 10) => Context.DrawText(Format(Words, Ink, Size), At);

    private (Grip Grip, PropertyKeyframe Key)? Hit(Point At)
    {
        foreach (GraphChannel Channel in Channels.OrderBy(Channel => Channel.Property != Active))
        {
            foreach (PropertyKeyframe Key in Keys(Channel.Property).Where(Selected.Contains))
            {
                if (Handles(Key) is ({ } Out, { } In))
                {
                    if ((Out - At).Length < Grab)
                    {
                        return (Grip.Out, Key);
                    }

                    if ((In - At).Length < Grab)
                    {
                        return (Grip.In, Key);
                    }
                }
            }

            foreach (PropertyKeyframe Key in Keys(Channel.Property))
            {
                if ((Spot(Key) - At).Length < Grab)
                {
                    return (Grip.Keys, Key);
                }
            }
        }

        return null;
    }

    private string Nearest(Point At)
    {
        double Time = TimeOf(At.X);
        return Channels.MinBy(Channel => Math.Abs(Y(Channel.Property, Sample(Channel.Property, Time, Subject?.Get(Channel.Property) ?? 0)) - At.Y))!.Property;
    }

    public void Select(IEnumerable<PropertyKeyframe> Keys)
    {
        Selected = [.. Keys];
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void SelectAll() => Select(Channels.SelectMany(Channel => Keys(Channel.Property)));

    protected override void OnMouseDown(MouseButtonEventArgs Event)
    {
        Focus();
        if (Owner is not { } View || Subject is not { } Clip || Channels.Count == 0)
        {
            return;
        }

        Point At = Event.GetPosition(this);
        ModifierKeys Modifiers = Keyboard.Modifiers;
        bool Adding = Modifiers.HasFlag(ModifierKeys.Control) || Modifiers.HasFlag(ModifierKeys.Shift);
        Grip? Started = null;
        string Property = Active ?? Channels[0].Property;
        PropertyKeyframe? Grabbed = null;
        if (Event.ChangedButton == MouseButton.Middle || Event.ChangedButton == MouseButton.Left && Modifiers.HasFlag(ModifierKeys.Alt) && Hit(At) is null && At.Y > Ruler)
        {
            Started = Grip.Pan;
        }
        else if (Event.ChangedButton != MouseButton.Left)
        {
            return;
        }
        else if (At.Y < Ruler)
        {
            Started = Grip.Scrub;
            Scrub(At.X);
        }
        else if (Hit(At) is ({ } Part, { } Key))
        {
            Property = Active = Key.Property;
            Grabbed = Key;
            if (Event.ClickCount == 2)
            {
                View.PlayheadSeconds = Clip.Start + Key.Time;
                Event.Handled = true;
                return;
            }

            if (Part == Grip.Keys && Modifiers.HasFlag(ModifierKeys.Control) && Selected.Contains(Key))
            {
                Selected.Remove(Key);
                Select(Selected);
                Event.Handled = true;
                return;
            }

            if (Part == Grip.Keys && !Selected.Contains(Key))
            {
                Select(Adding ? Selected.Append(Key) : [Key]);
            }

            Started = Velocity ? null : Part;
        }
        else if (Event.ClickCount == 2 && !Velocity)
        {
            Property = Nearest(At);
            AddKey(Property, Snap(Math.Max(0, TimeOf(At.X)), true), ValueOf(Property, At.Y));
            Event.Handled = true;
            return;
        }
        else
        {
            Started = Grip.Box;
            if (!Adding)
            {
                Select([]);
            }
        }

        if (Started is not { } Kind)
        {
            Event.Handled = true;
            return;
        }

        Dictionary<PropertyKeyframe, PropertyKeyframe> Moving = Kind is Grip.Keys ? Selected.ToDictionary(Key => Key, Key => Key) : Grabbed is not null ? new() { [Grabbed] = Grabbed } : [];
        Dragging = new Drag(Kind, At, Property, Grabbed, Moving, Span, Band, Adding ? [.. Selected] : []);
        if (Kind is Grip.Keys or Grip.Out or Grip.In)
        {
            View.BeginGesture();
        }

        CaptureMouse();
        InvalidateVisual();
        Event.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs Event)
    {
        Point At = Event.GetPosition(this);
        if (Dragging is not { } Drag || !IsMouseCaptured || Owner is not { } View)
        {
            PropertyKeyframe? Over = Hit(At) is { Grip: Grip.Keys } Found ? Found.Key : null;
            Cursor = At.Y < Ruler ? Cursors.SizeWE : Hit(At) is null ? null : Cursors.Hand;
            if (Over != Hovered)
            {
                Hovered = Over;
                InvalidateVisual();
            }

            return;
        }

        Drag.At = At;
        Vector Moved = At - Drag.Start;
        switch (Drag.Grip)
        {
            case Grip.Scrub:
                Scrub(At.X);
                return;
            case Grip.Pan:
            {
                double Seconds = Moved.X / Plot.Width * (Drag.Span.To - Drag.Span.From);
                double Height = Moved.Y / Plot.Height * (Drag.Band.High - Drag.Band.Low);
                Span = (Drag.Span.From - Seconds, Drag.Span.To - Seconds);
                Band = (Drag.Band.Low + Height, Drag.Band.High + Height);
                break;
            }
            case Grip.Box:
            {
                Rect Region = new(Drag.Start, At);
                Selected = [.. Drag.Kept.Concat(Channels.SelectMany(Channel => Keys(Channel.Property)).Where(Key => Region.Contains(Spot(Key))))];
                SelectionChanged?.Invoke();
                break;
            }
            case Grip.Keys when Drag.Key is { } Grabbed:
            {
                bool Lock = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                double Seconds = Lock && Math.Abs(Moved.Y) > Math.Abs(Moved.X) ? 0 : Snap(Grabbed.Time + TimeOf(At.X) - TimeOf(Drag.Start.X), !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) - Grabbed.Time;
                double Height = Lock && Math.Abs(Moved.X) >= Math.Abs(Moved.Y) ? 0 : NormOf(At.Y) - NormOf(Drag.Start.Y);
                Apply(View, Drag.Moving, Seconds, Height);
                break;
            }
            case Grip.Out or Grip.In when Drag.Key is { } Grabbed && Drag.Moving.TryGetValue(Grabbed, out PropertyKeyframe? Current):
            {
                PropertyKeyframe Shaped = Shape(Current, Drag.Grip == Grip.Out, At, !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
                View.SetKeyframes([(Current, Shaped)]);
                Drag.Moving[Grabbed] = Shaped;
                Selected.Remove(Current);
                Selected.Add(Shaped);
                break;
            }
        }

        InvalidateVisual();
    }

    private PropertyKeyframe Shape(PropertyKeyframe Key, bool Outgoing, Point At, bool Linked)
    {
        PropertyKeyframe[] Ordered = Keys(Key.Property);
        int Index = Array.IndexOf(Ordered, Key);
        PropertyKeyframe? Previous = Index > 0 ? Ordered[Index - 1] : null;
        PropertyKeyframe? Next = Index >= 0 && Index + 1 < Ordered.Length ? Ordered[Index + 1] : null;
        double Value = ValueOf(Key.Property, At.Y) - Key.Value;
        if (Outgoing && Next is not null)
        {
            double Reach = Math.Clamp(TimeOf(At.X) - Key.Time, 0.001, Next.Time - Key.Time);
            Key = Key with { OutTime = Reach, OutValue = Value };
            if (Linked && Previous is { Easing: KeyEasing.Bezier })
            {
                double Back = Curves.InHandle(Previous, Key).Time;
                Key = Key with { InTime = Back, InValue = -Value / Reach * Back };
            }
        }
        else if (!Outgoing && Previous is not null)
        {
            double Reach = Math.Clamp(Key.Time - TimeOf(At.X), 0.001, Key.Time - Previous.Time);
            Key = Key with { InTime = Reach, InValue = Value };
            if (Linked && Next is not null && Key.Easing == KeyEasing.Bezier)
            {
                double Ahead = Curves.OutHandle(Key, Next).Time;
                Key = Key with { OutTime = Ahead, OutValue = -Value / Reach * Ahead };
            }
        }

        return Key;
    }

    private double Snap(double Time, bool Snapping)
    {
        if (!Snapping)
        {
            return Time;
        }

        if (Owner is { } View && Subject is { } Clip && Math.Abs(X(Time) - X(View.PlayheadSeconds - Clip.Start)) < 6)
        {
            return View.PlayheadSeconds - Clip.Start;
        }

        return Math.Round(Time / Frame) * Frame;
    }

    private void Scrub(double At)
    {
        if (Owner is { } View && Subject is { } Clip)
        {
            View.PlayheadSeconds = Math.Max(0, Clip.Start + Snap(Math.Clamp(TimeOf(At), 0, Duration), true));
        }
    }

    private void Apply(MainViewModel View, Dictionary<PropertyKeyframe, PropertyKeyframe> Moving, double Seconds, double Height)
    {
        double Earliest = double.NegativeInfinity;
        double Latest = double.PositiveInfinity;
        foreach (PropertyKeyframe Original in Moving.Keys)
        {
            PropertyKeyframe[] Ordered = Keys(Original.Property);
            int Index = Array.IndexOf(Ordered, Moving[Original]);
            if (Index < 0)
            {
                continue;
            }

            PropertyKeyframe? Before = Ordered.Take(Math.Max(0, Index)).LastOrDefault(Key => !Moving.ContainsValue(Key));
            PropertyKeyframe? After = Ordered.Skip(Index + 1).FirstOrDefault(Key => !Moving.ContainsValue(Key));
            Earliest = Math.Max(Earliest, (Before is null ? 0 : Before.Time + Frame) - Original.Time);
            Latest = Math.Min(Latest, (After is null ? double.PositiveInfinity : After.Time - Frame) - Original.Time);
        }

        Seconds = Earliest > Latest ? 0 : Math.Clamp(Seconds, Earliest, Latest);
        List<(PropertyKeyframe Old, PropertyKeyframe New)> Changes = [];
        foreach ((PropertyKeyframe Original, PropertyKeyframe Current) in Moving.Where(Pair => Keys(Pair.Key.Property).Contains(Pair.Value)).ToList())
        {
            (double Low, double High) = RangeOf(Original.Property);
            PropertyKeyframe Placed = Current with { Time = Original.Time + Seconds, Value = Original.Value + Height * (High - Low) };
            Changes.Add((Current, Placed));
            Moving[Original] = Placed;
        }

        View.SetKeyframes(Changes);
        Selected = [.. Moving.Values];
    }

    protected override void OnMouseUp(MouseButtonEventArgs Event)
    {
        if (Dragging is not { } Drag || !IsMouseCaptured)
        {
            return;
        }

        Dragging = null;
        ReleaseMouseCapture();
        if (Drag.Grip is Grip.Keys or Grip.Out or Grip.In)
        {
            Owner?.EndGesture();
            Owner?.NotifyAnimation();
            SelectionChanged?.Invoke();
        }

        InvalidateVisual();
        Event.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs Event)
    {
        Point At = Event.GetPosition(this);
        double Factor = Event.Delta > 0 ? 1 / 1.2 : 1.2;
        ModifierKeys Modifiers = Keyboard.Modifiers;
        if (Modifiers.HasFlag(ModifierKeys.Control))
        {
            double Pivot = TimeOf(At.X);
            Span = (Pivot - (Pivot - Span.From) * Factor, Pivot + (Span.To - Pivot) * Factor);
        }
        else if (Modifiers.HasFlag(ModifierKeys.Alt))
        {
            double Pivot = NormOf(At.Y);
            Band = (Pivot - (Pivot - Band.Low) * Factor, Pivot + (Band.High - Pivot) * Factor);
        }
        else if (Modifiers.HasFlag(ModifierKeys.Shift))
        {
            double Height = Event.Delta / 1200.0 * (Band.High - Band.Low);
            Band = (Band.Low + Height, Band.High + Height);
        }
        else
        {
            double Seconds = -Event.Delta / 1200.0 * (Span.To - Span.From);
            Span = (Span.From + Seconds, Span.To + Seconds);
        }

        InvalidateVisual();
        Event.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs Event)
    {
        if (Owner is not { } View || Subject is not { } Clip || Channels.Count == 0)
        {
            return;
        }

        Point At = Event.GetPosition(this);
        ContextMenu Menu = new() { PlacementTarget = this };
        if (Hit(At) is ({ } _, { } Key))
        {
            if (!Selected.Contains(Key))
            {
                Select([Key]);
            }

            foreach ((KeyEasing Easing, string Name, string Hint) in Easings)
            {
                Menu.Items.Add(Item(Name, () => SetEasing(Easing), Hint));
            }

            Menu.Items.Add(new Separator());
            Menu.Items.Add(Item("Flatten handles", () => Change(Old => Old with { Easing = KeyEasing.Bezier, OutValue = 0, InValue = 0 }), "Makes the curve level as it passes through the key"));
            Menu.Items.Add(Item("Move the playhead here", () => View.PlayheadSeconds = Clip.Start + Key.Time));
            Menu.Items.Add(Item("Delete", DeleteSelected));
        }
        else
        {
            Menu.Items.Add(Item("Add a keyframe here", () =>
            {
                string Property = Nearest(At);
                AddKey(Property, Snap(Math.Max(0, TimeOf(At.X)), true), ValueOf(Property, At.Y));
            }));
            Menu.Items.Add(Item("Add keyframes at the playhead", AddAtPlayhead));
            Menu.Items.Add(Item("Select all", SelectAll));
            Menu.Items.Add(Item("Fit to view", Fit));
        }

        Menu.IsOpen = true;
        Event.Handled = true;
    }

    private static MenuItem Item(string Header, Action Run, string? Hint = null)
    {
        MenuItem Entry = new() { Header = Header, ToolTip = Hint };
        Entry.Click += (_, _) => Run();
        return Entry;
    }

    protected override void OnKeyDown(KeyEventArgs Event)
    {
        bool Control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        int Scale = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (Event.Key)
        {
            case Key.Delete or Key.Back:
                DeleteSelected();
                break;
            case Key.A when Control:
                SelectAll();
                break;
            case Key.C when Control:
                Owner?.CopyKeyframes();
                break;
            case Key.V when Control:
                Owner?.PasteKeyframes();
                Owner?.NotifyAnimation();
                break;
            case Key.F:
                Fit();
                break;
            case Key.Escape when Selected.Count > 0:
                Select([]);
                break;
            case Key.Left or Key.Right when Selected.Count > 0:
                Nudge((Event.Key == Key.Left ? -1 : 1) * Scale, 0);
                break;
            case Key.Up or Key.Down when Selected.Count > 0:
                Nudge(0, (Event.Key == Key.Down ? -0.01 : 0.01) * Scale);
                break;
            default:
                return;
        }

        Event.Handled = true;
    }

    public void Nudge(int Frames, double Fraction)
    {
        if (Owner is not { } View || Selected.Count == 0 || Velocity)
        {
            return;
        }

        View.BeginGesture();
        Apply(View, Selected.ToDictionary(Key => Key, Key => Key), Frames * Frame, Fraction * (Band.High - Band.Low));
        View.EndGesture();
        View.NotifyAnimation();
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void Change(Func<PropertyKeyframe, PropertyKeyframe> Edit)
    {
        if (Owner is not { } View || Subject is not { } Clip || Selected.Count == 0)
        {
            return;
        }

        List<(PropertyKeyframe Old, PropertyKeyframe New)> Changes = Selected.Where(Clip.Animation.Contains).Select(Key => (Key, Edit(Key))).ToList();
        Changes.RemoveAll(Pair => Pair.New.Time < 0 || Clip.Animation.Any(Other => Other.Property == Pair.New.Property && Other != Pair.Old && Math.Abs(Other.Time - Pair.New.Time) < Frame / 2 && !Selected.Contains(Other)));
        View.BeginGesture();
        View.SetKeyframes(Changes);
        View.EndGesture();
        View.NotifyAnimation();
        Select(Selected.Except(Changes.Select(Pair => Pair.Old)).Concat(Changes.Select(Pair => Pair.New)));
    }

    public void SetEasing(KeyEasing Easing)
    {
        if (Selected.Count == 0)
        {
            SelectAll();
        }

        Change(Key => Key with { Easing = Easing });
    }

    public void DeleteSelected()
    {
        if (Owner is not { } View || Subject is not { } Clip || Selected.Count == 0)
        {
            return;
        }

        HashSet<PropertyKeyframe> Doomed = [.. Selected];
        View.Checkpoint(() =>
        {
            foreach (PropertyKeyframe Key in Clip.Animation.Where(Doomed.Contains).ToList())
            {
                Clip.Animation.Remove(Key);
            }
        });
        View.NotifyAnimation();
        Select([]);
    }

    public void AddKey(string Property, double Time, double Value)
    {
        if (Owner is not { } View || Subject is not { } Clip || Velocity)
        {
            return;
        }

        PropertyKeyframe Added = new(Property, Time, Value);
        View.Checkpoint(() =>
        {
            foreach (PropertyKeyframe Clash in Clip.Animation.Where(Key => Key.Property == Property && Math.Abs(Key.Time - Time) < Frame / 2).ToList())
            {
                Clip.Animation.Remove(Clash);
            }

            Clip.Animation.Add(Added);
        });
        Active = Property;
        View.NotifyAnimation();
        Select([Added]);
    }

    public void AddAtPlayhead()
    {
        if (Owner is not { } View || Subject is not { } Clip || Velocity)
        {
            return;
        }

        double Local = Math.Clamp(View.PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        List<PropertyKeyframe> Added = Channels
            .Where(Channel => !Keys(Channel.Property).Any(Key => Math.Abs(Key.Time - Local) < Frame / 2))
            .Select(Channel => new PropertyKeyframe(Channel.Property, Local, Clip.ValueAt(Channel.Property, Local, Clip.Get(Channel.Property))))
            .ToList();
        View.Checkpoint(() =>
        {
            foreach (PropertyKeyframe Key in Added)
            {
                Clip.Animation.Add(Key);
            }
        });
        View.NotifyAnimation();
        Select(Channels.SelectMany(Channel => Keys(Channel.Property)).Where(Key => Math.Abs(Key.Time - Local) < Frame / 2));
    }
}
