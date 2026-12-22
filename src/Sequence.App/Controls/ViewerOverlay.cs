using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public sealed class ViewerOverlay : FrameworkElement
{
    private enum Grip
    {
        None,
        Corner,
        Turn,
        Pivot,
        Body,
        MaskPoint,
        PathKey
    }

    private static readonly Brush Handle = Frozen(new SolidColorBrush(Color.FromRgb(0x4D, 0x9D, 0xFF)));
    private static readonly Brush MaskInk = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD4, 0x4D)));
    private static readonly Brush GuideInk = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x5A, 0xC8)));
    private static readonly Brush PathInk = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0xFF, 0xFF)));

    private (Grip Kind, int Index, int Detail) Active;
    private Point Origin;
    private (double Zoom, double Rotation, double X, double Y, double AnchorX, double AnchorY) Before;
    private readonly List<(Point From, Point To)> Guides = [];

    public Func<TimelineClip, Size?>? TextSize { get; set; }

    private MainViewModel? Owner => DataContext as MainViewModel;

    private double Unit => PresentationSource.FromVisual(this) is { } Source && Source.RootVisual is Visual Root
        ? 1 / Math.Max(1e-6, TransformToAncestor(Root).TransformBounds(new Rect(0, 0, 1, 1)).Width)
        : 1;

    internal static Point[] Corners(Layer Layer, Rect Area)
    {
        Point Pivot = Layer.Pivot ?? new Point(Area.X + Area.Width / 2, Area.Y + Area.Height / 2);
        RenderPlan.Transform Turn = new(Pivot, 1, Layer.Rotation, 0, 0);
        return [Turn.Map(Area.TopLeft), Turn.Map(Area.TopRight), Turn.Map(Area.BottomRight), Turn.Map(Area.BottomLeft)];
    }

    private (Layer Layer, Rect Area)? Current()
    {
        if (Owner is not { SourceMode: false, IsPlaying: false, SelectedClip: { } Clip } View || !(Clip.IsVisual || Clip.Kind == MediaKind.Text) || Clip.Kind is MediaKind.Adjustment or MediaKind.Sequence)
        {
            return null;
        }

        ProjectState Project = View.Project;
        double Time = View.PlayheadSeconds;
        if (Time < Clip.Start || Time >= Clip.End)
        {
            return null;
        }

        Layer Found;
        if (Clip.Kind == MediaKind.Null)
        {
            double Local = Time - Clip.Start;
            (Rect Destination, Point? Pivot) = RenderPlan.Placement(Clip, Local, 0, Project.CanvasWidth, Project.CanvasHeight);
            Found = new Layer(Clip, 0, Destination, 1, null, Clip.ValueAt("Rotation", Local, Clip.Rotation)) { Pivot = Pivot, Local = Local };
        }
        else if (RenderPlan.At(Project, Time).FirstOrDefault(Layer => Layer.Clip == Clip) is { Clip: not null } Hit)
        {
            Found = Hit;
        }
        else
        {
            return null;
        }

        Rect Area = Found.Destination;
        if (Clip.Kind == MediaKind.Text)
        {
            if (TextSize?.Invoke(Clip) is not { } Size)
            {
                return null;
            }

            Area = new Rect(Area.X - Size.Width * Found.Scale / 2, Area.Y - Size.Height * Found.Scale / 2, Size.Width * Found.Scale, Size.Height * Found.Scale);
        }

        return (Found, Area);
    }

    protected override void OnRender(DrawingContext Context)
    {
        if (Current() is not ({ } Layer, { } Area))
        {
            return;
        }

        double Size = Unit;
        TimelineClip Clip = Layer.Clip;
        Pen Outline = new(Handle, 1.5 * Size);
        Point[] Box = Corners(Layer, Area);
        Context.DrawGeometry(null, Outline, Polygon(Box));
        Point Pivot = Layer.Pivot ?? Middle(Box);
        foreach (Point Corner in Box)
        {
            Context.DrawRectangle(Brushes.White, Outline, Square(Corner, 4 * Size));
        }

        Point Knob = TurnKnob(Box, Size);
        Context.DrawLine(Outline, Middle(Box[0], Box[1]), Knob);
        Context.DrawEllipse(Brushes.White, Outline, Knob, 5 * Size, 5 * Size);
        if (Clip.Kind != MediaKind.Text)
        {
            Context.DrawEllipse(null, Outline, Pivot, 7 * Size, 7 * Size);
            Context.DrawLine(Outline, new Point(Pivot.X - 10 * Size, Pivot.Y), new Point(Pivot.X + 10 * Size, Pivot.Y));
            Context.DrawLine(Outline, new Point(Pivot.X, Pivot.Y - 10 * Size), new Point(Pivot.X, Pivot.Y + 10 * Size));
        }

        Pen MaskPen = new(MaskInk, 1.5 * Size);
        foreach (ClipMask Mask in Clip.Masks)
        {
            List<PathPoint> Points = Mask.PointsAt(Layer.Local);
            List<Point> Line = Outline_(Layer, Area, Outline_Flatten(Points));
            if (Line.Count > 2)
            {
                Context.DrawGeometry(null, MaskPen, Polygon([.. Line]));
            }

            foreach (PathPoint Point in Points)
            {
                Context.DrawRectangle(Point.IsCorner ? MaskInk : Brushes.White, MaskPen, Square(Map(Layer, Area, Point.X, Point.Y), 3.5 * Size));
            }
        }

        if (MotionPath(Layer, Area) is { Count: > 1 } Path)
        {
            Pen Dots = new(PathInk, 1.2 * Size) { DashStyle = new DashStyle([2, 3], 0) };
            Context.DrawGeometry(null, Dots, Polyline(Path.Select(Item => Item.At).ToList()));
            foreach ((Point At, bool Key) in Path.Where(Item => Item.Key))
            {
                Context.DrawEllipse(Handle, new Pen(Brushes.White, Size), At, 4 * Size, 4 * Size);
            }
        }

        Pen Guide = new(GuideInk, Size);
        foreach ((Point From, Point To) in Guides)
        {
            Context.DrawLine(Guide, From, To);
        }
    }

    private static List<(double X, double Y)> Outline_Flatten(List<PathPoint> Points) => Points.Count < 2 ? [] : Outline.Flatten(Points);

    private List<Point> Outline_(Layer Layer, Rect Area, List<(double X, double Y)> Line) => Line.Select(Point => Map(Layer, Area, Point.X, Point.Y)).ToList();

    private List<(Point At, bool Key)>? MotionPath(Layer Layer, Rect Area)
    {
        TimelineClip Clip = Layer.Clip;
        List<double> Keys = Clip.Animation.Where(Key => Key.Property is "OffsetX" or "OffsetY" or "PositionX" or "PositionY").Select(Key => Key.Time).Distinct().Order().ToList();
        if (Keys.Count < 2 || Owner is not { } View)
        {
            return null;
        }

        Point Here = Layer.Pivot ?? new Point(Area.X + Area.Width / 2, Area.Y + Area.Height / 2);
        (double X, double Y) Now = Spot(Clip, Layer.Local, View.Project);
        List<(Point, bool)> Path = [];
        double Step = 1 / Math.Max(1, View.Project.FramesPerSecond);
        for (double Time = 0; Time <= Clip.Duration + 1e-9; Time += Step)
        {
            (double X, double Y) At = Spot(Clip, Time, View.Project);
            Path.Add((new Point(Here.X + At.X - Now.X, Here.Y + At.Y - Now.Y), false));
        }

        foreach (double Time in Keys)
        {
            (double X, double Y) At = Spot(Clip, Time, View.Project);
            Path.Add((new Point(Here.X + At.X - Now.X, Here.Y + At.Y - Now.Y), true));
        }

        return Path;
    }

    private static (double X, double Y) Spot(TimelineClip Clip, double Local, ProjectState Project)
    {
        if (Clip.Kind == MediaKind.Text)
        {
            return (Clip.ValueAt("PositionX", Local, Clip.PositionX) * Project.CanvasWidth, Clip.ValueAt("PositionY", Local, Clip.PositionY) * Project.CanvasHeight);
        }

        (double X, double Y) = Clip.OffsetAt(Local);
        return (X * Project.CanvasWidth, Y * Project.CanvasHeight);
    }

    private static Point Map(Layer Layer, Rect Area, double X, double Y)
    {
        Point At = new(Area.X + X * Area.Width, Area.Y + Y * Area.Height);
        return Layer.Rotation == 0 ? At : new RenderPlan.Transform(Layer.Pivot ?? new Point(Area.X + Area.Width / 2, Area.Y + Area.Height / 2), 1, Layer.Rotation, 0, 0).Map(At);
    }

    private static (double X, double Y) Unmap(Layer Layer, Rect Area, Point At)
    {
        if (Layer.Rotation != 0)
        {
            At = new RenderPlan.Transform(Layer.Pivot ?? new Point(Area.X + Area.Width / 2, Area.Y + Area.Height / 2), 1, -Layer.Rotation, 0, 0).Map(At);
        }

        return ((At.X - Area.X) / Math.Max(1e-6, Area.Width), (At.Y - Area.Y) / Math.Max(1e-6, Area.Height));
    }

    internal static Point TurnKnob(Point[] Box, double Size)
    {
        Point Top = Middle(Box[0], Box[1]);
        Vector Up = Top - Middle(Box[3], Box[2]);
        Up = Up.Length < 1e-6 ? new Vector(0, -1) : Up / Up.Length;
        return Top + Up * 26 * Size;
    }

    private (Grip Kind, int Index, int Detail) Find(Point At)
    {
        if (Current() is not ({ } Layer, { } Area))
        {
            return (Grip.None, 0, 0);
        }

        double Reach = 7 * Unit;
        TimelineClip Clip = Layer.Clip;
        for (int Mask = 0; Mask < Clip.Masks.Count; Mask++)
        {
            List<PathPoint> Points = Clip.Masks[Mask].PointsAt(Layer.Local);
            for (int Index = 0; Index < Points.Count; Index++)
            {
                if ((Map(Layer, Area, Points[Index].X, Points[Index].Y) - At).Length < Reach)
                {
                    return (Grip.MaskPoint, Mask, Index);
                }
            }
        }

        if (MotionPath(Layer, Area) is { } Path)
        {
            List<double> Keys = Clip.Animation.Where(Key => Key.Property is "OffsetX" or "OffsetY" or "PositionX" or "PositionY").Select(Key => Key.Time).Distinct().Order().ToList();
            List<Point> Spots = Path.Where(Item => Item.Key).Select(Item => Item.At).ToList();
            for (int Index = 0; Index < Spots.Count; Index++)
            {
                if ((Spots[Index] - At).Length < Reach)
                {
                    return (Grip.PathKey, Index, BitConverter.SingleToInt32Bits((float)Keys[Index]));
                }
            }
        }

        Point[] Box = Corners(Layer, Area);
        for (int Index = 0; Index < 4; Index++)
        {
            if ((Box[Index] - At).Length < Reach)
            {
                return (Grip.Corner, Index, 0);
            }
        }

        if ((TurnKnob(Box, Unit) - At).Length < Reach)
        {
            return (Grip.Turn, 0, 0);
        }

        if (Clip.Kind == MediaKind.Text)
        {
            return (Grip.None, 0, 0);
        }

        Point Pivot = Layer.Pivot ?? Middle(Box);
        if ((Pivot - At).Length < Reach * 1.5)
        {
            return (Grip.Pivot, 0, 0);
        }

        (double X, double Y) = Unmap(Layer, Area, At);
        bool Inside = X is >= 0 and <= 1 && Y is >= 0 and <= 1;
        return Inside && (Clip.Kind is MediaKind.Shape or MediaKind.Null || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || !Fills(Layer, Area)) ? (Grip.Body, 0, 0) : (Grip.None, 0, 0);
    }

    // A layer smaller than the canvas, like a logo, moves when dragged; footage that fills it reframes instead.
    private bool Fills(Layer Layer, Rect Area)
    {
        double Width = Owner?.Project.CanvasWidth ?? 0, Height = Owner?.Project.CanvasHeight ?? 0;
        return new Point[] { new(0, 0), new(Width, 0), new(0, Height), new(Width, Height) }.All(Corner => Unmap(Layer, Area, Corner) is ( >= -0.01 and <= 1.01, >= -0.01 and <= 1.01));
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters Parameters) =>
        Active.Kind != Grip.None || Find(Parameters.HitPoint).Kind != Grip.None ? new PointHitTestResult(this, Parameters.HitPoint) : null;

    protected override void OnMouseMove(MouseEventArgs Event)
    {
        Point At = Event.GetPosition(this);
        if (Active.Kind == Grip.None || !IsMouseCaptured)
        {
            Cursor = Find(At).Kind switch
            {
                Grip.Corner => Cursors.SizeNWSE,
                Grip.Turn => Cursors.Hand,
                Grip.None => null,
                _ => Cursors.SizeAll
            };
            return;
        }

        DragTo(At);
    }

    private void DragTo(Point At)
    {
        if (Owner is not { SelectedClip: { } Clip } View || Current() is not ({ } Layer, { } Area))
        {
            return;
        }

        Guides.Clear();
        Point Pivot = Layer.Pivot ?? Middle(Corners(Layer, Area));
        switch (Active.Kind)
        {
            case Grip.Corner:
            {
                double Start = (Origin - Pivot).Length;
                double Now = (At - Pivot).Length;
                double Grown = Before.Zoom * Now / Math.Max(1, Start);
                View.AnimatedSet(Clip.Kind == MediaKind.Text ? "FontSize" : "Zoom", Clip.Kind == MediaKind.Text ? Math.Round(Grown, 1) : Grown);
                break;
            }
            case Grip.Turn:
            {
                double Angle = Before.Rotation + (Math.Atan2(At.Y - Pivot.Y, At.X - Pivot.X) - Math.Atan2(Origin.Y - Pivot.Y, Origin.X - Pivot.X)) * 180 / Math.PI;
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    Angle = Math.Round(Angle / 15) * 15;
                }

                View.AnimatedSet("Rotation", Angle);
                break;
            }
            case Grip.Pivot when Keyboard.Modifiers.HasFlag(ModifierKeys.Alt):
            {
                (double X, double Y) = Unmap(Layer, Area, At);
                Clip.AnchorX = Math.Round(X, 4);
                Clip.AnchorY = Math.Round(Y, 4);
                break;
            }
            case Grip.Pivot or Grip.Body:
            {
                Vector Moved = Snap(View, Layer, Area, At - Origin);
                Vector Local = Unparent(View, Clip, Moved);
                if (Clip.Kind == MediaKind.Text)
                {
                    View.AnimatedSet("PositionX", Before.X + Local.X / View.Project.CanvasWidth);
                    View.AnimatedSet("PositionY", Before.Y + Local.Y / View.Project.CanvasHeight);
                }
                else
                {
                    View.AnimatedSet("OffsetX", Before.X + Local.X / View.Project.CanvasWidth);
                    View.AnimatedSet("OffsetY", Before.Y + Local.Y / View.Project.CanvasHeight);
                }

                break;
            }
            case Grip.MaskPoint when Active.Index < Clip.Masks.Count:
            {
                ClipMask Mask = Clip.Masks[Active.Index];
                List<PathPoint> Points = Mask.PointsAt(Layer.Local);
                if (Active.Detail < Points.Count)
                {
                    (double X, double Y) = Unmap(Layer, Area, At);
                    View.MoveMaskPoint(Mask, Active.Detail, Points[Active.Detail] with { X = X, Y = Y });
                }

                break;
            }
            case Grip.PathKey:
            {
                double Time = BitConverter.Int32BitsToSingle(Active.Detail);
                Vector Local = Unparent(View, Clip, At - Origin);
                string Across = Clip.Kind == MediaKind.Text ? "PositionX" : "OffsetX";
                string Down = Clip.Kind == MediaKind.Text ? "PositionY" : "OffsetY";
                MoveKey(View, Clip, Across, Time, Before.X + Local.X / View.Project.CanvasWidth);
                MoveKey(View, Clip, Down, Time, Before.Y + Local.Y / View.Project.CanvasHeight);
                break;
            }
        }

        InvalidateVisual();
    }

    private static void MoveKey(MainViewModel View, TimelineClip Clip, string Property, double Time, double Value)
    {
        if (Clip.Animation.FirstOrDefault(Key => Key.Property == Property && Math.Abs(Key.Time - Time) < 1e-3) is { } Key)
        {
            View.SetKeyframe(Key, Key with { Value = Value });
        }
    }

    private static Vector Unparent(MainViewModel View, TimelineClip Clip, Vector Moved)
    {
        TimelineClip Current = Clip;
        List<RenderPlan.Transform> Chain = [];
        for (int Depth = 0; Depth < Config.MaximumNesting && Current.ParentId != Guid.Empty; Depth++)
        {
            if (View.Project.EveryClip.FirstOrDefault(Item => Item.Id == Current.ParentId) is not { } Parent || Parent == Clip)
            {
                break;
            }

            Chain.Add(RenderPlan.Holder(Parent, View.PlayheadSeconds, View.Project.CanvasWidth, View.Project.CanvasHeight));
            Current = Parent;
        }

        for (int Index = Chain.Count - 1; Index >= 0; Index--)
        {
            double Angle = -Chain[Index].Turn * Math.PI / 180;
            double Zoom = Math.Max(1e-6, Chain[Index].Zoom);
            Moved = new Vector((Moved.X * Math.Cos(Angle) - Moved.Y * Math.Sin(Angle)) / Zoom, (Moved.X * Math.Sin(Angle) + Moved.Y * Math.Cos(Angle)) / Zoom);
        }

        return Moved;
    }

    private Vector Snap(MainViewModel View, Layer Layer, Rect Area, Vector Moved)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            return Moved;
        }

        double Width = View.Project.CanvasWidth;
        double Height = View.Project.CanvasHeight;
        double Reach = 6 * Unit;
        Rect Bounds = Polygon(Corners(Layer, Area)).Bounds;
        List<double> Across = [0, Width / 2, Width];
        List<double> Down = [0, Height / 2, Height];
        foreach (Layer Other in RenderPlan.At(View.Project, View.PlayheadSeconds).Where(Other => Other.Clip != Layer.Clip && Other.Clip.Kind != MediaKind.Text))
        {
            Rect Edge = Polygon(Corners(Other, Other.Destination)).Bounds;
            Across.AddRange([Edge.Left, Edge.Left + Edge.Width / 2, Edge.Right]);
            Down.AddRange([Edge.Top, Edge.Top + Edge.Height / 2, Edge.Bottom]);
        }

        double[] Mine = [Bounds.Left + Moved.X, Bounds.Left + Bounds.Width / 2 + Moved.X, Bounds.Right + Moved.X];
        double[] Ours = [Bounds.Top + Moved.Y, Bounds.Top + Bounds.Height / 2 + Moved.Y, Bounds.Bottom + Moved.Y];
        (double Gap, double Line) BestX = Across.SelectMany(Line => Mine.Select(Edge => (Gap: Line - Edge, Line))).OrderBy(Item => Math.Abs(Item.Gap)).First();
        (double Gap, double Line) BestY = Down.SelectMany(Line => Ours.Select(Edge => (Gap: Line - Edge, Line))).OrderBy(Item => Math.Abs(Item.Gap)).First();
        if (Math.Abs(BestX.Gap) < Reach)
        {
            Moved.X += BestX.Gap;
            Guides.Add((new Point(BestX.Line, -Height), new Point(BestX.Line, Height * 2)));
        }

        if (Math.Abs(BestY.Gap) < Reach)
        {
            Moved.Y += BestY.Gap;
            Guides.Add((new Point(-Width, BestY.Line), new Point(Width * 2, BestY.Line)));
        }

        return Moved;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs Event)
    {
        Event.Handled = Press(Event.GetPosition(this));
        if (Active.Kind != Grip.None)
        {
            CaptureMouse();
        }
    }

    private bool Press(Point At)
    {
        Active = Find(At);
        if (Active.Kind == Grip.None || Owner is not { SelectedClip: { } Clip } View || !View.CanEdit(Clip))
        {
            Active = default;
            return false;
        }

        View.BeginGesture();
        if (Active.Kind == Grip.MaskPoint && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && Current() is ({ } Layer, _))
        {
            ToggleSmooth(View, Clip.Masks[Active.Index], Active.Detail, Layer.Local);
            View.EndGesture();
            Active = default;
            InvalidateVisual();
            return true;
        }

        Origin = At;
        double Local = Math.Clamp(View.PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        bool Text = Clip.Kind == MediaKind.Text;
        Before = (Text ? Clip.ValueAt("FontSize", Local, Clip.FontSize) : Clip.ValueAt("Zoom", Local, Clip.Zoom), Clip.ValueAt("Rotation", Local, Clip.Rotation),
            Text ? Clip.ValueAt("PositionX", Local, Clip.PositionX) : Clip.ValueAt("OffsetX", Local, Clip.OffsetX),
            Text ? Clip.ValueAt("PositionY", Local, Clip.PositionY) : Clip.ValueAt("OffsetY", Local, Clip.OffsetY), Clip.AnchorX, Clip.AnchorY);
        if (Active.Kind == Grip.PathKey)
        {
            double Time = BitConverter.Int32BitsToSingle(Active.Detail);
            Before = Before with
            {
                X = Clip.ValueAt(Text ? "PositionX" : "OffsetX", Time, Text ? Clip.PositionX : Clip.OffsetX),
                Y = Clip.ValueAt(Text ? "PositionY" : "OffsetY", Time, Text ? Clip.PositionY : Clip.OffsetY)
            };
        }

        return true;
    }

    private static void ToggleSmooth(MainViewModel View, ClipMask Mask, int Index, double Local)
    {
        List<PathPoint> Points = Mask.PointsAt(Local);
        if (Index >= Points.Count)
        {
            return;
        }

        PathPoint Point = Points[Index];
        if (!Point.IsCorner)
        {
            View.MoveMaskPoint(Mask, Index, new PathPoint(Point.X, Point.Y));
            return;
        }

        PathPoint Previous = Points[(Index + Points.Count - 1) % Points.Count];
        PathPoint Next = Points[(Index + 1) % Points.Count];
        double DirectionX = (Next.X - Previous.X) / 6;
        double DirectionY = (Next.Y - Previous.Y) / 6;
        View.MoveMaskPoint(Mask, Index, Point with { InX = -DirectionX, InY = -DirectionY, OutX = DirectionX, OutY = DirectionY });
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs Event) => Event.Handled = Release();

    private bool Release()
    {
        if (Active.Kind == Grip.None)
        {
            return false;
        }

        Active = default;
        Guides.Clear();
        ReleaseMouseCapture();
        Owner?.EndGesture();
        Owner?.NotifyAnimation();
        InvalidateVisual();
        return true;
    }

    private static Point Middle(Point A, Point B) => new((A.X + B.X) / 2, (A.Y + B.Y) / 2);

    private static Point Middle(Point[] Box) => Middle(Box[0], Box[2]);

    private static Rect Square(Point Centre, double Half) => new(Centre.X - Half, Centre.Y - Half, Half * 2, Half * 2);

    private static Geometry Polygon(Point[] Points)
    {
        StreamGeometry Shape = new();
        using (StreamGeometryContext Draw = Shape.Open())
        {
            Draw.BeginFigure(Points[0], false, true);
            Draw.PolyLineTo(Points[1..], true, false);
        }

        Shape.Freeze();
        return Shape;
    }

    private static Geometry Polyline(List<Point> Points)
    {
        StreamGeometry Shape = new();
        using (StreamGeometryContext Draw = Shape.Open())
        {
            Draw.BeginFigure(Points[0], false, false);
            Draw.PolyLineTo(Points.Skip(1).ToList(), true, false);
        }

        Shape.Freeze();
        return Shape;
    }

    private static T Frozen<T>(T Item) where T : Freezable
    {
        Item.Freeze();
        return Item;
    }
}
