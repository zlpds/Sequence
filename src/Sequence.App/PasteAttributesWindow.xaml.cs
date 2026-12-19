using System.Windows;
using Sequence.App.Controls;
using Sequence.App.ViewModels;

namespace Sequence.App;

public partial class PasteAttributesWindow : Window
{
    public sealed class Choice(PasteGroup Group)
    {
        public PasteGroup Group { get; } = Group;
        public string Label => Group switch
        {
            PasteGroup.Effects => "Effects and grade",
            PasteGroup.Sound => "Sound settings",
            PasteGroup.Text => "Text style",
            _ => EnumLabelConverter.Words(Group)
        };
        public bool Picked { get; set; } = Remembered.Contains(Group);
    }

    private static HashSet<PasteGroup> Remembered = [PasteGroup.Transform, PasteGroup.Effects, PasteGroup.Masks, PasteGroup.Compositing];
    private readonly List<Choice> Items = Enum.GetValues<PasteGroup>().Select(Group => new Choice(Group)).ToList();
    private bool Pasted;

    private PasteAttributesWindow()
    {
        InitializeComponent();
        Choices.ItemsSource = Items;
    }

    public static IReadOnlyCollection<PasteGroup>? Ask(Window Owner)
    {
        PasteAttributesWindow Window = new() { Owner = Owner };
        Window.ShowDialog();
        if (!Window.Pasted)
        {
            return null;
        }

        Remembered = [.. Window.Items.Where(Item => Item.Picked).Select(Item => Item.Group)];
        return Remembered;
    }

    private void PasteClick(object Sender, RoutedEventArgs Event)
    {
        Pasted = true;
        Close();
    }
}
