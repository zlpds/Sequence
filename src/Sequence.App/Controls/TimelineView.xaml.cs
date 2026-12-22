using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public partial class TimelineView : UserControl
{
    private enum DragMode
    {
        None,
        Pending,
        Marquee,
        Move,
        TrimStart,
        TrimEnd,
        Roll,
        RippleStart,
        RippleEnd,
        Slip,
        Slide,
        Envelope,
        Keyframes,
        TransitionLength,
        Swap
    }

    private (ClipLane Lane, TimelineClip Clip, PropertyKeyframe Grabbed, Dictionary<PropertyKeyframe, PropertyKeyframe> Moving)? KeyDrag;
    private (TimelineClip Clip, double Seconds)? Stretching;
    private bool KeysMoved;
    private TimelineClip? KeyedClip;

    private (ClipLane Lane, TimelineClip Clip, PropertyKeyframe Key)? Shaping;

    private sealed record DragItem(TimelineClip Clip, double Start, double InPoint, double OutPoint, double Hold, PropertyKeyframe[] Animation)
    {
        public static DragItem Of(TimelineClip Clip) => new(Clip, Clip.Start, Clip.InPoint, Clip.OutPoint, Clip.HoldSeconds, [.. Clip.Animation]);

        public void Reset()
        {
            Clip.HoldSeconds = Hold;
            if (InPoint > Clip.OutPoint)
            {
                Clip.OutPoint = OutPoint;
                Clip.InPoint = InPoint;
            }
            else
            {
                Clip.InPoint = InPoint;
                Clip.OutPoint = OutPoint;
            }

            Clip.Start = Start;
            if (!Clip.Animation.SequenceEqual(Animation))
            {
                Clip.Animation = new System.Collections.ObjectModel.ObservableCollection<PropertyKeyframe>(Animation);
            }
        }
    }

    private DragMode Mode;
    private Point Origin;
    private List<DragItem> Items = [];
    private List<(DragItem Left, DragItem Right)> Pairs = [];
    private List<DragItem> Followers = [];
    private TimelineClip? Pressed;
    private ModifierKeys PressedModifiers;
    private HashSet<TimelineClip> MarqueeBase = [];

    public TimelineView()
    {
        InitializeComponent();
        DataContextChanged += (_, Event) =>
        {
            if (Event.NewValue is MainViewModel Model)
            {
                Model.PropertyChanged += (_, Change) =>
                {
                    if (Change.PropertyName is nameof(MainViewModel.Timelines) or nameof(MainViewModel.Project))
                    {
                        Dispatcher.BeginInvoke(ShowOpenTimeline);
                    }
                    else if (Change.PropertyName is nameof(MainViewModel.SelectedAnimation) && Model.SelectedClip is { } Clip && (Clip.Animation.Count > 0 || KeyedClip == Clip))
                    {
                        KeyedClip = Clip.Animation.Count > 0 ? Clip : null;
                        LaneFor(Model.TrackOf(Clip))?.InvalidateVisual();
                    }
                };
                Model.SelectedKeyframes.CollectionChanged += (_, _) =>
                {
                    if (ClipLane.Marked.Count == 0 && Model.SelectedKeyframes.Count == 0)
                    {
                        return;
                    }

                    ClipLane.Marked.Clear();
                    ClipLane.Marked.UnionWith(Model.SelectedKeyframes);
                    if (Mode != DragMode.Keyframes && Model.SelectedClip is { } Clip)
                    {
                        LaneFor(Model.TrackOf(Clip))?.InvalidateVisual();
                    }
                };
                Dispatcher.BeginInvoke(ShowOpenTimeline);
            }
        };
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    public void ZoomBy(double Factor)
    {
        double Anchor = ViewModel.PlayheadX - TrackScroll.HorizontalOffset;
        if (Anchor < 0 || Anchor > TrackScroll.ViewportWidth)
        {
            Anchor = TrackScroll.ViewportWidth / 2;
        }

        ZoomAround(Factor, Anchor);
    }

    public void ZoomToFit()
    {
        ViewModel.ZoomToFit();
        TrackScroll.ScrollToHorizontalOffset(0);
    }

    private void ZoomAround(double Factor, double ViewX)
    {
        double Seconds = (TrackScroll.HorizontalOffset + ViewX) / ViewModel.PixelsPerSecond;
        ViewModel.PixelsPerSecond *= Factor;
        TrackScroll.UpdateLayout();
        TrackScroll.ScrollToHorizontalOffset(Seconds * ViewModel.PixelsPerSecond - ViewX);
    }

    private void TrackScrollChanged(object Sender, ScrollChangedEventArgs Event)
    {
        RulerShift.X = -TrackScroll.HorizontalOffset;
        HeaderScroll.ScrollToVerticalOffset(TrackScroll.VerticalOffset);
        ViewModel.ViewportWidth = TrackScroll.ViewportWidth;
        ViewModel.UpdateRuler(TrackScroll.HorizontalOffset, TrackScroll.ViewportWidth);
    }

    private void TrackScrollWheel(object Sender, MouseWheelEventArgs Event)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ZoomAround(Event.Delta > 0 ? 1.2 : 1 / 1.2, Event.GetPosition(TrackScroll).X);
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || Sender == HeaderScroll)
        {
            TrackScroll.ScrollToVerticalOffset(TrackScroll.VerticalOffset - Event.Delta / 2.0);
        }
        else
        {
            TrackScroll.ScrollToHorizontalOffset(TrackScroll.HorizontalOffset - Event.Delta);
        }

        Event.Handled = true;
    }

    private void RulerMouseDown(object Sender, MouseButtonEventArgs Event)
    {
        Ruler.CaptureMouse();
        ViewModel.Scrubbing = true;
        ScrubTo(Event.GetPosition(Ruler).X + TrackScroll.HorizontalOffset);
    }

    private void RulerMouseMove(object Sender, MouseEventArgs Event)
    {
        if (Ruler.IsMouseCaptured)
        {
            ScrubTo(Event.GetPosition(Ruler).X + TrackScroll.HorizontalOffset);
        }
    }

    private void RulerMouseUp(object Sender, MouseButtonEventArgs Event) => Ruler.ReleaseMouseCapture();

    private void RulerLostCapture(object Sender, MouseEventArgs Event) => ViewModel.Scrubbing = false;

    private void ScrubTo(double X)
    {
        double Time = Math.Max(0, X / ViewModel.PixelsPerSecond);
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            Time = ViewModel.Snap(Time, [], Playhead: false);
        }

        ViewModel.PlayheadSeconds = Math.Round(Time / ViewModel.FrameSeconds) * ViewModel.FrameSeconds;
    }

    private void SurfaceMouseDown(object Sender, MouseButtonEventArgs Event)
    {
        Origin = PointerIn(Event, Surface);
        PressedModifiers = Keyboard.Modifiers;
        bool Control = PressedModifiers.HasFlag(ModifierKeys.Control);
        bool Shift = PressedModifiers.HasFlag(ModifierKeys.Shift);
        bool Alt = PressedModifiers.HasFlag(ModifierKeys.Alt);
        (TimelineClip? Clip, double LocalX, double Width) = Hit(Event);
        Surface.CaptureMouse();
        Event.Handled = true;
        ViewModel.KeyframesFocused = false;
        if (Clip is { Kind: MediaKind.Audio } && ViewModel.CanEdit(Clip) && LaneOf(Event) is { } Lane && StartEnvelope(Lane, Clip, Event, Control))
        {
            return;
        }

        if (Clip is not null && ViewModel.CanEdit(Clip) && LaneOf(Event) is { } KeyLane && StartTimelineKeys(KeyLane, Clip, PointerIn(Event, KeyLane), Event.ClickCount, Control))
        {
            return;
        }

        if (Clip is null)
        {
            Pressed = null;
            Mode = DragMode.Pending;
            MarqueeBase = Control || Shift ? [.. ViewModel.Selection] : [];
            return;
        }

        Pressed = Clip;
        if (Event.ClickCount == 2 && Clip.Kind == MediaKind.Sequence)
        {
            Mode = DragMode.None;
            Surface.ReleaseMouseCapture();
            ViewModel.OpenSequence(Clip.SequenceId);
            return;
        }

        if (!ViewModel.CanEdit(Clip))
        {
            ViewModel.SelectedClip = Clip;
            ViewModel.Status = $"Unlock {ViewModel.TrackOf(Clip).Name} to edit this clip";
            Mode = DragMode.None;
            return;
        }

        DragMode Edge = EdgeAt(LocalX, Width);
        if (Edge == DragMode.Move && Control && Alt && !Shift)
        {
            ViewModel.Select([Clip], Clip);
            Items = [DragItem.Of(Clip), .. ViewModel.Partners(Clip).Select(DragItem.Of)];
            Pairs = [];
            Followers = [];
            Mode = DragMode.Swap;
            ViewModel.Status = "Swapping: drop the clip on another cut and the rest moves to make room";
            return;
        }

        if (Edge == DragMode.Move && (Control || Shift) && !(Control && Shift))
        {
            Mode = DragMode.Pending;
            return;
        }

        if (!ViewModel.Selection.Contains(Clip) || Alt)
        {
            ViewModel.Select([Clip], Clip, !Alt);
        }

        List<TimelineClip> Group = Alt ? [Clip] : [.. ViewModel.Selection];
        if (Group.Any(Item => !ViewModel.CanEdit(Item)))
        {
            ViewModel.Status = "Unlock the linked tracks before changing these clips";
            Mode = DragMode.None;
            return;
        }

        Items = Group.Select(DragItem.Of).ToList();
        Pairs = [];
        Followers = [];
        if (Edge == DragMode.Move)
        {
            Mode = Control && Shift ? DragMode.Slide : DragMode.Move;
            if (Mode == DragMode.Slide)
            {
                Followers = Group.SelectMany(Item => Neighbours(Item)).Distinct().Select(DragItem.Of).ToList();
            }

            return;
        }

        bool Start = Edge == DragMode.TrimStart;
        if (Control)
        {
            Mode = DragMode.Roll;
            foreach (TimelineClip Item in Group)
            {
                TimelineClip? Other = Neighbour(Item, Start);
                if (Other is not null && ViewModel.CanEdit(Other))
                {
                    Pairs.Add(Start ? (DragItem.Of(Other), DragItem.Of(Item)) : (DragItem.Of(Item), DragItem.Of(Other)));
                }
            }

            ViewModel.Status = Pairs.Count == 0 ? "There's no clip touching this edge to roll into" : "Rolling the cut";
            return;
        }

        if (Shift || ViewModel.Magnetic)
        {
            Mode = Start ? DragMode.RippleStart : DragMode.RippleEnd;
            Followers = Group.Select(ViewModel.TrackOf).Distinct()
                .SelectMany(Track => Track.Clips.Where(Other => !Group.Contains(Other) && Group.Any(Item => ViewModel.TrackOf(Item) == Track && Other.Start >= Item.End - 0.001)))
                .Distinct().Select(DragItem.Of).ToList();
            return;
        }

        Mode = Edge;
    }

    private bool StartEnvelope(ClipLane Lane, TimelineClip Clip, MouseButtonEventArgs Event, bool Control)
    {
        Rect Body = Lane.Body(Clip);
        Point At = PointerIn(Event, Lane);
        double Local = Math.Clamp((At.X - Body.X) / ViewModel.PixelsPerSecond, 0, Clip.Duration);
        PropertyKeyframe? Key = Clip.Animation.Where(Key => Key.Property == "Volume")
            .FirstOrDefault(Key => Math.Abs(Body.X + Key.Time * ViewModel.PixelsPerSecond - At.X) < 6 && Math.Abs(ClipLane.EnvelopeY(Body, Key.Value) - At.Y) < 6);
        bool OnLine = Math.Abs(ClipLane.EnvelopeY(Body, Clip.ValueAt("Volume", Local, Clip.Volume)) - At.Y) < 5;
        if (Key is not null && Event.ClickCount == 2)
        {
            ViewModel.Checkpoint(() => Clip.Animation.Remove(Key));
            ViewModel.NotifyAnimation();
            Lane.InvalidateVisual();
            Mode = DragMode.None;
            return true;
        }

        if (Key is null && !(Control && OnLine))
        {
            return false;
        }

        ViewModel.Select([Clip], Clip);
        if (Key is null)
        {
            Key = new PropertyKeyframe("Volume", Local, Clip.ValueAt("Volume", Local, Clip.Volume), KeyEasing.Linear);
            if (!Clip.Animation.Any(Other => Other.Property == "Volume"))
            {
                Clip.Animation.Add(new PropertyKeyframe("Volume", 0, Clip.Volume, KeyEasing.Linear));
                Clip.Animation.Add(new PropertyKeyframe("Volume", Clip.Duration, Clip.Volume, KeyEasing.Linear));
            }

            Clip.Animation.Add(Key);
        }

        Shaping = (Lane, Clip, Key);
        Mode = DragMode.Envelope;
        ViewModel.Status = "Drag to shape the volume. Double-click a point to remove it.";
        return true;
    }

    private static bool OnTransitionHandle(ClipLane Lane, TimelineClip Clip, Point At) =>
        Lane.TransitionBand(Clip) is { } Band && At.Y <= Band.Bottom + 2 && Math.Abs(At.X - Band.Right) <= 5;

    private bool StartTimelineKeys(ClipLane Lane, TimelineClip Clip, Point At, int Clicks, bool Control)
    {
        KeysMoved = false;
        if (OnTransitionHandle(Lane, Clip, At))
        {
            ViewModel.Select([Clip], Clip);
            Stretching = (Clip, Clip.TransitionSeconds);
            Mode = DragMode.TransitionLength;
            return true;
        }

        if (Lane.KeysAt(Clip, At) is not (var Row, { } Keys))
        {
            return false;
        }

        if (Keys.Count == 0)
        {
            if (Row is null || Clicks != 2)
            {
                return false;
            }

            double Local = Math.Clamp(Math.Round((At.X - Lane.Bounds(Clip).X) / ViewModel.PixelsPerSecond / ViewModel.FrameSeconds) * ViewModel.FrameSeconds, 0, Clip.Duration);
            PropertyKeyframe Added = new(Row, Local, Clip.ValueAt(Row, Local, Clip.Get(Row)));
            ViewModel.Checkpoint(() => Clip.Animation.Add(Added));
            ViewModel.NotifyAnimation();
            Mark([Added]);
            Mode = DragMode.None;
            ViewModel.Status = $"Added a {MainViewModel.Label(Row)} keyframe";
            return true;
        }

        if (ViewModel.SelectedClip != Clip)
        {
            ViewModel.Select([Clip], Clip);
        }

        if (Clicks == 2)
        {
            ViewModel.PlayheadSeconds = Clip.Start + Keys[0].Time;
            Mode = DragMode.None;
            return true;
        }

        if (Control)
        {
            Mark(ClipLane.Marked.Except(Keys).Concat(Keys.Where(Key => !ClipLane.Marked.Contains(Key))).ToList());
        }
        else if (!Keys.All(ClipLane.Marked.Contains))
        {
            Mark(Keys);
        }

        ViewModel.KeyframesFocused = true;
        KeyDrag = (Lane, Clip, Keys[0], ClipLane.Marked.Where(Clip.Animation.Contains).ToDictionary(Key => Key, Key => Key));
        Mode = DragMode.Keyframes;
        ViewModel.Status = "Drag to move the keyframes, Alt to skip snapping. Double-click jumps to them, right-click changes the easing.";
        return true;
    }

    private void StretchTransition(Point Position)
    {
        if (Stretching is ({ } Stretched, double Before))
        {
            Stretched.TransitionSeconds = Before + (Position.X - Origin.X) / ViewModel.PixelsPerSecond;
            ViewModel.NotifyTimelineChanged();
            ViewModel.Status = $"{EnumLabelConverter.Words(Stretched.Transition)}, {Stretched.TransitionSeconds:0.00} s";
        }
    }

    private void FinishKeys()
    {
        if (Mode is DragMode.Envelope or DragMode.Keyframes)
        {
            Shaping = null;
            KeyDrag = null;
            ViewModel.NotifyAnimation();
        }

        Stretching = null;
    }

    private void Mark(IReadOnlyCollection<PropertyKeyframe> Keys)
    {
        ViewModel.SelectedKeyframes.Clear();
        foreach (PropertyKeyframe Key in Keys)
        {
            ViewModel.SelectedKeyframes.Add(Key);
        }
    }

    private void MoveTimelineKeys(Point Position)
    {
        if (KeyDrag is not ({ } Lane, { } Clip, { } Grabbed, { } Moving))
        {
            return;
        }

        if (!KeysMoved && Math.Abs(Position.X - Origin.X) < 3)
        {
            return;
        }

        KeysMoved = true;
        double Target = Grabbed.Time + (Position.X - Origin.X) / ViewModel.PixelsPerSecond;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            Target = Math.Round((ViewModel.Snap(Clip.Start + Target, [], Held: Moving.Values.ToHashSet()) - Clip.Start) / ViewModel.FrameSeconds) * ViewModel.FrameSeconds;
        }

        double Seconds = Clip.ClampShift(Moving, Target - Grabbed.Time, ViewModel.FrameSeconds, Clip.Duration);
        List<(PropertyKeyframe Old, PropertyKeyframe New)> Changes = Moving.Select(Pair => (Pair.Value, Pair.Key with { Time = Pair.Key.Time + Seconds })).ToList();
        ViewModel.SetKeyframes(Changes);
        foreach (PropertyKeyframe Original in Moving.Keys.ToList())
        {
            Moving[Original] = Original with { Time = Original.Time + Seconds };
        }

        Mark(Moving.Values);
        Lane.InvalidateVisual();
        ViewModel.Status = $"Keyframe at {Grabbed.Time + Seconds:0.00} s into the clip";
    }

    private ClipLane? LaneFor(Track Track) => Lanes.ItemContainerGenerator.ContainerFromItem(Track) is DependencyObject Box ? Descend(Box) : null;

    private static ClipLane? Descend(DependencyObject Node)
    {
        if (Node is ClipLane Found)
        {
            return Found;
        }

        for (int Index = 0; Index < VisualTreeHelper.GetChildrenCount(Node); Index++)
        {
            if (Descend(VisualTreeHelper.GetChild(Node, Index)) is { } Inside)
            {
                return Inside;
            }
        }

        return null;
    }

    private void ShapeEnvelope(MouseEventArgs Event)
    {
        if (Shaping is not ({ } Lane, { } Clip, { } Key))
        {
            return;
        }

        Rect Body = Lane.Body(Clip);
        Point At = PointerIn(Event, Lane);
        List<PropertyKeyframe> Keys = Clip.Animation.Where(Other => Other.Property == "Volume").OrderBy(Other => Other.Time).ToList();
        int Index = Keys.IndexOf(Key);
        double Low = Index > 0 ? Keys[Index - 1].Time + 0.01 : 0;
        double High = Index + 1 < Keys.Count ? Keys[Index + 1].Time - 0.01 : Clip.Duration;
        PropertyKeyframe Moved = Key with
        {
            Time = Math.Clamp((At.X - Body.X) / ViewModel.PixelsPerSecond, Low, Math.Max(Low, High)),
            Value = Math.Round(ClipLane.GainAt(Body, At.Y), 3)
        };
        ViewModel.SetKeyframe(Key, Moved);
        Shaping = (Lane, Clip, Moved);
        Lane.InvalidateVisual();
        ViewModel.Status = $"Volume {Track.FormatDecibels(20 * Math.Log10(Math.Max(1e-6, Moved.Value)))} dB at {Moved.Time:0.00} s";
    }

    internal Point? Probe { get; set; }

    private Point PointerIn(MouseEventArgs Event, IInputElement Relative) =>
        Probe is { } At && Relative is UIElement Element ? Surface.TranslatePoint(At, Element) : Event.GetPosition(Relative);

    private static ClipLane? LaneOf(MouseEventArgs Event)
    {
        DependencyObject? Node = Event.OriginalSource as DependencyObject;
        while (Node is not null and not ClipLane)
        {
            Node = Node is Visual ? VisualTreeHelper.GetParent(Node) : LogicalTreeHelper.GetParent(Node);
        }

        return Node as ClipLane;
    }

    private void SurfaceRightButtonDown(object Sender, MouseButtonEventArgs Event)
    {
        if (Hit(Event).Clip is { } Clip && !ViewModel.Selection.Contains(Clip))
        {
            ViewModel.SelectedClip = Clip;
        }
    }

    private void SurfaceMouseMove(object Sender, MouseEventArgs Event)
    {
        Point Position = PointerIn(Event, Surface);
        if (Mode == DragMode.Envelope)
        {
            ShapeEnvelope(Event);
            return;
        }

        if (Mode == DragMode.Keyframes)
        {
            MoveTimelineKeys(Position);
            return;
        }

        if (Mode == DragMode.TransitionLength)
        {
            StretchTransition(Position);
            return;
        }

        if (Mode == DragMode.None)
        {
            (TimelineClip? Clip, double LocalX, double Width) = Hit(Event);
            if (Clip is not null && LaneOf(Event) is { } Lane)
            {
                Point At = PointerIn(Event, Lane);
                if (OnTransitionHandle(Lane, Clip, At))
                {
                    Surface.Cursor = Cursors.SizeWE;
                    return;
                }

                if (Lane.KeysAt(Clip, At) is (_, { Count: > 0 }))
                {
                    Surface.Cursor = Cursors.Hand;
                    return;
                }
            }

            Surface.Cursor = Clip is null ? null
                : EdgeAt(LocalX, Width) == DragMode.Move ? Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? Cursors.ScrollWE : Cursors.Hand
                : Cursors.SizeWE;
            return;
        }

        if (Mode == DragMode.Pending)
        {
            if (Math.Abs(Position.X - Origin.X) < 4 && Math.Abs(Position.Y - Origin.Y) < 4)
            {
                return;
            }

            if (Pressed is null)
            {
                Mode = DragMode.Marquee;
            }
            else if (PressedModifiers.HasFlag(ModifierKeys.Control))
            {
                if (!ViewModel.Selection.Contains(Pressed))
                {
                    ViewModel.Select([Pressed], Pressed);
                }

                Items = ViewModel.Selection.Where(Clip => Clip.SourceLimit != double.MaxValue).Select(DragItem.Of).ToList();
                Mode = DragMode.Slip;
            }
            else
            {
                ViewModel.AddToSelection([Pressed]);
                Items = ViewModel.Selection.Select(DragItem.Of).ToList();
                Mode = DragMode.Move;
            }
        }

        if (Mode == DragMode.Marquee)
        {
            UpdateMarquee(Position);
            return;
        }

        double Delta = (Position.X - Origin.X) / ViewModel.PixelsPerSecond;
        IReadOnlyCollection<TimelineClip> Moving = Items.Select(Item => Item.Clip).Concat(Pairs.SelectMany(Pair => new[] { Pair.Left.Clip, Pair.Right.Clip })).ToList();
        double? SnapAt = null;
        if (Items.Count == 0 && Pairs.Count == 0)
        {
            return;
        }

        switch (Mode)
        {
            case DragMode.Move or DragMode.Swap:
            {
                DragItem Anchor = Items.First(Item => Item.Clip == Pressed || Pressed is null);
                double Start = Anchor.Start + Delta;
                double Length = Anchor.Clip.Duration;
                Track Lane = ViewModel.TrackOf(Anchor.Clip);
                double ByStart = ViewModel.Snap(Start, Moving, Lane);
                double ByEnd = ViewModel.Snap(Start + Length, Moving, Lane) - Length;
                bool StartSnaps = ByStart != Start;
                bool EndSnaps = ByEnd != Start;
                double Snapped = StartSnaps && (!EndSnaps || Math.Abs(ByStart - Start) <= Math.Abs(ByEnd - Start)) ? ByStart : ByEnd;
                SnapAt = Snapped != Start ? (Snapped == ByStart ? Snapped : Snapped + Length) : null;
                Delta = Math.Max(Snapped - Anchor.Start, -Items.Min(Item => Item.Start));
                foreach (DragItem Item in Items)
                {
                    Item.Clip.Start = Item.Start + Delta;
                }

                if (Mode == DragMode.Move && Items.Count == 1 + ViewModel.Partners(Anchor.Clip).Count() && TrackAt(Position) is { } Target)
                {
                    ViewModel.MoveToTrack(Anchor.Clip, Target);
                }

                if (Mode == DragMode.Move && ViewModel.SnapEnabled && ViewModel.Abut(Items.Select(Item => Item.Clip).ToList()) is var Nudge && Nudge != 0
                    && Items.Min(Item => Item.Clip.Start) + Nudge >= 0)
                {
                    foreach (DragItem Item in Items)
                    {
                        Item.Clip.Start += Nudge;
                    }

                    SnapAt = Nudge > 0 ? Anchor.Clip.Start : Anchor.Clip.End;
                }

                break;
            }
            case DragMode.TrimStart:
            case DragMode.RippleStart:
            {
                DragItem Anchor = Items.FirstOrDefault(Item => Item.Clip == Pressed) ?? Items[0];
                bool Ripple = Mode == DragMode.RippleStart;
                double Target = Ripple ? Anchor.Start + Delta : ViewModel.Stop(Anchor.Clip, ViewModel.Snap(Anchor.Start + Delta, Moving, ViewModel.TrackOf(Anchor.Clip)), true);
                SnapAt = Target != Anchor.Start + Delta ? Target : null;
                Delta = Target - Anchor.Start;
                foreach (DragItem Item in Items)
                {
                    Item.Reset();
                    double Lowest = Item.Clip.SourceLimit == double.MaxValue || Item.Clip.IsFrozen ? -Item.Start : Math.Max(-Item.Start, Item.Clip.Reverse ? -(Item.Clip.SourceLimit - Item.OutPoint) / Item.Clip.Speed : -Item.InPoint / Item.Clip.Speed);
                    Delta = Math.Clamp(Delta, Ripple ? Lowest + 0 : Lowest, Math.Max(Lowest, Item.Clip.Duration - Config.MinimumClipSeconds));
                }

                foreach (DragItem Item in Items)
                {
                    Item.Reset();
                    Item.Clip.TrimHead(Delta);
                    if (!Ripple)
                    {
                        Item.Clip.Start = Item.Start + Delta;
                    }
                }

                foreach (DragItem Follower in Followers)
                {
                    Follower.Clip.Start = Follower.Start - Delta;
                }

                break;
            }
            case DragMode.TrimEnd:
            case DragMode.RippleEnd:
            {
                DragItem Anchor = Items.FirstOrDefault(Item => Item.Clip == Pressed) ?? Items[0];
                Anchor.Reset();
                double End = Anchor.Clip.End;
                double Target = ViewModel.Snap(End + Delta, Moving, ViewModel.TrackOf(Anchor.Clip));
                Target = Mode == DragMode.TrimEnd ? ViewModel.Stop(Anchor.Clip, Target, false) : Target;
                SnapAt = Target != End + Delta ? Target : null;
                Delta = Target - End;
                foreach (DragItem Item in Items)
                {
                    Item.Reset();
                    double Highest = Item.Clip.SourceLimit == double.MaxValue || Item.Clip.IsFrozen ? double.MaxValue
                        : Item.Clip.Reverse ? Item.InPoint / Item.Clip.Speed : (Item.Clip.SourceLimit - Item.OutPoint) / Item.Clip.Speed;
                    Delta = Math.Clamp(Delta, Config.MinimumClipSeconds - Item.Clip.Duration, Math.Max(Config.MinimumClipSeconds - Item.Clip.Duration, Highest));
                }

                foreach (DragItem Item in Items)
                {
                    Item.Reset();
                    Item.Clip.TrimTail(-Delta);
                }

                foreach (DragItem Follower in Followers)
                {
                    Follower.Clip.Start = Follower.Start + Delta;
                }

                break;
            }
            case DragMode.Roll:
            {
                foreach ((DragItem Left, DragItem Right) in Pairs)
                {
                    Left.Reset();
                    Right.Reset();
                }

                if (Pairs.Count > 0)
                {
                    double Cut = Pairs[0].Left.Clip.End;
                    double Target = ViewModel.Snap(Cut + Delta, Moving);
                    SnapAt = Target != Cut + Delta ? Target : null;
                    Delta = Target - Cut;
                    foreach ((DragItem Left, DragItem Right) in Pairs)
                    {
                        Delta = ViewModel.Roll(Left.Clip, Right.Clip, Delta);
                        Left.Reset();
                        Right.Reset();
                    }

                    foreach ((DragItem Left, DragItem Right) in Pairs)
                    {
                        ViewModel.Roll(Left.Clip, Right.Clip, Delta);
                    }
                }

                break;
            }
            case DragMode.Slip:
                foreach (DragItem Item in Items)
                {
                    Item.Reset();
                    MainViewModel.SlipBy(Item.Clip, -Delta * Item.Clip.Speed);
                }

                ViewModel.Status = $"Slipping {Timecode.Short(Math.Abs(Delta))} {(Delta > 0 ? "earlier" : "later")} in the source";
                break;
            case DragMode.Slide:
                foreach (DragItem Item in Items.Concat(Followers))
                {
                    Item.Reset();
                }

                foreach (DragItem Item in Items)
                {
                    Delta = ViewModel.SlideBy(Item.Clip, Delta);
                    foreach (DragItem Other in Items.Concat(Followers))
                    {
                        Other.Reset();
                    }
                }

                foreach (DragItem Item in Items)
                {
                    ViewModel.SlideBy(Item.Clip, Delta);
                }

                break;
        }

        SnapLine.Visibility = SnapAt is null ? Visibility.Collapsed : Visibility.Visible;
        Canvas.SetLeft(SnapLine, (SnapAt ?? 0) * ViewModel.PixelsPerSecond);
        ViewModel.NotifyTimelineChanged();
    }

    private void SurfaceMouseUp(object Sender, MouseButtonEventArgs Event)
    {
        Point Position = PointerIn(Event, Surface);
        FinishKeys();
        switch (Mode)
        {
            case DragMode.Pending when Pressed is null:
                if (MarqueeBase.Count == 0)
                {
                    ViewModel.Select([], null);
                }

                ScrubTo(Position.X);
                break;
            case DragMode.Pending when PressedModifiers.HasFlag(ModifierKeys.Control):
                ViewModel.ToggleSelected(Pressed!);
                break;
            case DragMode.Pending:
                ViewModel.AddToSelection([Pressed!]);
                break;
            case DragMode.Swap when Pressed is not null:
                ViewModel.SwapInto(Pressed, Items.Select(Item => (Item.Clip, Item.Start)).ToList());
                break;
            case DragMode.Move when ViewModel.Magnetic:
                ViewModel.RippleMove(Items.Select(Item => (Item.Clip, Item.Start)).ToList());
                break;
            case DragMode.Move or DragMode.TrimStart or DragMode.TrimEnd:
                foreach (DragItem Item in Items)
                {
                    ViewModel.ResolveOverlaps(Item.Clip);
                }

                break;
        }

        Mode = DragMode.None;
        Items = [];
        Pairs = [];
        Followers = [];
        Pressed = null;
        MarqueeBox.Visibility = Visibility.Collapsed;
        SnapLine.Visibility = Visibility.Collapsed;
        Surface.ReleaseMouseCapture();
        ViewModel.NotifyTimelineChanged();
    }

    private void UpdateMarquee(Point Position)
    {
        Rect Area = new(Origin, Position);
        MarqueeBox.Visibility = Visibility.Visible;
        Canvas.SetLeft(MarqueeBox, Area.X);
        Canvas.SetTop(MarqueeBox, Area.Y);
        MarqueeBox.Width = Area.Width;
        MarqueeBox.Height = Area.Height;
        double From = Area.Left / ViewModel.PixelsPerSecond;
        double To = Area.Right / ViewModel.PixelsPerSecond;
        HashSet<TimelineClip> Caught = [.. MarqueeBase];
        foreach (Track Track in ViewModel.Project.Tracks)
        {
            if (Lanes.ItemContainerGenerator.ContainerFromItem(Track) is not FrameworkElement Lane)
            {
                continue;
            }

            double Top = Lane.TransformToAncestor(Surface).Transform(new Point()).Y;
            if (Top + Lane.ActualHeight < Area.Top || Top > Area.Bottom)
            {
                continue;
            }

            Caught.UnionWith(Track.Clips.Where(Clip => Clip.Start < To && Clip.End > From));
        }

        ViewModel.Select(Caught, null);
    }

    private IEnumerable<TimelineClip> Neighbours(TimelineClip Clip)
    {
        return new[] { Neighbour(Clip, true), Neighbour(Clip, false) }.OfType<TimelineClip>();
    }

    private TimelineClip? Neighbour(TimelineClip Clip, bool Before)
    {
        return ViewModel.TrackOf(Clip).Clips.FirstOrDefault(Other => Other != Clip && Math.Abs(Before ? Other.End - Clip.Start : Other.Start - Clip.End) < 0.001);
    }

    private void SurfaceDragOver(object Sender, DragEventArgs Event)
    {
        bool Accepts = Event.Data.GetDataPresent(typeof(MediaAsset)) || Event.Data.GetDataPresent(DataFormats.FileDrop) || Event.Data.GetDataPresent(typeof(EffectsPanel.Entry));
        Event.Effects = Accepts ? DragDropEffects.Copy : DragDropEffects.None;
        Event.Handled = true;
    }

    private async void SurfaceDrop(object Sender, DragEventArgs Event)
    {
        Event.Handled = true;
        Point Position = Event.GetPosition(Surface);
        double Start = ViewModel.Snap(Position.X / ViewModel.PixelsPerSecond, []);
        if (Event.Data.GetData(typeof(EffectsPanel.Entry)) is EffectsPanel.Entry Effect)
        {
            double Time = Position.X / ViewModel.PixelsPerSecond;
            List<TimelineClip> Under = TrackAt(Position)?.Clips.Where(Clip => Clip.Start <= Time && Clip.End > Time).ToList() ?? [];
            EffectsPanel.Apply(ViewModel, Effect, Under.Count > 0 && ViewModel.Selection.Contains(Under[0]) ? [.. ViewModel.Selection] : Under);
            return;
        }

        Track? Target = TrackAt(Position) ?? ViewModel.Project.Tracks.FirstOrDefault();
        if (Target is null)
        {
            return;
        }

        List<MediaAsset> Assets = [];
        if (Event.Data.GetData(MediaPoolPanel.ManyAssets) is List<MediaAsset> Many)
        {
            Assets.AddRange(Many);
        }
        else if (Event.Data.GetData(typeof(MediaAsset)) is MediaAsset Dragged)
        {
            Assets.Add(Dragged);
        }
        else if (Event.Data.GetData(DataFormats.FileDrop) is string[] Files)
        {
            IReadOnlyList<MediaAsset> Imported = await ((MainWindow)Window.GetWindow(this)).ImportPathsAsync(Files);
            Assets.AddRange(Imported);
        }

        foreach (MediaAsset Asset in Assets)
        {
            ViewModel.PlaceAsset(Asset, Target, Start);
            Start += Asset.Duration;
        }
    }

    private static DragMode EdgeAt(double X, double Width)
    {
        double Handle = Math.Min(Config.TrimHandlePixels, Width / 3);
        return X <= Handle ? DragMode.TrimStart : X >= Width - Handle ? DragMode.TrimEnd : DragMode.Move;
    }

    private (TimelineClip? Clip, double LocalX, double Width) Hit(MouseEventArgs Event)
    {
        DependencyObject? Node = Event.OriginalSource as DependencyObject;
        while (Node is not null and not ClipLane)
        {
            Node = Node is Visual ? VisualTreeHelper.GetParent(Node) : LogicalTreeHelper.GetParent(Node);
        }

        if (Node is not ClipLane Lane)
        {
            return (null, 0, 0);
        }

        double X = PointerIn(Event, Lane).X;
        if (Lane.ClipAt(X) is not { } Clip)
        {
            return (null, 0, 0);
        }

        Rect Area = Lane.Bounds(Clip);
        return (Clip, X - Area.X, Area.Width);
    }

    private void LaneMenuOpening(object Sender, ContextMenuEventArgs Event)
    {
        ClipLane Lane = (ClipLane)Sender;
        Point At = Mouse.GetPosition(Lane);
        if (Lane.ClipAt(At.X) is { } Clip && ViewModel.CanEdit(Clip))
        {
            if (Lane.KeysAt(Clip, At) is (_, { Count: > 0 } Keys))
            {
                Event.Handled = true;
                if (!Keys.All(ClipLane.Marked.Contains))
                {
                    Mark(Keys);
                }

                Open(Lane, KeyMenu(Clip));
                return;
            }

            if (Lane.TransitionBand(Clip) is { } Band && Band.Contains(At))
            {
                Event.Handled = true;
                ContextMenu Menu = new();
                FillTransitions(Menu.Items);
                Open(Lane, Menu);
                return;
            }
        }

        if (ViewModel.SelectedClip is null)
        {
            Event.Handled = true;
            return;
        }

        MenuItem Transitions = Lane.ContextMenu.Items.OfType<MenuItem>().First(Item => Item.Tag as string == "Transitions");
        Transitions.IsEnabled = ViewModel.SelectedClip.IsVisual;
        FillTransitions(Transitions.Items);
    }

    private static void Open(FrameworkElement Owner, ContextMenu Menu)
    {
        Menu.PlacementTarget = Owner;
        Menu.IsOpen = true;
    }

    private void FillTransitions(ItemCollection Items)
    {
        Items.Clear();
        foreach (TransitionKind Kind in Enum.GetValues<TransitionKind>())
        {
            MenuItem Item = new() { Header = Kind == TransitionKind.None ? "No transition" : EnumLabelConverter.Words(Kind), IsChecked = ViewModel.SelectedClip?.Transition == Kind };
            Item.Click += (_, _) => ViewModel.ApplyTransition(Kind);
            Items.Add(Item);
            if (Kind is TransitionKind.None or TransitionKind.SlideRight or TransitionKind.ClockWipe or TransitionKind.PushDown or TransitionKind.WhipRight)
            {
                Items.Add(new Separator());
            }
        }
    }

    private ContextMenu KeyMenu(TimelineClip Clip)
    {
        ContextMenu Menu = new();
        foreach ((KeyEasing Easing, string Name, string Hint) in GraphView.Easings)
        {
            MenuItem Item = new() { Header = Name, ToolTip = $"{Hint}. Applies from these keyframes to the next ones.", IsChecked = ClipLane.Marked.Count > 0 && ClipLane.Marked.All(Key => Key.Easing == Easing) };
            Item.Click += (_, _) =>
            {
                List<(PropertyKeyframe Old, PropertyKeyframe New)> Changes = ClipLane.Marked.Where(Clip.Animation.Contains).Select(Key => (Key, Key with { Easing = Easing })).ToList();
                ViewModel.Checkpoint(() => ViewModel.SetKeyframes(Changes));
                ViewModel.NotifyAnimation();
                Mark(Changes.Select(Pair => Pair.New).ToList());
            };
            Menu.Items.Add(Item);
        }

        Menu.Items.Add(new Separator());
        double Time = ClipLane.Marked.Select(Key => Key.Time).DefaultIfEmpty().Min();
        MenuItem Jump = new() { Header = "Move the playhead here" };
        Jump.Click += (_, _) => ViewModel.PlayheadSeconds = Clip.Start + Time;
        MenuItem Graph = new() { Header = "Open in the graph editor", InputGestureText = "Shift+F3" };
        Graph.Click += (_, _) => ((MainWindow)Window.GetWindow(this)).ShowGraphEditor();
        MenuItem Remove = new() { Header = "Delete keyframes", InputGestureText = "Del" };
        Remove.Click += (_, _) => ViewModel.DeleteKeyframes();
        Menu.Items.Add(Jump);
        Menu.Items.Add(Graph);
        Menu.Items.Add(Remove);
        return Menu;
    }

    private Track? TrackAt(Point Position)
    {
        foreach (Track Track in ViewModel.Project.Tracks)
        {
            if (Lanes.ItemContainerGenerator.ContainerFromItem(Track) is FrameworkElement Lane)
            {
                double Top = Lane.TransformToAncestor(Surface).Transform(new Point()).Y;
                if (Position.Y >= Top && Position.Y < Top + Lane.ActualHeight)
                {
                    return Track;
                }
            }
        }

        return null;
    }

    private void UndoClick(object Sender, RoutedEventArgs Event) => ViewModel.Undo();

    private void RedoClick(object Sender, RoutedEventArgs Event) => ViewModel.Redo();

    private void SplitClick(object Sender, RoutedEventArgs Event) => ViewModel.Split();

    private void DuplicateClick(object Sender, RoutedEventArgs Event) => ViewModel.DuplicateSelected();

    private void DeleteClick(object Sender, RoutedEventArgs Event) => ViewModel.DeleteSelected(false);

    private void RippleDeleteClick(object Sender, RoutedEventArgs Event) => ViewModel.DeleteSelected(true);

    private void UnlinkClick(object Sender, RoutedEventArgs Event) => ViewModel.Unlink();

    private void CutClick(object Sender, RoutedEventArgs Event) => ViewModel.CutSelection();

    private void CopyClick(object Sender, RoutedEventArgs Event) => ViewModel.CopySelection();

    private void PasteClick(object Sender, RoutedEventArgs Event) => ViewModel.PasteClips(false);

    private void SpeedClick(object Sender, RoutedEventArgs Event) => ViewModel.SetSpeed(double.Parse((string)((FrameworkElement)Sender).Tag, System.Globalization.CultureInfo.InvariantCulture));

    private void ReverseClick(object Sender, RoutedEventArgs Event) => ViewModel.ToggleReverse();

    private void FreezeClick(object Sender, RoutedEventArgs Event) => ViewModel.AddFreezeFrame();

    private void NestClick(object Sender, RoutedEventArgs Event) => ViewModel.NestSelection();

    private void OpenCompoundClick(object Sender, RoutedEventArgs Event) => ViewModel.OpenSelectedCompound();

    private void BreakApartClick(object Sender, RoutedEventArgs Event) => ViewModel.BreakApart();

    private void AddTextClick(object Sender, RoutedEventArgs Event) => ViewModel.AddText();

    private void AddMarkerClick(object Sender, RoutedEventArgs Event) => ViewModel.AddMarker();

    private void SetRangeInClick(object Sender, RoutedEventArgs Event) => ViewModel.SetRangeIn();

    private void SetRangeOutClick(object Sender, RoutedEventArgs Event) => ViewModel.SetRangeOut();

    private void AddVideoTrackClick(object Sender, RoutedEventArgs Event) => ViewModel.Checkpoint(() => ViewModel.AddTrack(TrackKind.Video));

    private void AddAudioTrackClick(object Sender, RoutedEventArgs Event) => ViewModel.Checkpoint(() => ViewModel.AddTrack(TrackKind.Audio));

    private void DeleteTrackClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is Track Track)
        {
            ViewModel.DeleteTrack(Track);
        }
    }

    private void CommandItemClick(object Sender, RoutedEventArgs Event)
    {
        if (Sender is FrameworkElement { Tag: string Id } && Window.GetWindow(this) is MainWindow Main && Main.Commands.Find(Id) is { } Command)
        {
            Command.Run();
        }
    }

    private void TrackTargetClick(object Sender, RoutedEventArgs Event)
    {
        if (Sender is FrameworkElement { DataContext: Track Track })
        {
            ViewModel.SetTarget(Track);
        }
    }

    private void DuckTrackClick(object Sender, RoutedEventArgs Event)
    {
        if (Sender is FrameworkElement { DataContext: Track Track })
        {
            ViewModel.ToggleDuck(Track);
        }
    }

    private void DuckDepthClick(object Sender, RoutedEventArgs Event)
    {
        if (Sender is FrameworkElement { DataContext: Track Track, Tag: string Depth })
        {
            ViewModel.SetDuckDepth(Track, double.Parse(Depth, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private void BounceTrackClick(object Sender, RoutedEventArgs Event)
    {
        if (Sender is FrameworkElement { DataContext: Track Track } && Window.GetWindow(this) is MainWindow Main)
        {
            _ = Main.BounceAsync(Track);
        }
    }

    private void TrackLockClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is Track Track)
        {
            ViewModel.SyncGroup(Track);
        }

        ViewModel.NotifyTrackLockChanged();
    }

    private void TrackToggleClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is Track Track)
        {
            ViewModel.SyncGroup(Track);
        }
    }

    private void SelectTrackClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is Track Track)
        {
            ViewModel.SelectTrack(Track);
        }
    }

    private void CaptionTrackClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is Track Track)
        {
            ViewModel.ToggleCaptionTrack(Track);
        }
    }

    private void GroupTrackClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is Track Track)
        {
            ViewModel.GroupWithNext(Track);
        }
    }

    private void UngroupTrackClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is Track Track)
        {
            ViewModel.Ungroup(Track);
        }
    }

    private bool Picking;

    private void TimelineChanged(object Sender, SelectionChangedEventArgs Event)
    {
        if (!Picking && TimelineBox.SelectedItem is TimelineEntry { IsOpen: false } Entry)
        {
            ViewModel.OpenSequence(Entry.Id);
        }
    }

    public void ShowOpenTimeline()
    {
        Picking = true;
        TimelineBox.SelectedIndex = 0;
        Picking = false;
    }

    private void NewTimelineClick(object Sender, RoutedEventArgs Event) => ViewModel.NewTimeline();

    private void FitClick(object Sender, RoutedEventArgs Event) => ViewModel.SetFit(Enum.Parse<FitMode>((string)((FrameworkElement)Sender).Tag));

    private void ZoomInClick(object Sender, RoutedEventArgs Event) => ZoomBy(1.5);

    private void ZoomOutClick(object Sender, RoutedEventArgs Event) => ZoomBy(1 / 1.5);

    private void ZoomFitClick(object Sender, RoutedEventArgs Event) => ZoomToFit();

    public void FocusSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    private void SearchKeyDown(object Sender, KeyEventArgs Event)
    {
        if (Event.Key == Key.Enter)
        {
            ViewModel.FindNext(Search.Text);
            Event.Handled = true;
        }
        else if (Event.Key == Key.Escape)
        {
            Keyboard.ClearFocus();
            Event.Handled = true;
        }
    }
}
