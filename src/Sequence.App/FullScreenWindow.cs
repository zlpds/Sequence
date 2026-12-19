using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Sequence.App.Services;

namespace Sequence.App;

public sealed class FullScreenWindow : Window
{
    private readonly MainWindow Main;

    public FullScreenWindow(MainWindow Main, Image Screen)
    {
        this.Main = Main;
        Title = "Sequence";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        ShowInTaskbar = false;
        Background = Brushes.Black;
        Cursor = Cursors.None;
        Image Picture = new() { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(Picture, BitmapScalingMode.Linear);
        Picture.SetBinding(Image.SourceProperty, new Binding(nameof(Image.Source)) { Source = Screen });
        Content = Picture;
        Main.Engine.FullScreen = this;
        Closed += (_, _) =>
        {
            Main.Engine.FullScreen = null;
            Main.Engine.Refresh();
        };
        Loaded += (_, _) => Main.Engine.Refresh();
        MouseDoubleClick += (_, _) => Close();
    }

    protected override void OnKeyDown(KeyEventArgs Event)
    {
        base.OnKeyDown(Event);
        Chord Pressed = Chord.From(Event);
        if (Event.Key == Key.Escape || Main.Commands.Find("full-screen") is { } Toggle && Toggle.Bindings.Contains(Pressed))
        {
            Close();
            Event.Handled = true;
            return;
        }

        Event.Handled = Main.Commands.TryRun(Pressed, Main.IsEditing);
    }
}
