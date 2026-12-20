using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Controls;

public partial class MediaPoolPanel : UserControl
{
    internal const string ManyAssets = "SequenceAssets";
    private Point? PressPoint;

    public MediaPoolPanel()
    {
        InitializeComponent();
    }

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private void TabChanged(object Sender, RoutedEventArgs Event)
    {
        if (Effects is null)
        {
            return;
        }

        bool Media = MediaTab.IsChecked == true;
        foreach (UIElement Child in Header.Children.Cast<UIElement>().Where(Child => DockPanel.GetDock(Child) == Dock.Right).Append(Count))
        {
            Child.Visibility = Media ? Visibility.Visible : Visibility.Collapsed;
        }

        Effects.Visibility = Media ? Visibility.Collapsed : Visibility.Visible;
    }

    private List<MediaAsset> Chosen => [.. Assets.SelectedItems.OfType<MediaAsset>()];

    private void ImportClick(object Sender, RoutedEventArgs Event) => ((MainWindow)Window.GetWindow(this)).ImportFromDialog();

    private void RelinkClick(object Sender, RoutedEventArgs Event)
    {
        if (((FrameworkElement)Sender).DataContext is MediaAsset Asset)
        {
            ViewModel.SelectedAsset = Asset;
        }

        ((MainWindow)Window.GetWindow(this)).RelinkSelectedMedia();
    }

    private void NewBinClick(object Sender, RoutedEventArgs Event)
    {
        if (PromptWindow.AskText(Window.GetWindow(this), "New bin", ViewModel.InBin ? $"Inside {ViewModel.BinTrail}" : "", "New bin", "Make bin") is { } Name)
        {
            ViewModel.NewBin(Name);
        }
    }

    private void ViewChanged(object Sender, RoutedEventArgs Event)
    {
        bool List = ListToggle.IsChecked == true;
        Assets.ItemsPanel = (ItemsPanelTemplate)FindResource(List ? "RowPanel" : "TilePanel");
        Assets.ItemTemplate = (DataTemplate)FindResource(List ? "Row" : "Tile");
    }

    private void SortClick(object Sender, RoutedEventArgs Event) => ViewModel.SortMedia((string)((FrameworkElement)Sender).Tag);

    private void UpClick(object Sender, RoutedEventArgs Event) => ViewModel.CurrentBin = MainViewModel.ParentOf(ViewModel.CurrentBin);

    private static string BinOf(object Sender) => ((BinEntry)((FrameworkElement)Sender).DataContext).Path;

    private void BinMouseDown(object Sender, MouseButtonEventArgs Event)
    {
        if (Event.ClickCount == 2)
        {
            ViewModel.CurrentBin = BinOf(Sender);
            Event.Handled = true;
        }
    }

    private void BinOpenClick(object Sender, RoutedEventArgs Event) => ViewModel.CurrentBin = BinOf(Sender);

    private void BinRenameClick(object Sender, RoutedEventArgs Event)
    {
        BinEntry Bin = (BinEntry)((FrameworkElement)Sender).DataContext;
        if (PromptWindow.AskText(Window.GetWindow(this), "Rename bin", "", Bin.Name, "Rename") is { } Name)
        {
            ViewModel.RenameBin(Bin.Path, Name);
        }
    }

    private void BinDeleteClick(object Sender, RoutedEventArgs Event) => ViewModel.DeleteBin(BinOf(Sender));

    private static List<MediaAsset> Dropped(DragEventArgs Event) =>
        Event.Data.GetData(ManyAssets) is List<MediaAsset> Many ? Many : Event.Data.GetData(typeof(MediaAsset)) is MediaAsset One ? [One] : [];

    private void BinDragOver(object Sender, DragEventArgs Event)
    {
        Event.Effects = Dropped(Event).Count > 0 ? DragDropEffects.Move : DragDropEffects.None;
        Event.Handled = true;
    }

    private void BinDrop(object Sender, DragEventArgs Event)
    {
        ViewModel.MoveToBin(Dropped(Event), BinOf(Sender));
        Event.Handled = true;
    }

    private void UpDrop(object Sender, DragEventArgs Event)
    {
        ViewModel.MoveToBin(Dropped(Event), MainViewModel.ParentOf(ViewModel.CurrentBin));
        Event.Handled = true;
    }

    private void AssetsDoubleClick(object Sender, MouseButtonEventArgs Event)
    {
        if (ViewModel.SelectedAsset is { } Asset)
        {
            ViewModel.AppendAsset(Asset);
        }
    }

    private void AssetsKeyDown(object Sender, KeyEventArgs Event)
    {
        if (Event.Key == Key.Back && ViewModel.InBin)
        {
            ViewModel.CurrentBin = MainViewModel.ParentOf(ViewModel.CurrentBin);
            Event.Handled = true;
        }
    }

    private void AssetsMouseDown(object Sender, MouseButtonEventArgs Event)
    {
        PressPoint = Event.GetPosition(Assets);
    }

    private void AssetsMouseMove(object Sender, MouseEventArgs Event)
    {
        if (PressPoint is not { } Start || Event.LeftButton != MouseButtonState.Pressed)
        {
            PressPoint = null;
            return;
        }

        Vector Moved = Event.GetPosition(Assets) - Start;
        if (Math.Abs(Moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(Moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        PressPoint = null;
        if ((Event.OriginalSource as FrameworkElement)?.DataContext is MediaAsset Asset)
        {
            DataObject Data = new(typeof(MediaAsset), Asset);
            Data.SetData(ManyAssets, Assets.SelectedItems.Contains(Asset) ? Chosen : [Asset]);
            DragDrop.DoDragDrop(Assets, Data, DragDropEffects.Copy | DragDropEffects.Move);
        }
    }

    private void AssetsMenuOpening(object Sender, ContextMenuEventArgs Event)
    {
        List<MediaAsset> Picked = Chosen;
        ContextMenu Menu = Assets.ContextMenu;
        Menu.Items.Clear();
        if (Picked.Count == 0)
        {
            Menu.Items.Add(Item("New bin…", () => NewBinClick(this, new RoutedEventArgs())));
            Menu.Items.Add(Item("Import media…", () => ImportClick(this, new RoutedEventArgs())));
            return;
        }

        MediaAsset First = Picked[0];
        Menu.Items.Add(Item("Add to the end of the timeline", () => Picked.ForEach(ViewModel.AppendAsset)));
        Menu.Items.Add(Item("Make a subclip from the in and out", () => ViewModel.MakeSubclip(First), Picked.Count == 1 && First.Kind != MediaKind.Image));
        Menu.Items.Add(new Separator());

        MenuItem Move = new() { Header = "Move to bin" };
        Move.Items.Add(Item("Top level", () => ViewModel.MoveToBin(Picked, ""), Picked.Any(Asset => Asset.Bin.Length > 0)));
        foreach (string Bin in ViewModel.Project.Bins.Order(StringComparer.CurrentCultureIgnoreCase))
        {
            Move.Items.Add(Item(Bin.Replace("/", "  ›  "), () => ViewModel.MoveToBin(Picked, Bin), Picked.Any(Asset => Asset.Bin != Bin)));
        }

        Move.Items.Add(new Separator());
        Move.Items.Add(Item("New bin…", () =>
        {
            if (PromptWindow.AskText(Window.GetWindow(this), "Move to a new bin", "", "New bin", "Move") is { Length: > 0 } Name)
            {
                ViewModel.MoveToBin(Picked, ViewModel.InBin ? $"{ViewModel.CurrentBin}/{Name.Replace('/', '-')}" : Name.Replace('/', '-'));
            }
        }));
        Menu.Items.Add(Move);

        MenuItem Labels = new() { Header = "Label" };
        Labels.Items.Add(Item("None", () => ViewModel.SetLabel(Picked, "")));
        foreach ((string Name, string Color) in Config.LabelColors)
        {
            MenuItem Choice = Item(Name, () => ViewModel.SetLabel(Picked, Name));
            Choice.IsChecked = Picked.All(Asset => Asset.Label == Name);
            Choice.Icon = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = LabelBrushConverter.Of(Name) };
            Labels.Items.Add(Choice);
        }

        Menu.Items.Add(Labels);
        MenuItem Favorite = Item("Favourite", () => ViewModel.ToggleFavorite(Picked));
        Favorite.IsChecked = Picked.All(Asset => Asset.Favorite);
        Menu.Items.Add(Favorite);
        Menu.Items.Add(Item("Notes…", () =>
        {
            if (PromptWindow.AskText(Window.GetWindow(this), $"Notes on {First.Name}", "Notes are searchable and show when you hover the clip.", First.Notes, "Save", true) is { } Notes)
            {
                ViewModel.SetNotes(First, Notes);
            }
        }, Picked.Count == 1));
        Menu.Items.Add(Item("Rename…", () =>
        {
            if (PromptWindow.AskText(Window.GetWindow(this), "Rename", "", First.Name, "Rename") is { } Name)
            {
                ViewModel.RenameAsset(First, Name);
            }
        }, Picked.Count == 1));
        Menu.Items.Add(new Separator());
        Menu.Items.Add(Item("Relink…", () => ((MainWindow)Window.GetWindow(this)).RelinkSelectedMedia(), Picked.Count == 1));
    }

    private static MenuItem Item(string Header, Action Run, bool Enabled = true)
    {
        MenuItem Entry = new() { Header = Header, IsEnabled = Enabled };
        Entry.Click += (_, _) => Run();
        return Entry;
    }
}
