using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public sealed class RulerTicks : FrameworkElement
{
    public static readonly DependencyProperty MarksProperty = DependencyProperty.Register(nameof(Marks), typeof(IEnumerable<RulerMark>), typeof(RulerTicks),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (Owner, Change) => ((RulerTicks)Owner).Attach(Change.OldValue, Change.NewValue)));

    private readonly Dictionary<string, Drawing> Labels = [];
    private Brush? LabelInk;
    private bool Pending;

    public IEnumerable<RulerMark>? Marks { get => (IEnumerable<RulerMark>?)GetValue(MarksProperty); set => SetValue(MarksProperty, value); }

    protected override void OnRender(DrawingContext Context)
    {
        if (Marks is null)
        {
            return;
        }

        Brush Tick = TryFindResource("TextDimBrush") as Brush ?? Brushes.Gray;
        Brush Ink = TryFindResource("TextMutedBrush") as Brush ?? Brushes.Gray;
        Typeface Face = new(TryFindResource("MonoFont") as FontFamily ?? new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double Scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (RulerMark Mark in Marks)
        {
            Context.DrawRectangle(Tick, null, Mark.IsMajor ? new Rect(Mark.X, 0, 1, 25) : new Rect(Mark.X, 20, 1, 5));
            if (Mark.Label.Length > 0)
            {
                if (Ink != LabelInk)
                {
                    Labels.Clear();
                    LabelInk = Ink;
                }

                if (!Labels.TryGetValue(Mark.Label, out Drawing? Picture))
                {
                    DrawingGroup Group = new();
                    using (DrawingContext Recorder = Group.Open())
                    {
                        Recorder.DrawText(new FormattedText(Mark.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 10, Ink, Scale), new Point());
                    }

                    Group.Freeze();
                    if (Labels.Count > 1000)
                    {
                        Labels.Clear();
                    }

                    Labels[Mark.Label] = Picture = Group;
                }

                Context.PushTransform(new TranslateTransform(Mark.X + 4, 3));
                Context.DrawDrawing(Picture);
                Context.Pop();
            }
        }
    }

    private void Attach(object? Old, object? New)
    {
        if (Old is INotifyCollectionChanged Previous)
        {
            Previous.CollectionChanged -= Changed;
        }

        if (New is INotifyCollectionChanged Next)
        {
            Next.CollectionChanged += Changed;
        }
    }

    private void Changed(object? Sender, NotifyCollectionChangedEventArgs Event)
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
