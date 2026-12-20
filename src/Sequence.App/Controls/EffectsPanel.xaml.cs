using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public partial class EffectsPanel : UserControl
{
    internal const string EffectFormat = "SequenceEffect";
    internal const string TransitionFormat = "SequenceTransition";

    public sealed record Entry(string Name, string Description, string Group, string Glyph, string? Effect, TransitionKind? Transition, TextReveal? Motion = null, bool Exit = false);

    private static readonly Dictionary<TextReveal, string> Motions = new()
    {
        [TextReveal.Typewriter] = "Types the title out one letter at a time",
        [TextReveal.Pop] = "Each word pops up with a little overshoot",
        [TextReveal.Rise] = "Letters float up into place",
        [TextReveal.Fade] = "Words fade in one after another",
        [TextReveal.Drop] = "Letters fall into place from above",
        [TextReveal.Slide] = "Words slide in from the left",
        [TextReveal.Bounce] = "Letters drop in and bounce",
        [TextReveal.Stamp] = "Words slam down from large to normal size",
        [TextReveal.Flicker] = "Letters flicker on like a faulty sign",
        [TextReveal.Wave] = "Letters bob up and down for as long as the title is on screen"
    };

    private Point? PressPoint;

    public EffectsPanel()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Fill();
            }
        };
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    public static List<Entry> Catalog() =>
    [
        .. EffectCatalog.All.Where(Definition => !Definition.IsAudio).Select(Definition => new Entry(Definition.Name, Definition.Description, Definition.Group.Length > 0 ? Definition.Group : "Picture", "\uE790", Definition.Kind, null)),
        .. Motions.Select(Item => new Entry(Item.Key == TextReveal.Wave ? "Wave" : $"{EnumLabelConverter.Words(Item.Key)} in", Item.Value, "Text animations", "\uE8D2", null, null, Item.Key)),
        .. Motions.Keys.Where(Motion => Motion != TextReveal.Wave).Select(Motion => new Entry($"{EnumLabelConverter.Words(Motion)} out", "Plays backwards as the title leaves", "Text animations", "\uE8D2", null, null, Motion, true)),
        .. Enum.GetValues<TransitionKind>().Where(Kind => Kind != TransitionKind.None).Select(Kind => new Entry(EnumLabelConverter.Words(Kind), "Plays into this clip from the one before it", "Transitions", "\uE8AB", null, Kind)),
        .. EffectCatalog.All.Where(Definition => Definition.IsAudio).Select(Definition => new Entry(Definition.Name, Definition.Description, "Sound", "\uE8D6", Definition.Kind, null))
    ];

    private void Fill()
    {
        string Query = Search.Text.Trim();
        Hint.Visibility = Query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListCollectionView View = new(Catalog().Where(Item => Query.Length == 0 || Item.Name.Contains(Query, StringComparison.OrdinalIgnoreCase)
            || Item.Description.Contains(Query, StringComparison.OrdinalIgnoreCase) || Item.Group.Contains(Query, StringComparison.OrdinalIgnoreCase)).ToList());
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Entry.Group)));
        Items.ItemsSource = View;
    }

    private void SearchChanged(object Sender, TextChangedEventArgs Event) => Fill();

    internal static void Apply(MainViewModel ViewModel, Entry Item, IReadOnlyCollection<TimelineClip> Clips)
    {
        if (Item.Effect is { } Kind)
        {
            ViewModel.ApplyEffect(Kind, Clips);
        }
        else if (Item.Motion is { } Motion)
        {
            ViewModel.ApplyTextMotion(Motion, Item.Exit, Clips);
        }
        else if (Item.Transition is { } Transition)
        {
            ViewModel.Select(Clips, Clips.FirstOrDefault());
            ViewModel.ApplyTransition(Transition);
        }
    }

    private void ItemsDoubleClick(object Sender, MouseButtonEventArgs Event)
    {
        if (Items.SelectedItem is Entry Item)
        {
            Apply(ViewModel, Item, ViewModel.Selection.ToList());
        }
    }

    private void ItemsKeyDown(object Sender, KeyEventArgs Event)
    {
        if (Event.Key == Key.Enter && Items.SelectedItem is Entry Item)
        {
            Apply(ViewModel, Item, ViewModel.Selection.ToList());
            Event.Handled = true;
        }
    }

    private void ItemsMouseDown(object Sender, MouseButtonEventArgs Event) => PressPoint = Event.GetPosition(Items);

    private void ItemsMouseMove(object Sender, MouseEventArgs Event)
    {
        if (PressPoint is not { } Start || Event.LeftButton != MouseButtonState.Pressed)
        {
            PressPoint = null;
            return;
        }

        Vector Moved = Event.GetPosition(Items) - Start;
        if (Math.Abs(Moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(Moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        PressPoint = null;
        if ((Event.OriginalSource as FrameworkElement)?.DataContext is Entry Item)
        {
            DragDrop.DoDragDrop(Items, new DataObject(typeof(Entry), Item), DragDropEffects.Copy);
        }
    }
}
