using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sequence.App;
using Sequence.App.Controls;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

namespace Sequence.UiSmoke;

public static partial class Program
{
    private static void MakeDocs(string Folder)
    {
        Directory.CreateDirectory(Folder);
        string Media = Path.Combine(Folder, "media");
        Directory.CreateDirectory(Media);
        string Harbour = Path.Combine(Media, "Harbour at dawn.mp4");
        string Market = Path.Combine(Media, "Market walk.mp4");
        string Interview = Path.Combine(Media, "Interview.wav");
        string Music = Path.Combine(Media, "Music.wav");
        Ffmpeg("-f", "lavfi", "-i", "mandelbrot=s=1280x720:r=30:end_scale=0.2:maxiter=300", "-f", "lavfi", "-i", "sine=frequency=330:duration=8", "-t", "8", "-shortest",
            "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p", "-c:a", "aac", Harbour);
        Ffmpeg("-f", "lavfi", "-i", "gradients=s=1280x720:r=30:n=5:speed=0.03:duration=8", "-f", "lavfi", "-i", "sine=frequency=262:duration=8", "-t", "8", "-shortest",
            "-c:v", "libx264", "-preset", "veryfast", "-pix_fmt", "yuv420p", "-c:a", "aac", Market);
        Ffmpeg("-f", "lavfi", "-i", "aevalsrc=0.5*sin(2*PI*170*t)*abs(sin(2*PI*1.7*t))*gt(sin(2*PI*0.23*t)+0.4\\,0):d=16:s=48000", Interview);
        Ffmpeg("-f", "lavfi", "-i", "aevalsrc=0.15*sin(2*PI*220*t)+0.12*sin(2*PI*277*t)+0.1*sin(2*PI*330*t):d=16:s=48000", Music);

        MainWindow Window = new() { Width = 1600, Height = 960, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10_000, Top = -10_000, ShowInTaskbar = false };
        Window.Show();
        Pump(300);
        Window.ShowEditor();
        MainViewModel Editor = Window.Editor;
        Editor.Project.ProjectName = "Summer trip";
        IReadOnlyList<MediaAsset> Assets = MediaImportService.CreateAssets([Harbour, Market, Interview, Music]);
        Wait(Editor.ImportAsync(Assets));
        Track Pictures = Editor.Project.Tracks.First(Track => Track.Kind == TrackKind.Video);
        Editor.PlaceAsset(Assets[0], Pictures, 0);
        Editor.PlaceAsset(Assets[1], Pictures, 8);
        TimelineClip Walk = Pictures.Clips.First(Clip => Clip.Start >= 7.9);
        Editor.Select([Walk], Walk);
        Editor.ApplyTransition(TransitionKind.Dissolve);
        Editor.ApplyEffect("Glow", [Walk]);
        Track Voice = Editor.AddTrack(TrackKind.Audio);
        Voice.Name = "Voice";
        Editor.PlaceAsset(Assets[2], Voice, 0);
        Track Score = Editor.AddTrack(TrackKind.Audio);
        Score.Name = "Music";
        Score.Duck = true;
        Editor.PlaceAsset(Assets[3], Score, 0);
        Transcriber.Save(Assets[2],
        [
            new(0.6, 0.9, "We"), new(0.9, 1.1, "got"), new(1.1, 1.4, "there"), new(1.4, 1.7, "just"), new(1.7, 2.0, "after"), new(2.0, 2.6, "sunrise."),
            new(3.4, 3.7, "The"), new(3.7, 4.1, "boats"), new(4.1, 4.3, "were"), new(4.3, 4.6, "already"), new(4.6, 5.2, "heading"), new(5.2, 5.6, "out."),
            new(9.0, 9.3, "Then"), new(9.3, 9.5, "we"), new(9.5, 9.9, "walked"), new(9.9, 10.1, "up"), new(10.1, 10.3, "to"), new(10.3, 10.5, "the"), new(10.5, 11.0, "market.")
        ]);
        Editor.CaptionLines(Transcriber.Lines(Editor.TimelineWords()));
        Editor.PlayheadSeconds = 1;
        Editor.AddText();
        TimelineClip Title = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Text && !Editor.TrackOf(Clip).IsCaptions);
        Title.Text = "Summer by the sea";
        Title.FontSize = 120;
        Title.PositionY = 0.45;
        Title.OutPoint = 5;
        Title.TextShadow = true;
        Title.TextReveal = TextReveal.Typewriter;
        Title.TextRevealUnit = TextUnit.Character;
        foreach ((double Time, string Name) in new[] { (6.0, "Best shot"), (12.5, "Music change") })
        {
            Editor.PlayheadSeconds = Time;
            Editor.AddMarker();
            Editor.Project.Markers[^1].Name = Name;
        }

        Editor.ZoomToFit();
        Editor.PlayheadSeconds = 3.2;
        Editor.Select([Title], Title);
        Pump(2500);

        BitmapSource Whole = Snap(Window);
        Save(Whole, Path.Combine(Folder, "editor.png"));
        FrameworkElement Pool = Visuals(Window).OfType<MediaPoolPanel>().First();
        FrameworkElement Inspector = Visuals(Window).OfType<InspectorPanel>().First();
        FrameworkElement Timeline = Visuals(Window).OfType<TimelineView>().First();
        FrameworkElement Mixer = Visuals(Window).OfType<MixerPanel>().First();
        FrameworkElement Viewer = (FrameworkElement)Window.FindName("Screen");
        FrameworkElement Status = (FrameworkElement)Window.FindName("StatusBar");
        FrameworkElement Export = Visuals(Window).OfType<Button>().First(Item => Item.Content as string == "Export");
        Save(Annotate(Whole,
        [
            (Area(Window, Pool), "1"), (Area(Window, Viewer), "2"), (Area(Window, Inspector), "3"), (Area(Window, Timeline), "4"),
            (Area(Window, Mixer), "5"), (Area(Window, Export), "6"), (Area(Window, Status), "7")
        ]), Path.Combine(Folder, "editor-tour.png"));
        Save(Crop(Whole, Area(Window, Inspector)), Path.Combine(Folder, "inspector-text.png"));
        Save(Crop(Whole, Area(Window, Timeline)), Path.Combine(Folder, "timeline.png"));

        TimelineClip Punched = Pictures.Clips.First(Clip => Clip.Start < 0.1);
        Editor.Select([Punched], Punched);
        foreach ((string Property, double Time, double Value, KeyEasing Easing) in new[]
        {
            ("Opacity", 0.0, 0.0, KeyEasing.Smooth), ("Opacity", 0.8, 1.0, KeyEasing.Smooth),
            ("Zoom", 2.0, 1.0, KeyEasing.EaseOut), ("Zoom", 2.5, 1.5, KeyEasing.Hold), ("Zoom", 5.0, 1.5, KeyEasing.Smooth), ("Zoom", 6.0, 1.0, KeyEasing.Smooth),
            ("OffsetX", 2.0, 0.0, KeyEasing.EaseOut), ("OffsetX", 2.5, 0.12, KeyEasing.Smooth), ("OffsetX", 6.0, 0.0, KeyEasing.Smooth)
        })
        {
            Punched.Animation.Add(new PropertyKeyframe(Property, Time, Value, Easing));
        }

        Editor.NotifyAnimation();
        Editor.PlayheadSeconds = 2.5;
        Pump(1500);
        Whole = Snap(Window);
        Save(Crop(Whole, Area(Window, Inspector)), Path.Combine(Folder, "keyframe-buttons.png"));
        Save(Crop(Whole, Area(Window, Timeline)), Path.Combine(Folder, "keyframe-rows.png"));
        GraphEditorWindow Curves = new(Editor) { Owner = Window };
        Render(Curves, Path.Combine(Folder, "graph-punch-in.png"));
        Curves.Close();
        Punched.Animation.Clear();
        Editor.NotifyAnimation();

        ((RadioButton)((FrameworkElement)Pool).FindName("EffectsTab")).IsChecked = true;
        Pump(400);
        Save(Crop(Snap(Window), Area(Window, Pool)), Path.Combine(Folder, "effects-library.png"));
        ((RadioButton)((FrameworkElement)Pool).FindName("MediaTab")).IsChecked = true;

        Editor.ExportProgress = 0;
        Editor.Estimate(0.42, Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency);
        Editor.ExportProgress = 0.42;
        Editor.Status = "Rendering Summer trip.mp4 42% · GPU · NVIDIA NVENC · 3.1× real time";
        Pump(300);
        Rect Bar = Area(Window, Status);
        Save(Crop(Snap(Window), new Rect(Bar.X, Bar.Y - 4, Bar.Width, Bar.Height + 8)), Path.Combine(Folder, "export-progress.png"));
        Editor.ExportProgress = -1;
        Editor.Status = "Ready";

        TimelineClip Spoken = Voice.Clips[0];
        Editor.Select([Spoken], Spoken);
        TranscriptWindow Words = new(Editor) { Owner = Window };
        Render(Words, Path.Combine(Folder, "transcript.png"));
        Words.Close();

        List<TimelineClip> Lines = [.. Editor.Project.Tracks.Where(Track => Track.IsCaptions).SelectMany(Track => Track.Clips).OrderBy(Clip => Clip.Start)];
        Editor.Select(Lines, Lines[0]);
        TextToSpeechWindow Speaker = new(Editor, Folder) { Owner = Window };
        Render(Speaker, Path.Combine(Folder, "text-to-speech.png"));
        Speaker.Close();
        Lines.ForEach(Line => Line.TextKaraoke = true);
        Editor.Select([], null);
        Editor.PlayheadSeconds = Lines[0].Start + Lines[0].WordTimes[2] + 0.05;
        Pump(1500);
        Rect Picture = Area(Window, Viewer);
        Save(Crop(Snap(Window), new Rect(Picture.X, Picture.Y + Picture.Height * 0.62, Picture.Width, Picture.Height * 0.38)), Path.Combine(Folder, "karaoke.png"));
        Lines.ForEach(Line => Line.TextKaraoke = false);

        ProjectSettingsWindow Settings = new(Editor, true) { Owner = Window };
        Render(Settings, Path.Combine(Folder, "export-settings.png"));
        Settings.Close();

        WelcomeWindow Welcome = new(Window.Commands) { Owner = Window };
        Render(Welcome, Path.Combine(Folder, "welcome.png"));
        Welcome.Close();

        PluginService Plugins = new(Path.Combine(Folder, "plugin-data"));
        PluginsWindow Manage = new(Plugins, Path.Combine(Folder, "plugins")) { Owner = Window };
        Render(Manage, Path.Combine(Folder, "plugins.png"));
        Manage.Close();

        foreach (string Layout in CommandTable.PresetNames)
        {
            CommandTable Table = new(Window.Commands.Commands, Path.Combine(Folder, "keys", Layout));
            Table.UsePreset(Layout);
            ShortcutSheetWindow.Save(new ShortcutSheet(Table, Layout), Path.Combine(Folder, $"shortcuts-{Layout.ToLowerInvariant().Replace(' ', '-')}.png"), 1.5);
        }

        Console.WriteLine($"Docs images written to {Folder}");
    }

    private static void Ffmpeg(params string[] Arguments)
    {
        ProcessStartInfo Start = new("ffmpeg") { UseShellExecute = false, CreateNoWindow = true };
        foreach (string Argument in new[] { "-v", "error", "-y" }.Concat(Arguments))
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Running = Process.Start(Start)!;
        Running.WaitForExit();
        if (Running.ExitCode != 0)
        {
            throw new InvalidOperationException($"ffmpeg failed making {Arguments[^1]}");
        }
    }

    private static Rect Area(Window Window, FrameworkElement Element) => Element.TransformToAncestor(Window).TransformBounds(new Rect(Element.RenderSize));

    private static BitmapSource Snap(Window Window)
    {
        RenderTargetBitmap Bitmap = new((int)Window.ActualWidth, (int)Window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        Bitmap.Render(Window);
        return Bitmap;
    }

    private static BitmapSource Crop(BitmapSource Source, Rect Area)
    {
        Int32Rect Bounds = new((int)Math.Max(0, Area.X), (int)Math.Max(0, Area.Y), 0, 0);
        Bounds.Width = (int)Math.Min(Source.PixelWidth - Bounds.X, Area.Width);
        Bounds.Height = (int)Math.Min(Source.PixelHeight - Bounds.Y, Area.Height);
        return new CroppedBitmap(Source, Bounds);
    }

    private static BitmapSource Annotate(BitmapSource Source, IEnumerable<(Rect Area, string Number)> Marks)
    {
        DrawingVisual Visual = new();
        Brush Accent = new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x3C));
        Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        using (DrawingContext Context = Visual.RenderOpen())
        {
            Context.DrawImage(Source, new Rect(0, 0, Source.PixelWidth, Source.PixelHeight));
            foreach ((Rect Area, string Number) in Marks)
            {
                Rect Box = Rect.Inflate(Area, -2, -2);
                Context.DrawRoundedRectangle(null, new Pen(Accent, 3), Box, 6, 6);
                Point Centre = new(Math.Clamp(Box.X + 4, 19, Source.PixelWidth - 19), Math.Clamp(Box.Y + 4, 19, Source.PixelHeight - 19));
                Context.DrawEllipse(Accent, new Pen(Brushes.Black, 1.5), Centre, 17, 17);
                FormattedText Label = new(Number, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Bold, 20, Brushes.Black, 1);
                Context.DrawText(Label, new Point(Centre.X - Label.Width / 2, Centre.Y - Label.Height / 2));
            }
        }

        RenderTargetBitmap Result = new(Source.PixelWidth, Source.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        Result.Render(Visual);
        return Result;
    }

    private static void Save(BitmapSource Image, string FilePath)
    {
        PngBitmapEncoder Encoder = new();
        Encoder.Frames.Add(BitmapFrame.Create(Image));
        using FileStream Stream = File.Create(FilePath);
        Encoder.Save(Stream);
    }
}
