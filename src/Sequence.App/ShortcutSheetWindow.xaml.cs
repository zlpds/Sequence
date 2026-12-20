using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sequence.App.Controls;
using Sequence.App.Services;

namespace Sequence.App;

public partial class ShortcutSheetWindow : Window
{
    private readonly ShortcutSheet Sheet;

    public ShortcutSheetWindow(CommandTable Commands)
    {
        InitializeComponent();
        Sheet = new ShortcutSheet(Commands, Commands.Preset);
        Holder.Content = Sheet;
    }

    public static void Save(ShortcutSheet Sheet, string FilePath, double Scale = 2)
    {
        Sheet.Measure(new Size(Sheet.Width, Sheet.Height));
        Sheet.Arrange(new Rect(0, 0, Sheet.Width, Sheet.Height));
        RenderTargetBitmap Bitmap = new((int)(Sheet.Width * Scale), (int)(Sheet.Height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        Bitmap.Render(Sheet);
        PngBitmapEncoder Encoder = new();
        Encoder.Frames.Add(BitmapFrame.Create(Bitmap));
        using FileStream Stream = File.Create(FilePath);
        Encoder.Save(Stream);
    }

    private void SaveClick(object Sender, RoutedEventArgs Event)
    {
        Microsoft.Win32.SaveFileDialog Dialog = new() { Filter = "PNG image (*.png)|*.png", FileName = "Sequence shortcuts.png", Title = "Save the shortcut sheet" };
        if (Dialog.ShowDialog(this) == true)
        {
            Save(Sheet, Dialog.FileName);
        }
    }

    private void CloseClick(object Sender, RoutedEventArgs Event) => Close();
}
