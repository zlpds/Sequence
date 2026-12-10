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
        Move,
        TrimStart,
        TrimEnd,
        Scrub
    }

    private sealed record DragItem(TimelineClip Clip, double Start, double InPoint, double OutPoint);

    private DragMode Mode;
    private Point Origin;
    private List<DragItem> Items = [];

    public TimelineView()
    {
        InitializeComponent();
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
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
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
        ScrubTo(Event.GetPosition(Ruler).X + TrackScroll.HorizontalOffset);
    }

    private void RulerMouseMove(object Sender, MouseEventArgs Event)
    {
        if (Ruler.IsMouseCaptured)
        {
            ScrubTo(Event.GetPosition(Ruler).X + TrackScroll.HorizontalOffset);
        }
    }

    private void RulerMouseUp(object Sender, MouseButtonEventArgs Event)
    {
        Ruler.ReleaseMouseCapture();
    }

    private void ScrubTo(double X)
    {
        ViewModel.PlayheadSeconds = Math.Max(0, X / ViewModel.PixelsPerSecond);
    }

    private void SurfaceMouseDown(object Sender, MouseButtonEventArgs Event)
    {
        Origin = Event.GetPosition(Surface);
        (TimelineClip? Clip, FrameworkElement? Element) = ClipFrom(Event.OriginalSource);
        if (Clip is null || Element is null)
        {
            ViewModel.SelectedClip = null;
            Mode = DragMode.Scrub;
            ScrubTo(Origin.X);
            Surface.CaptureMouse();
            return;
        }

        ViewModel.SelectedClip = Clip;
        if (!ViewModel.CanEdit(Clip))
        {
            ViewModel.Status = $"Unlock {ViewModel.TrackOf(Clip).Name} to edit this clip";
            return;
        }

        IEnumerable<TimelineClip> Group = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) ? [Clip] : ViewModel.Partners(Clip).Prepend(Clip);
        if (Group.Any(Item => !ViewModel.CanEdit(Item)))
        {
            ViewModel.Status = "Unlock the linked tracks before moving this clip";
            return;
        }

        Items = Group.Select(Item => new DragItem(Item, Item.Start, Item.InPoint, Item.OutPoint)).ToList();
        Mode = EdgeAt(Event.GetPosition(Element).X, Element.ActualWidth);
        Surface.CaptureMouse();
        Event.Handled = true;
    }

    private void SurfaceRightButtonDown(object Sender, MouseButtonEventArgs Event)
    {
        if (ClipFrom(Event.OriginalSource).Item1 is { } Clip)
        {
            ViewModel.SelectedClip = Clip;
        }
    }

    private void SurfaceMouseMove(object Sender, MouseEventArgs Event)
    {
        Point Position = Event.GetPosition(Surface);
        if (Mode == DragMode.None)
        {
            (TimelineClip? Clip, FrameworkElement? Element) = ClipFrom(Event.OriginalSource);
            Surface.Cursor = Clip is null || Element is null ? null
                : EdgeAt(Event.GetPosition(Element).X, Element.ActualWidth) == DragMode.Move ? Cursors.Hand
                : Cursors.SizeWE;
            return;
        }

        if (Mode == DragMode.Scrub)
        {
            ScrubTo(Position.X);
            return;
        }

        double Delta = (Position.X - Origin.X) / ViewModel.PixelsPerSecond;
        IReadOnlyCollection<TimelineClip> Moving = Items.Select(Item => Item.Clip).ToList();
        DragItem Anchor = Items[0];
        double? SnapAt = null;

        if (Mode == DragMode.Move)
        {
            double Start = Anchor.Start + Delta;
            double Duration = Anchor.OutPoint - Anchor.InPoint;
            double ByStart = ViewModel.Snap(Start, Moving);
            double ByEnd = ViewModel.Snap(Start + Duration, Moving) - Duration;
            double Snapped = Math.Abs(ByStart - Start) <= Math.Abs(ByEnd - Start) ? ByStart : ByEnd;
            SnapAt = Snapped != Start ? (Snapped == ByStart ? Snapped : Snapped + Duration) : null;
            Delta = Math.Max(Snapped - Anchor.Start, -Items.Min(Item => Item.Start));
            foreach (DragItem Item in Items)
            {
                Item.Clip.Start = Item.Start + Delta;
            }

            if (TrackAt(Position) is { } Target)
            {
                ViewModel.MoveToTrack(Anchor.Clip, Target);
            }
        }
        else if (Mode == DragMode.TrimStart)
        {
            double Target = ViewModel.Snap(Anchor.Start + Delta, Moving);
            SnapAt = Target != Anchor.Start + Delta ? Target : null;
            Delta = Target - Anchor.Start;
            foreach (DragItem Item in Items)
            {
                bool Unbounded = Item.Clip.SourceLimit == double.MaxValue;
                double Lowest = Math.Max(-Item.Start, Unbounded ? double.MinValue : -Item.InPoint);
                double Highest = Item.OutPoint - Item.InPoint - Config.MinimumClipSeconds;
                Delta = Math.Clamp(Delta, Lowest, Highest);
            }

            foreach (DragItem Item in Items)
            {
                Item.Clip.Start = Item.Start + Delta;
                if (Item.Clip.SourceLimit == double.MaxValue)
                {
                    Item.Clip.OutPoint = Item.OutPoint - Delta;
                }
                else
                {
                    Item.Clip.InPoint = Item.InPoint + Delta;
                }
            }
        }
        else if (Mode == DragMode.TrimEnd)
        {
            double End = Anchor.Start + Anchor.OutPoint - Anchor.InPoint;
            double Target = ViewModel.Snap(End + Delta, Moving);
            SnapAt = Target != End + Delta ? Target : null;
            Delta = Target - End;
            foreach (DragItem Item in Items)
            {
                Delta = Math.Clamp(Delta, Item.InPoint + Config.MinimumClipSeconds - Item.OutPoint, Item.Clip.SourceLimit - Item.OutPoint);
            }

            foreach (DragItem Item in Items)
            {
                Item.Clip.OutPoint = Item.OutPoint + Delta;
            }
        }

        SnapLine.Visibility = SnapAt is null ? Visibility.Collapsed : Visibility.Visible;
        Canvas.SetLeft(SnapLine, (SnapAt ?? 0) * ViewModel.PixelsPerSecond);
        ViewModel.NotifyTimelineChanged();
    }

    private void SurfaceMouseUp(object Sender, MouseButtonEventArgs Event)
    {
        if (Mode is DragMode.Move or DragMode.TrimStart or DragMode.TrimEnd)
        {
            foreach (DragItem Item in Items)
            {
                ViewModel.ResolveOverlaps(Item.Clip);
            }
        }

        Mode = DragMode.None;
        Items = [];
        SnapLine.Visibility = Visibility.Collapsed;
        Surface.ReleaseMouseCapture();
    }

    private void SurfaceDragOver(object Sender, DragEventArgs Event)
    {
        bool Accepts = Event.Data.GetDataPresent(typeof(MediaAsset)) || Event.Data.GetDataPresent(DataFormats.FileDrop);
        Event.Effects = Accepts ? DragDropEffects.Copy : DragDropEffects.None;
        Event.Handled = true;
    }

    private async void SurfaceDrop(object Sender, DragEventArgs Event)
    {
        Event.Handled = true;
        Point Position = Event.GetPosition(Surface);
        double Start = ViewModel.Snap(Position.X / ViewModel.PixelsPerSecond, []);
        Track? Target = TrackAt(Position) ?? ViewModel.Project.Tracks.FirstOrDefault();
        if (Target is null)
        {
            return;
        }

        List<MediaAsset> Assets = [];
        if (Event.Data.GetData(typeof(MediaAsset)) is MediaAsset Dragged)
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

    private static (TimelineClip?, FrameworkElement?) ClipFrom(object Source)
    {
        DependencyObject? Node = Source as DependencyObject;
        FrameworkElement? Found = null;
        while (Node is not null)
        {
            if (Node is FrameworkElement { DataContext: TimelineClip } Element)
            {
                Found = Element;
            }
            else if (Found is not null)
            {
                break;
            }

            Node = Node is Visual ? VisualTreeHelper.GetParent(Node) : LogicalTreeHelper.GetParent(Node);
        }

        return (Found?.DataContext as TimelineClip, Found);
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

    private void TrackLockClick(object Sender, RoutedEventArgs Event) => ViewModel.NotifyTrackLockChanged();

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
