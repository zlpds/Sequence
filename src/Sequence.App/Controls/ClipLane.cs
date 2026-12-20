using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Sequence.App.Models;

namespace Sequence.App.Controls;

public sealed class ClipLane : FrameworkElement
{
    private const double Header = 17;
    private const double KeyRow = 11;

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Track), typeof(ClipLane),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (Owner, Change) => ((ClipLane)Owner).Attach((Track?)Change.OldValue, (Track?)Change.NewValue)));

    public static readonly DependencyProperty PixelsPerSecondProperty = DependencyProperty.Register(nameof(PixelsPerSecond), typeof(double), typeof(ClipLane),
        new FrameworkPropertyMetadata(40d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VisibleFromProperty = DependencyProperty.Register(nameof(VisibleFrom), typeof(double), typeof(ClipLane),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VisibleToProperty = DependencyProperty.Register(nameof(VisibleTo), typeof(double), typeof(ClipLane),
        new FrameworkPropertyMetadata(60d, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Dictionary<MediaAsset, ImageBrush> Filmstrips = [];
    private static readonly Dictionary<(float[], double, double), Geometry> Waves = [];
    private readonly Dictionary<(string, double, bool), (Drawing Picture, double Width)> Labels = [];
    private Brush? LabelInk;
    private readonly Dictionary<string, Brush> Palette = [];
    private static readonly Pen Edge = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 1.5));
    private static readonly Brush RowShade = Frozen(new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)));
    private static readonly Pen Outline = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 1));
    private Pen? Chosen;
    private Brush? BandTint;
    private Pen? BeatTick;
    private static readonly Pen BandEdge = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)), 1));
    private Pen? Envelope;
    private bool Pending;

    public static double RenderMilliseconds { get; private set; }

    internal static HashSet<PropertyKeyframe> Marked { get; } = [];

    public Track? Track { get => (Track?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public double PixelsPerSecond { get => (double)GetValue(PixelsPerSecondProperty); set => SetValue(PixelsPerSecondProperty, value); }
    public double VisibleFrom { get => (double)GetValue(VisibleFromProperty); set => SetValue(VisibleFromProperty, value); }
    public double VisibleTo { get => (double)GetValue(VisibleToProperty); set => SetValue(VisibleToProperty, value); }

    public TimelineClip? ClipAt(double X)
    {
        double Seconds = X / PixelsPerSecond;
        return Track?.Clips.Where(Clip => Seconds >= Clip.Start && Seconds < Clip.End).OrderByDescending(Clip => Clip.Start).FirstOrDefault();
    }

    public Rect Body(TimelineClip Clip)
    {
        Rect Area = Bounds(Clip);
        return new Rect(Area.X, Area.Y + Header, Area.Width, Math.Max(0, Area.Height - Header));
    }

    public Rect? TransitionBand(TimelineClip Clip)
    {
        if (Clip.Transition == TransitionKind.None || Clip.Kind == MediaKind.Audio || Track is null)
        {
            return null;
        }

        double Length = Clip.TransitionSeconds;
        if (Clip.Transition != TransitionKind.Fade)
        {
            TrackOrder Order = Track.Order();
            TimelineClip? Previous = null;
            for (int Index = Order.FirstActive(Clip.Start - 0.002); Index < Order.Clips.Length && Order.Clips[Index].Start <= Clip.Start + 0.001; Index++)
            {
                Previous = Order.Clips[Index] != Clip && Math.Abs(Order.Clips[Index].End - Clip.Start) < 0.001 ? Order.Clips[Index] : Previous;
            }

            if (Previous is null)
            {
                return null;
            }

            Length = Math.Min(Clip.TransitionSeconds, Math.Min(Previous.Duration, Clip.Duration) / 2);
        }

        return new Rect(Clip.Start * PixelsPerSecond, 3, Math.Max(4, Length * PixelsPerSecond), Header - 4);
    }

    private static bool Shown(TimelineClip Clip, PropertyKeyframe Key) => !(Clip.Kind == MediaKind.Audio && Key.Property == "Volume");

    public List<(string? Property, double Y)> KeyRows(TimelineClip Clip)
    {
        Rect Body = this.Body(Clip);
        if (Clip.IsSelected)
        {
            List<string> Animated = [.. Clip.Animation.Where(Key => Shown(Clip, Key)).Select(Key => Key.Property).Distinct().Order()];
            if (Animated.Count > 1 && Animated.Count * KeyRow <= Body.Height - 2)
            {
                return [.. Animated.Select((Property, Index) => ((string?)Property, Body.Bottom - 6 - (Animated.Count - 1 - Index) * KeyRow))];
            }
        }

        return [(null, Body.Bottom - 6)];
    }

    public (string? Property, List<PropertyKeyframe> Keys)? KeysAt(TimelineClip Clip, Point At)
    {
        if (Clip.Animation.Count == 0)
        {
            return null;
        }

        double Left = Bounds(Clip).X;
        foreach ((string? Property, double Y) in KeyRows(Clip))
        {
            if (Math.Abs(At.Y - Y) > KeyRow / 2)
            {
                continue;
            }

            PropertyKeyframe? Nearest = Clip.Animation.Where(Key => Property is null ? Shown(Clip, Key) : Key.Property == Property).MinBy(Key => Math.Abs(Left + Key.Time * PixelsPerSecond - At.X));
            if (Nearest is null || Math.Abs(Left + Nearest.Time * PixelsPerSecond - At.X) > 5)
            {
                return (Property, []);
            }

            return (Property, Property is null ? [.. Clip.Animation.Where(Key => Shown(Clip, Key) && Math.Abs(Key.Time - Nearest.Time) < 1e-4)] : [Nearest]);
        }

        return null;
    }

    public static double EnvelopeY(Rect Body, double Gain) => Body.Y + 2 + (Body.Height - 4) * (1 - Math.Clamp(Gain, 0, 2) / 2);

    public static double GainAt(Rect Body, double Y) => Math.Clamp((1 - (Y - Body.Y - 2) / Math.Max(1, Body.Height - 4)) * 2, 0, 2);

    private void DrawEnvelope(DrawingContext Context, TimelineClip Clip, Rect Body)
    {
        Pen Line = Envelope ??= Frozen(new Pen(Find("AccentBrush"), 1.2));
        if (!Clip.Expressions.ContainsKey("Volume") && !Clip.Animation.Any(Key => Key.Property == "Volume"))
        {
            double Level = EnvelopeY(Body, Clip.Volume);
            Context.DrawLine(Line, new Point(Body.X, Level), new Point(Body.Right, Level));
            return;
        }

        double Step = Math.Max(2, Body.Width / 400);
        StreamGeometry Shape = new();
        using (StreamGeometryContext Draw = Shape.Open())
        {
            Draw.BeginFigure(new Point(Body.X, EnvelopeY(Body, Clip.ValueAt("Volume", 0, Clip.Volume))), false, false);
            for (double X = Step; X <= Body.Width + 0.01; X += Step)
            {
                Draw.LineTo(new Point(Body.X + X, EnvelopeY(Body, Clip.ValueAt("Volume", X / PixelsPerSecond, Clip.Volume))), true, false);
            }
        }

        Shape.Freeze();
        Context.DrawGeometry(null, Line, Shape);
        foreach (PropertyKeyframe Key in Clip.Animation.Where(Key => Key.Property == "Volume"))
        {
            Context.DrawEllipse(Find("ClipLabelBrush"), Line, new Point(Body.X + Key.Time * PixelsPerSecond, EnvelopeY(Body, Key.Value)), 3, 3);
        }
    }

    public Rect Bounds(TimelineClip Clip) => new(Clip.Start * PixelsPerSecond, 2, Math.Max(1, Clip.Duration * PixelsPerSecond), Math.Max(0, ActualHeight - 4));

    protected override void OnRender(DrawingContext Context)
    {
        long Started = System.Diagnostics.Stopwatch.GetTimestamp();
        Context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Track is null)
        {
            return;
        }

        Palette.Clear();
        BandTint = null;
        Chosen = null;
        Envelope = null;
        BeatTick = null;

        double Scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (TimelineClip Clip in Track.Clips)
        {
            if (Clip.End < VisibleFrom || Clip.Start > VisibleTo)
            {
                continue;
            }

            Rect Area = Bounds(Clip);
            Draw(Context, Clip, Area, Scale);
        }

        RenderMilliseconds += System.Diagnostics.Stopwatch.GetElapsedTime(Started).TotalMilliseconds;
    }

    private void Draw(DrawingContext Context, TimelineClip Clip, Rect Area, double Scale)
    {
        Brush Fill = Find(Clip.Kind switch
        {
            MediaKind.Audio => "AudioClipBrush",
            MediaKind.Text => "TextClipBrush",
            MediaKind.Sequence => "CompoundClipBrush",
            MediaKind.Adjustment => "AdjustmentClipBrush",
            MediaKind.Shape => "ShapeClipBrush",
            MediaKind.Null => "AdjustmentClipBrush",
            _ => "VideoClipBrush"
        });
        Pen Border = Clip.IsSelected ? Chosen ??= Frozen(new Pen(Find("AccentBrush"), 1.5)) : Edge;
        Context.DrawRoundedRectangle(Fill, null, Area, 3, 3);
        bool Narrow = Area.Width < 160;
        if (Narrow)
        {
            Context.PushClip(new RectangleGeometry(Area));
        }

        Rect Body = new(Area.X, Area.Y + Header, Area.Width, Math.Max(0, Area.Height - Header));
        if (TransitionBand(Clip) is { } Band)
        {
            BandTint ??= Frozen(new SolidColorBrush(((SolidColorBrush)Find("AccentBrush")).Color) { Opacity = 0.6 });
            Context.DrawRoundedRectangle(BandTint, null, Band, 2, 2);
            Context.DrawLine(BandEdge, new Point(Band.X + 1, Band.Bottom - 1), new Point(Band.Right - 3, Band.Y + 1));
            Context.DrawRectangle(Find("AccentBrush"), null, new Rect(Band.Right - 2, Band.Y, 2, Band.Height));
        }

        if (Clip.Kind is MediaKind.Video or MediaKind.Image && Area.Width >= 24 && Clip.Asset is { Thumbnail: { } Picture } Asset)
        {
            if (!Filmstrips.TryGetValue(Asset, out ImageBrush? Strip) || Strip.ImageSource != Picture)
            {
                Strip = new ImageBrush(Picture) { TileMode = TileMode.Tile, Stretch = Stretch.UniformToFill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 76, 43), AlignmentX = AlignmentX.Left, Opacity = 0.85 };
                Strip.Freeze();
                Filmstrips[Asset] = Strip;
            }

            Context.PushTransform(new TranslateTransform(Body.X, Body.Y));
            Context.DrawRectangle(Strip, null, new Rect(1.5, 0, Math.Max(0, Body.Width - 3), Math.Max(0, Body.Height - 1.5)));
            Context.Pop();
        }
        else if (Clip.Kind == MediaKind.Audio && Clip.Asset?.Peaks is { Length: > 0 } Peaks && Body.Height > 4)
        {
            Context.PushTransform(new TranslateTransform(Body.X, Body.Y + 1));
            Context.PushTransform(new ScaleTransform(Body.Width, Body.Height - 4));
            Context.DrawGeometry(Find("WaveformBrush"), null, Wave(Peaks, Clip.InPoint, Clip.OutPoint));
            Context.Pop();
            Context.Pop();
        }

        if (Clip.Kind == MediaKind.Audio && Body.Height > 8 && Area.Width > 12)
        {
            DrawEnvelope(Context, Clip, Body);
        }

        if (Clip.Asset is { Beats.Count: > 0 } Song && Body.Height > 6 && !Clip.Reverse)
        {
            Pen Tick = BeatTick ??= Frozen(new Pen(Find("AccentBrush"), 1));
            double Last = double.MinValue;
            foreach (double Beat in Song.Beats.Where(Beat => Beat >= Clip.InPoint && Beat <= Clip.OutPoint))
            {
                double Across = Area.X + (Beat - Clip.InPoint) / Clip.Speed * PixelsPerSecond;
                if (Across > VisibleTo * PixelsPerSecond)
                {
                    break;
                }

                if (Across - Last >= 4 && Across >= VisibleFrom * PixelsPerSecond)
                {
                    Last = Across;
                    Context.DrawLine(Tick, new Point(Across, Body.Bottom - 6), new Point(Across, Body.Bottom - 1));
                }
            }
        }

        double X = Area.X + 5;
        Brush Ink = Find("ClipLabelBrush");
        if (Ink != LabelInk)
        {
            Labels.Clear();
            LabelInk = Ink;
        }

        if (Area.Width < 18)
        {
            if (Narrow)
            {
                Context.Pop();
            }

            Context.DrawRoundedRectangle(null, Border, Area, 3, 3);
            return;
        }

        if (Clip.IsLinked)
        {
            Put(Context, Label("", Ink, 10, Scale, true).Picture, X, Area.Y + 3);
            X += 14;
        }

        (Drawing Name, double NameWidth) = Label(Clip.Name, Ink, 11, Scale, false);
        bool Overflows = !Narrow && X + NameWidth > Area.Right - 4;
        if (Overflows)
        {
            Context.PushClip(new RectangleGeometry(new Rect(Area.X, Area.Y, Math.Max(0, Area.Width - 4), Area.Height)));
        }

        Put(Context, Name, X, Area.Y + 1);
        if (Overflows)
        {
            Context.Pop();
        }

        string Badge = Clip.Speed != 1 || Clip.Reverse || Clip.IsFrozen || Clip.Animation.Count > 0 || Clip.HasLook ? Clip.Badge : "";
        if (Badge.Length > 0 && NameWidth + 60 < Area.Right - X)
        {
            Put(Context, Label(Badge, Ink, 10, Scale, false).Picture, X + NameWidth + 6, Area.Y + 2);
        }

        Diamonds(Context, Clip.Keyframes.Select(Key => Area.X + (Key.Time - Clip.InPoint) * PixelsPerSecond), Area.Bottom - 6, Find("AccentBrush"));

        if (Clip.Animation.Count > 0)
        {
            foreach ((string? Property, double Y) in KeyRows(Clip))
            {
                if (Property is not null)
                {
                    Context.DrawRectangle(RowShade, null, new Rect(Area.X + 1, Y - KeyRow / 2 + 0.5, Math.Max(0, Area.Width - 2), KeyRow - 1));
                    Put(Context, Label(PropertyLabelConverter.Describe(Clip, Property), Ink, 8.5, Scale, false).Picture, Area.X + 4, Y - 6);
                }

                List<PropertyKeyframe> Row = [.. Clip.Animation.Where(Key => Property is null ? Shown(Clip, Key) : Key.Property == Property)];
                Diamonds(Context, Row.Where(Key => !Marked.Contains(Key)).Select(Key => Area.X + Key.Time * PixelsPerSecond), Y, Ink);
                Diamonds(Context, Row.Where(Marked.Contains).Select(Key => Area.X + Key.Time * PixelsPerSecond), Y, Find("AccentBrush"), 5);
            }
        }

        if (Narrow)
        {
            Context.Pop();
        }

        Context.DrawRoundedRectangle(null, Border, Area, 3, 3);
    }

    private static void Diamonds(DrawingContext Context, IEnumerable<double> Places, double Y, Brush Fill, double Size = 4)
    {
        StreamGeometry Shape = new();
        bool Drawn = false;
        double Last = double.MinValue;
        using (StreamGeometryContext Path = Shape.Open())
        {
            foreach (double X in Places.Order())
            {
                if (X - Last < 3)
                {
                    continue;
                }

                Last = X;
                Drawn = true;
                Path.BeginFigure(new Point(X, Y - Size), true, true);
                Path.LineTo(new Point(X + Size, Y), true, false);
                Path.LineTo(new Point(X, Y + Size), true, false);
                Path.LineTo(new Point(X - Size, Y), true, false);
            }
        }

        if (Drawn)
        {
            Shape.Freeze();
            Context.DrawGeometry(Fill, Outline, Shape);
        }
    }

    private static void Put(DrawingContext Context, Drawing Picture, double X, double Y)
    {
        Context.PushTransform(new TranslateTransform(X, Y));
        Context.DrawDrawing(Picture);
        Context.Pop();
    }

    private (Drawing Picture, double Width) Label(string Text, Brush Ink, double Size, double Scale, bool Icon)
    {
        (string, double, bool) Key = (Text, Size, Icon);
        if (!Labels.TryGetValue(Key, out (Drawing Picture, double Width) Cached))
        {
            FormattedText Formatted;
            Typeface Face = Icon ? new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal)
                : new Typeface(TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            Formatted = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, Size, Ink, Scale) { MaxLineCount = 1 };
            DrawingGroup Picture = new();
            using (DrawingContext Recorder = Picture.Open())
            {
                Recorder.DrawText(Formatted, new Point());
            }

            Picture.Freeze();
            if (Labels.Count > 2000)
            {
                Labels.Clear();
            }

            Labels[Key] = Cached = (Picture, Formatted.WidthIncludingTrailingWhitespace);
        }

        return Cached;
    }

    private static Geometry Wave(float[] Peaks, double InPoint, double OutPoint)
    {
        if (Waves.TryGetValue((Peaks, InPoint, OutPoint), out Geometry? Cached))
        {
            return Cached;
        }

        int First = Math.Clamp((int)(InPoint * Config.PeaksPerSecond), 0, Peaks.Length - 1);
        int Last = Math.Clamp((int)Math.Ceiling(OutPoint * Config.PeaksPerSecond), First + 1, Peaks.Length);
        int Count = Last - First;
        int Step = Math.Max(1, Count / 600);
        StreamGeometry Shape = new();
        using (StreamGeometryContext Path = Shape.Open())
        {
            Path.BeginFigure(new Point(0, 0.5), true, true);
            for (int Index = 0; Index < Count; Index += Step)
            {
                Path.LineTo(new Point((double)Index / Count, 0.5 - Peaks[First + Index] / 2), true, false);
            }

            for (int Index = Count - 1; Index >= 0; Index -= Step)
            {
                Path.LineTo(new Point((double)Index / Count, 0.5 + Peaks[First + Index] / 2), true, false);
            }
        }

        Shape.Freeze();
        if (Waves.Count > 4000)
        {
            Waves.Clear();
        }

        Waves[(Peaks, InPoint, OutPoint)] = Shape;
        return Shape;
    }

    private Brush Find(string Key)
    {
        if (!Palette.TryGetValue(Key, out Brush? Found))
        {
            Palette[Key] = Found = TryFindResource(Key) as Brush ?? Brushes.Gray;
        }

        return Found;
    }

    private static T Frozen<T>(T Value) where T : Freezable
    {
        Value.Freeze();
        return Value;
    }

    private readonly HashSet<TimelineClip> Watched = [];

    private void Attach(Track? Old, Track? New)
    {
        if (Old is not null)
        {
            Old.Clips.CollectionChanged -= ClipsChanged;
        }

        if (New is not null)
        {
            New.Clips.CollectionChanged += ClipsChanged;
        }

        Rewatch(New);
    }

    private void Rewatch(Track? Current)
    {
        foreach (TimelineClip Clip in Watched)
        {
            Clip.PropertyChanged -= ClipChanged;
        }

        Watched.Clear();
        foreach (TimelineClip Clip in Current?.Clips ?? [])
        {
            if (Watched.Add(Clip))
            {
                Clip.PropertyChanged += ClipChanged;
            }
        }
    }

    private void ClipsChanged(object? Sender, NotifyCollectionChangedEventArgs Event)
    {
        if (Event.Action == NotifyCollectionChangedAction.Reset)
        {
            Rewatch(Track);
        }
        else
        {
            foreach (TimelineClip Clip in Event.OldItems?.OfType<TimelineClip>() ?? [])
            {
                if (Watched.Remove(Clip))
                {
                    Clip.PropertyChanged -= ClipChanged;
                }
            }

            foreach (TimelineClip Clip in Event.NewItems?.OfType<TimelineClip>() ?? [])
            {
                if (Watched.Add(Clip))
                {
                    Clip.PropertyChanged += ClipChanged;
                }
            }
        }

        Redraw();
    }

    private void ClipChanged(object? Sender, PropertyChangedEventArgs Event) => Redraw();

    private void Redraw()
    {
        if (Pending)
        {
            return;
        }

        Pending = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
        {
            Pending = false;
            InvalidateVisual();
        });
    }
}
