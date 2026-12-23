using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sequence.App;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;
using Sequence.PluginSdk;

namespace Sequence.UiSmoke;

public static partial class Program
{
    [STAThread]
    public static void Main(string[] Arguments)
    {
        if (Arguments.Length < 1)
        {
            throw new ArgumentException("Pass a PNG output path, then optionally a theme name, a format preset index and media files.");
        }

        Environment.SetEnvironmentVariable("SEQUENCE_DATA_FOLDER", Path.Combine(Path.GetTempPath(), $"SequenceUiData-{Environment.ProcessId}"));
        Environment.SetEnvironmentVariable("SEQUENCE_PROJECTS_FOLDER", Path.Combine(Path.GetTempPath(), $"SequenceUiProjects-{Environment.ProcessId}"));
        Sequence.App.Engine.AudioPlayer.Silent = true;
        Sequence.App.App Application = new();
        Application.InitializeComponent();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        if (Arguments[0] == "--docs")
        {
            MakeDocs(Arguments[1]);
            return;
        }

        if (Arguments[0] == "--monkey")
        {
            RunMonkey(Arguments[1], int.Parse(Arguments[2]), int.Parse(Arguments[3]));
            return;
        }

        CheckCuts();
        CheckProjectFormat();
        CheckRippleDelete();
        CheckPlugins();
        CheckUpdates();

        MainWindow Window = new()
        {
            Width = 1600,
            Height = 960,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10_000,
            Top = -10_000,
            ShowInTaskbar = false
        };
        Window.Show();
        Pump(300);
        CheckCommands(Window);
        CheckDiscord();
        UpdateRelease Newer = new("v99.0.0", new Version(99, 0, 0), "", "", new Uri(Config.ReleasesUrl), null);
        Window.ShowOutdated(Newer);
        Render(Window, Path.ChangeExtension(Arguments[0], ".outdated.png"));
        Check(Window.OutdatedButton is { IsVisible: true, Content: "Outdated · get v99.0.0" }, "An older version should say so next to its version number");
        Window.ShowOutdated(Newer with { Tag = "v0.0.1" });
        Check(!Window.OutdatedButton.IsVisible, "The latest version shouldn't say it's outdated");
        if (Window.Commands.Find("settings") is not { Anywhere: true, CanRun: null })
        {
            throw new InvalidOperationException("Settings should open from the projects screen");
        }

        Render(Window, Path.ChangeExtension(Arguments[0], ".library.png"));
        if (Arguments.Length > 3)
        {
            CheckReopen(Arguments[3]);
            CheckQuickOpen(Arguments[3], Path.ChangeExtension(Arguments[0], ".quick.png"));
            CheckAiControl(Window, Arguments[3], Path.ChangeExtension(Arguments[0], ".projects.png"));
        }

        Window.ShowEditor();

        MainViewModel Editor = Window.Editor;
        if (Arguments.Length > 3)
        {
            IReadOnlyList<MediaAsset> Assets = MediaImportService.CreateAssets(Arguments.Skip(3));
            Wait(Editor.ImportAsync(Assets));
            foreach (MediaAsset Asset in Assets)
            {
                Editor.AppendAsset(Asset);
            }

            CheckEditing(Editor);
            CheckLivePreview(Window);
            CheckScrub(Window);
            CheckDropsWhilePlaying(Window, Arguments.Skip(3).ToArray());
            CheckRenderQueue(Editor);
            int Preset = int.Parse(Arguments[2]);
            if (Preset >= 0)
            {
                Editor.ApplyFormat(Config.PlatformPresets[Preset], FitMode.Fill);
            }

            Editor.PlayheadSeconds = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Image).Start + 1;
            Editor.AddText();
            Editor.SelectedClip = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Text);
            Editor.SelectedClip.OutPoint = 5;
            Editor.SelectedClip.Text = "Also basic ai, we have a TON in the works and this title keeps going well past its clip";
            Editor.AddMarker();
            Editor.Project.Markers[^1].Name = "A marker with a name far too long to fit between its neighbours";
            Editor.Project.ProjectName = "A project whose name is long enough to run into the menus and the export button";
            Editor.Project.ShowSafeAreas = true;
        }

        Pump(500);
        ThemeService.Apply(Arguments.Length > 1 ? Arguments[1] : Config.DefaultTheme, false);
        Pump(1000);
        Render(Window, Arguments[0]);
        if (Arguments.Length > 3)
        {
            CheckTitlesMeet(Window, Editor);
            CheckResize(Window, Editor);
            CheckRotate(Window, Editor);
            CheckMoveLayer(Window, Editor);
            CheckEffectsLibrary(Window, Editor, Path.ChangeExtension(Arguments[0], ".effects-library.png"));
            CheckCrashWindow(Window, Path.ChangeExtension(Arguments[0], ".crash.png"));
            CheckWelcome(Window, Path.ChangeExtension(Arguments[0], ".welcome.png"));
            Editor.SelectedClip = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
            Editor.AddEffect("Blur");
            Editor.AddMask(ShapeKind.Ellipse);
            Pump(500);
            Render(Window, Path.ChangeExtension(Arguments[0], ".video.png"));
            Sequence.App.Controls.InspectorPanel Inspector = Visuals(Window).OfType<Sequence.App.Controls.InspectorPanel>().First();
            Check(Editor.SelectionTabLabel == "Video", "The first inspector tab should be named after the selected clip");
            Tab(Inspector, "EffectsTab");
            RenderInspector(Inspector, Path.ChangeExtension(Arguments[0], ".effects.png"));
            Tab(Inspector, "ClipTab");
            Unfold(Inspector);
            RenderInspector(Inspector, Path.ChangeExtension(Arguments[0], ".clip.png"));
            Editor.SelectedClip = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Audio);
            Editor.AddEffect("AudioEq");
            Pump(500);
            Render(Window, Path.ChangeExtension(Arguments[0], ".audio.png"));
            RenderInspector(Inspector, Path.ChangeExtension(Arguments[0], ".audio-inspector.png"));
            Check(Editor.HasStyleTab && Editor.StyleTabLabel == "Mix", "Audio clips should keep their EQ and cleanup on a Mix tab");
            Tab(Inspector, "StyleTab");
            Unfold(Inspector);
            RenderInspector(Inspector, Path.ChangeExtension(Arguments[0], ".mix.png"));
            Editor.SelectedClip = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
            Pump(200);
            Check(((RadioButton)Inspector.FindName("ClipTab")).IsChecked == true, "Selecting a clip without a Mix or Style tab should go back to the first tab");
            Editor.SelectedClip = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Text);
            Editor.SelectedClip.Animation.Add(new PropertyKeyframe("Opacity", 0, 0));
            Editor.SelectedClip.Animation.Add(new PropertyKeyframe("Opacity", 1.5, 1, KeyEasing.Bezier, 0.5, 0, 0.5, 0));
            Editor.SelectedClip.Animation.Add(new PropertyKeyframe("Opacity", 4, 0.4));
            TimelineClip Titled = Editor.SelectedClip;
            Editor.SelectedClip = null;
            Editor.SelectedClip = Titled;
            Unfold(Inspector);
            RenderInspector(Inspector, Path.ChangeExtension(Arguments[0], ".text.png"));
            Tab(Inspector, "StyleTab");
            Unfold(Inspector);
            RenderInspector(Inspector, Path.ChangeExtension(Arguments[0], ".style.png"));
            Tab(Inspector, "AnimateTab");
            RenderInspector(Inspector, Path.ChangeExtension(Arguments[0], ".animate.png"));
            Tab(Inspector, "ClipTab");
            CheckGraph(Editor, Path.ChangeExtension(Arguments[0], ".graph.png"));
            Render(new ScopesWindow((PlaybackEngine)typeof(MainWindow).GetField("Engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Window)!), Path.ChangeExtension(Arguments[0], ".scopes.png"));
            Render(new TemplateWindow(Editor), Path.ChangeExtension(Arguments[0], ".templates.png"));
            Editor.AddBus();
            AudioBus Bus = Editor.Project.Buses[0];
            Bus.Effects.Add(new ClipEffect { Kind = "AudioReverb" });
            Render(new BusEffectsWindow(Editor, Bus.Effects, Bus.Name), Path.ChangeExtension(Arguments[0], ".bus.png"));
            Pump(300);
            Render(Window, Path.ChangeExtension(Arguments[0], ".mixer.png"));
            CheckLeavingBox(Window, Editor);
            CheckTimelineTools(Window, Editor, Arguments[0]);
            CheckProTools(Window, Editor, Arguments[0]);
        }

        Render(new FormatWindow(Editor), Path.ChangeExtension(Arguments[0], ".format.png"));
        Render(new ProjectSettingsWindow(Editor, true), Path.ChangeExtension(Arguments[0], ".export.png"));
        Render(new ProjectSettingsWindow(Editor, false), Path.ChangeExtension(Arguments[0], ".settings.png"));
        Render(new SettingsWindow(new UpdateService(), Window.Commands), Path.ChangeExtension(Arguments[0], ".app-settings.png"));
        Render(new NewProjectWindow(), Path.ChangeExtension(Arguments[0], ".new.png"));
        PluginService LoggedPlugins = new(Path.GetTempPath());
        LoggedPlugins.WriteLog("Marked 12 cuts");
        Render(new PluginsWindow(LoggedPlugins, Path.GetTempPath()), Path.ChangeExtension(Arguments[0], ".plugins.png"));
        RenderQueue Sample = new(Path.Combine(Path.GetTempPath(), $"SequenceQueueShot-{Guid.NewGuid():N}"));
        Sample.Jobs.Add(new RenderJob { Name = "Trailer", OutputPath = @"C:\Exports\Trailer.mp4", State = RenderState.Rendering, Progress = 0.43, Message = "NVIDIA NVENC" });
        Sample.Jobs.Add(new RenderJob { Name = "Trailer", OutputPath = @"C:\Exports\Trailer vertical.mp4", State = RenderState.Queued });
        Sample.Jobs.Add(new RenderJob { Name = "Podcast", OutputPath = @"C:\Exports\Episode 12.wav", State = RenderState.Done, Progress = 1 });
        Render(new RenderQueueWindow(Sample), Path.ChangeExtension(Arguments[0], ".queue.png"));
        UpdateWindow Updating = new(new UpdateRelease("v9.9.9", new Version(9, 9, 9), "Sequence 9.9.9", "", new Uri(Config.ReleasesUrl), new UpdateAsset(Config.UpdateInstallerName, new Uri(Config.ReleasesUrl), 120 * 1048576, null)));
        Updating.Progress.Report(0.43);
        Render(Updating, Path.ChangeExtension(Arguments[0], ".update.png"));
        Check(Updating.Bar.Value > 0.4 && !Updating.Bar.IsIndeterminate, "The update window should show how far the download has got");
        Updating.Finish();
        Check(Updating.Bar.IsIndeterminate && !Updating.CancelButton.IsEnabled, "Once downloaded, the update window should say Sequence is about to close and stop offering Cancel");
        Updating.Close();
        typeof(MainWindow).GetField("CloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Window, true);
        Window.Close();
        Application.Shutdown();
    }

    private static void CheckGraph(MainViewModel Editor, string FilePath)
    {
        TimelineClip Clip = Editor.SelectedClip!;
        Editor.PlayheadSeconds = Clip.Start + 1.5;
        Check(Editor.KeyMarkOf("Opacity") == KeyMark.OnKey && Editor.KeyMarkOf("Rotation") == KeyMark.None, "The keyframe button should say the playhead sits on an opacity key");
        Editor.PlayheadSeconds = Clip.Start + 0.7;
        Check(Editor.KeyMarkOf("Opacity") == KeyMark.Animated, "Between keys the keyframe button should only say the setting is animated");
        Editor.JumpToKeyframe(1);
        Check(Math.Abs(Editor.PlayheadSeconds - (Clip.Start + 1.5)) < 1e-6, "Next keyframe should move the playhead to the next opacity key");

        GraphEditorWindow Window = new(Editor) { Width = 980, Height = 520 };
        Render(Window, FilePath);
        Sequence.App.Controls.GraphView Graph = (Sequence.App.Controls.GraphView)Window.FindName("Graph");
        ListBox Channels = (ListBox)Window.FindName("Channels");
        List<Sequence.App.Controls.GraphChannel> Listed = ((IEnumerable<Sequence.App.Controls.GraphChannel>)Channels.ItemsSource).ToList();
        Check(Listed[0] is { Property: "Opacity", IsAnimated: true } && Listed.Skip(1).All(Channel => !Channel.IsAnimated) && Listed.Any(Channel => Channel.Property == "FontSize"),
            "The graph should list the animated setting first and every other setting the clip can animate after it");

        double Frame = Editor.FrameSeconds;
        Graph.Select([Clip.KeysFor("Opacity")[1]]);
        Graph.Nudge(3, 0);
        Check(Math.Abs(Clip.KeysFor("Opacity")[1].Time - (1.5 + 3 * Frame)) < 1e-6, "Nudging a key should move it by whole frames");
        Graph.Nudge(10_000, 0);
        Check(Math.Abs(Clip.KeysFor("Opacity")[1].Time - (4 - Frame)) < 1e-6, "A dragged key should stop a frame before its neighbour");
        Editor.Undo();
        Clip = Editor.SelectedClip!;
        Check(Math.Abs(Clip.KeysFor("Opacity")[1].Time - (1.5 + 3 * Frame)) < 1e-6, "Undo should take back one nudge");

        Graph.Select([Clip.KeysFor("Opacity")[0]]);
        Graph.SetEasing(KeyEasing.Bounce);
        Check(Clip.KeysFor("Opacity")[0].Easing == KeyEasing.Bounce && Clip.KeysFor("Opacity")[1].Easing != KeyEasing.Bounce, "Easing should change only the selected key");
        Graph.AddKey("Opacity", 2.5, 0.75);
        Check(Clip.KeysFor("Opacity").Length == 4 && Graph.Selection.Single().Time == 2.5, "Adding a key should select it");
        Graph.Change(Key => Key with { Value = 0.25 });
        Check(Math.Abs(Clip.ValueAt("Opacity", 2.5, 1) - 0.25) < 1e-6, "Typing a value should set the selected key");
        Graph.DeleteSelected();
        Check(Clip.KeysFor("Opacity").Length == 3 && Graph.Selection.Count == 0, "Delete should remove the selected key");

        Channels.SelectedItems.Add(Listed.First(Channel => Channel.Property == "FontSize"));
        Pump(100);
        Editor.PlayheadSeconds = Clip.Start + 1;
        Graph.AddAtPlayhead();
        Check(Clip.KeysFor("FontSize").Length == 1 && Clip.KeysFor("Opacity").Any(Key => Math.Abs(Key.Time - 1) < 1e-6), "Key at playhead should key every curve shown");
        Graph.Select([Clip.KeysFor("Opacity")[^1]]);
        Pump(200);
        RenderTargetBitmap Bitmap = new((int)Window.ActualWidth, (int)Window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        Bitmap.Render(Window);
        PngBitmapEncoder Encoder = new();
        Encoder.Frames.Add(BitmapFrame.Create(Bitmap));
        using (FileStream Stream = File.Create(Path.ChangeExtension(FilePath, ".multi.png")))
        {
            Encoder.Save(Stream);
        }

        double Key = Clip.KeysFor("Opacity")[1].Time;
        Call(Graph, "Scrub", (double)Call(Graph, "X", Key)! + 4);
        Check(Math.Abs(Editor.PlayheadSeconds - (Clip.Start + Key)) < 1e-6, "Scrubbing the graph should snap to keyframes");

        Graph.Velocity = true;
        Pump(100);
        Check(Graph.ActualWidth > 0 && !((TextBox)Window.FindName("KeyTime")).IsEnabled, "The speed graph should draw and be read only");
        Window.Close();
    }

    private static object? Call(object Target, string Name, params object[] Arguments) =>
        Target.GetType().GetMethod(Name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Target, Arguments);

    private static void Rest(object Target)
    {
        FieldInfo Mode = Target.GetType().GetField("Mode", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Mode.SetValue(Target, Enum.ToObject(Mode.FieldType, 0));
    }

    private static void Drag(Sequence.App.Controls.TimelineView Timeline, MainViewModel Editor, Sequence.App.Controls.ClipLane Lane, TimelineClip Clip, Point At, double Pixels, bool Control = false)
    {
        Editor.BeginGesture();
        Check((bool)Call(Timeline, "StartTimelineKeys", Lane, Clip, At, 1, Control)!, $"Pressing at {At} should grab a keyframe or a transition handle");
        typeof(Sequence.App.Controls.TimelineView).GetField("Origin", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Timeline, new Point(0, 0));
        Call(Timeline, Clip.Transition != TransitionKind.None && Lane.TransitionBand(Clip) is { } Band && Math.Abs(At.X - Band.Right) < 6 ? "StretchTransition" : "MoveTimelineKeys", new Point(Pixels, 0));
        Call(Timeline, "FinishKeys");
        Rest(Timeline);
        Editor.EndGesture();
    }

    private static void CheckTitlesMeet(MainWindow Window, MainViewModel Editor)
    {
        Sequence.App.Controls.TimelineView Timeline = Visuals(Window).OfType<Sequence.App.Controls.TimelineView>().First();
        string Saved = ProjectService.Serialize(Editor.Project);
        double Zoom = Editor.PixelsPerSecond;
        foreach ((double Pixels, double Into, bool Magnetic) in new[] { (Zoom, 3.0, false), (Zoom, -4.0, false), (200.0, 14.0, false), (Zoom, 3.0, true), (200.0, 14.0, true) })
        {
            (TimelineClip First, TimelineClip Second, Track Lane) = TwoTitles(Editor, Pixels, Magnetic);
            Settled(Window, Lane, Second);
            double Gap = (Second.Start - First.End) * Pixels + Into;
            Point Grab = Spot(Timeline, Window, Lane, Second.Start + Second.Duration / 2);
            Pointer(Timeline, "SurfaceMouseDown", Grab);
            Pointer(Timeline, "SurfaceMouseMove", Grab - new Vector(Gap / 2, 0));
            Pointer(Timeline, "SurfaceMouseMove", Grab - new Vector(Gap, 0));
            Pointer(Timeline, "SurfaceMouseUp", Grab - new Vector(Gap, 0));
            List<TimelineClip> Now = [.. Lane.Clips.OrderBy(Clip => Clip.Start)];
            Check(Now.Count == 2 && Math.Abs(Now[0].Duration - 3) < 1e-6 && Math.Abs(Now[1].Duration - 3) < 1e-6 && Math.Abs(Now[1].Start - Now[0].End) < 1e-6,
                $"Dragging a title {Into} px {(Into > 0 ? "into" : "short of")} another at {Pixels} px/s{(Magnetic ? " on the magnetic timeline" : "")} should butt them together, got {string.Join(", ", Now.Select(Clip => $"{Clip.Start:0.###}-{Clip.End:0.###}"))}");
        }

        foreach (double Pixels in new[] { Zoom, 200.0 })
        {
            (TimelineClip First, TimelineClip Second, Track Lane) = TwoTitles(Editor, Pixels, false);
            Settled(Window, Lane, Second);
            Point Edge = Spot(Timeline, Window, Lane, First.End) - new Vector(2, 0);
            double Reach = (Second.Start - First.End) * Pixels + 15;
            Pointer(Timeline, "SurfaceMouseDown", Edge);
            Pointer(Timeline, "SurfaceMouseMove", Edge + new Vector(Reach, 0));
            Pointer(Timeline, "SurfaceMouseUp", Edge + new Vector(Reach, 0));
            Check(Math.Abs(First.End - Second.Start) < 1e-6 && Math.Abs(Second.Duration - 3) < 1e-6 && Second.Start == 36,
                $"Stretching a title's end 15 px into the next at {Pixels} px/s should stop at it, got {First.Start}-{First.End} and {Second.Start}-{Second.End}");
        }

        ScrollViewer Tracks = (ScrollViewer)Timeline.FindName("TrackScroll");
        ScrollViewer Headers = (ScrollViewer)Timeline.FindName("HeaderScroll");
        for (int Extra = 0; Extra < 8; Extra++)
        {
            Editor.AddTrack(TrackKind.Video);
        }

        Pump(300);
        (double Across, double Down) = (Tracks.HorizontalOffset, Tracks.VerticalOffset);
        Call(Timeline, "TrackScrollWheel", Headers, new MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        Pump(100);
        Check(Tracks.VerticalOffset > Down && Tracks.HorizontalOffset == Across, $"Scrolling over the track names should scroll the tracks up and down, it went from {Down} to {Tracks.VerticalOffset} down and {Across} to {Tracks.HorizontalOffset} across");

        Timeline.Probe = null;
        Editor.Magnetic = false;
        Editor.PixelsPerSecond = Zoom;
        Editor.LoadProject(ProjectService.Relink(ProjectService.Deserialize(Saved)));
        Pump(300);
    }

    private static (TimelineClip First, TimelineClip Second, Track Lane) TwoTitles(MainViewModel Editor, double Pixels, bool Magnetic)
    {
        Editor.Magnetic = Magnetic;
        Editor.PixelsPerSecond = Pixels;
        Track Lane = Editor.Project.Tracks.FirstOrDefault(Track => Track.Name == "Titles") ?? Editor.AddTrack(TrackKind.Video);
        Lane.Name = "Titles";
        Lane.Clips.Clear();
        TimelineClip First = new() { Kind = MediaKind.Text, Name = "One", Text = "One", Start = 30, OutPoint = 3 };
        TimelineClip Second = new() { Kind = MediaKind.Text, Name = "Two", Text = "Two", Start = 36, OutPoint = 3 };
        Lane.Clips.Add(First);
        Lane.Clips.Add(Second);
        Editor.PlayheadSeconds = 0;
        Editor.Select([], null);
        Editor.NotifyTimelineChanged();
        Pump(250);
        return (First, Second, Lane);
    }

    private static void Settled(MainWindow Window, Track Lane, TimelineClip Clip)
    {
        for (int Tries = 0; Tries < 100; Tries++)
        {
            if (Visuals(Window).OfType<Sequence.App.Controls.ClipLane>().FirstOrDefault(Item => Item.Track == Lane) is { } Row
                && Row.ClipAt((Clip.Start + Clip.Duration / 2) * Window.Editor.PixelsPerSecond) == Clip)
            {
                return;
            }

            Pump(20);
        }
    }

    private static Point Spot(Sequence.App.Controls.TimelineView Timeline, MainWindow Window, Track Lane, double Time)
    {
        UIElement Surface = (UIElement)Timeline.FindName("Surface");
        Sequence.App.Controls.ClipLane Row = Visuals(Window).OfType<Sequence.App.Controls.ClipLane>().First(Item => Item.Track == Lane);
        return Row.TranslatePoint(new Point(Time * ((MainViewModel)Timeline.DataContext).PixelsPerSecond, Row.ActualHeight / 2), Surface);
    }

    private static void Pointer(Sequence.App.Controls.TimelineView Timeline, string Handler, Point At)
    {
        Timeline.Probe = At;
        UIElement Surface = (UIElement)Timeline.FindName("Surface");
        IInputElement Target = Surface.InputHitTest(At) ?? Surface;
        MouseEventArgs Args = Handler == "SurfaceMouseMove"
            ? new MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseMoveEvent, Source = Target }
            : new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Handler == "SurfaceMouseDown" ? UIElement.MouseLeftButtonDownEvent : UIElement.MouseLeftButtonUpEvent, Source = Target };
        Call(Timeline, Handler, Surface, Args);
        Pump(30);
    }

    private static void CheckResize(MainWindow Window, MainViewModel Editor)
    {
        TimelineClip Title = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Text);
        Editor.Select([Title], Title);
        Editor.PlayheadSeconds = Title.Start + 0.5;
        Pump(300);
        Sequence.App.Controls.ViewerOverlay Overlay = Visuals(Window).OfType<Sequence.App.Controls.ViewerOverlay>().First();
        double Size = Title.FontSize;
        Stretch(Overlay, 1.5);
        Check(Math.Abs(Title.FontSize - Size * 1.5) < 1, $"Dragging a title's corner out by half should make its text half as big again, went from {Size} to {Title.FontSize}");

        Title.FontSize = Size;
        Title.Animation.Add(new PropertyKeyframe("FontSize", 0, Size));
        Title.Animation.Add(new PropertyKeyframe("FontSize", 2, Size));
        Editor.NotifyAnimation();
        Pump(300);
        Stretch(Overlay, 0.5);
        Check(Title.FontSize == Size && Title.KeysFor("FontSize").Length == 3 && Math.Abs(Title.ValueAt("FontSize", 0.5, Size) - Size / 2) < 1,
            $"Resizing an animated title should key its size at the playhead, got {Title.KeysFor("FontSize").Length} keys and {Title.ValueAt("FontSize", 0.5, Size)}");
        Title.Animation.Clear();
        Editor.NotifyAnimation();
    }

    private static void CheckMoveLayer(MainWindow Window, MainViewModel Editor)
    {
        Sequence.App.Controls.ViewerOverlay Overlay = Visuals(Window).OfType<Sequence.App.Controls.ViewerOverlay>().First();
        TimelineClip Video = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        Editor.Select([Video], Video);
        Editor.PlayheadSeconds = Video.Start + 0.5;
        Pump(300);
        (Layer Layer, Rect Area) = ((Layer, Rect))Call(Overlay, "Current")!;
        Point[] Box = Sequence.App.Controls.ViewerOverlay.Corners(Layer, Area);
        Point Centre = new((Box[0].X + Box[2].X) / 2, (Box[0].Y + Box[2].Y) / 2);
        Check(!(bool)Call(Overlay, "Press", Centre + (Box[0] - Centre) / 2)!, "Dragging inside footage that fills the frame should still reframe it");

        TimelineClip Logo = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Image);
        Logo.Zoom = 0.5;
        Editor.Select([Logo], Logo);
        Editor.PlayheadSeconds = Logo.Start + 0.5;
        Pump(300);
        (Layer, Area) = ((Layer, Rect))Call(Overlay, "Current")!;
        Box = Sequence.App.Controls.ViewerOverlay.Corners(Layer, Area);
        Centre = new((Box[0].X + Box[2].X) / 2, (Box[0].Y + Box[2].Y) / 2);
        Point Grab = Centre + (Box[0] - Centre) / 2;
        (double FocusX, double OffsetX) = (Logo.FocalX, Logo.OffsetX);
        Check((bool)Call(Overlay, "Press", Grab)!, "Pressing inside an image smaller than the frame should grab it");
        Call(Overlay, "DragTo", Grab + new Vector(Editor.Project.CanvasWidth / 7.0, 0));
        Call(Overlay, "Release");
        Check(Logo.OffsetX > OffsetX + 0.1 && Logo.FocalX == FocusX, $"Dragging an image smaller than the frame should move it, offset went from {OffsetX} to {Logo.OffsetX}");
        (Logo.Zoom, Logo.OffsetX, Logo.OffsetY) = (1, 0, 0);
    }

    private static void CheckRotate(MainWindow Window, MainViewModel Editor)
    {
        TimelineClip Title = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Text);
        Editor.Select([Title], Title);
        Pump(200);
        Sequence.App.Controls.ViewerOverlay Overlay = Visuals(Window).OfType<Sequence.App.Controls.ViewerOverlay>().First();
        (Layer Layer, Rect Area) = ((Layer, Rect))Call(Overlay, "Current")!;
        Point[] Box = Sequence.App.Controls.ViewerOverlay.Corners(Layer, Area);
        Point Centre = new((Box[0].X + Box[2].X) / 2, (Box[0].Y + Box[2].Y) / 2);
        double Unit = (double)typeof(Sequence.App.Controls.ViewerOverlay).GetProperty("Unit", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Overlay)!;
        Point Knob = Sequence.App.Controls.ViewerOverlay.TurnKnob(Box, Unit);
        Vector Arm = Knob - Centre;
        Check((bool)Call(Overlay, "Press", Knob)!, "A selected title should have a rotate handle");
        Call(Overlay, "DragTo", Centre + new Vector(-Arm.Y, Arm.X));
        Call(Overlay, "Release");
        Check(Math.Abs(Title.Rotation - 90) < 1, $"Dragging a title's rotate handle a quarter turn should rotate it 90°, got {Title.Rotation}");
        Layer Drawn = RenderPlan.At(Editor.Project, Editor.PlayheadSeconds).First(Item => Item.Clip == Title);
        Check(Math.Abs(Drawn.Rotation - 90) < 1, $"A rotated title should be drawn rotated, got {Drawn.Rotation}");
        Title.Rotation = 0;
    }

    private static void CheckEffectsLibrary(MainWindow Window, MainViewModel Editor, string Shot)
    {
        Sequence.App.Controls.MediaPoolPanel Pool = Visuals(Window).OfType<Sequence.App.Controls.MediaPoolPanel>().First();
        ((RadioButton)Pool.FindName("EffectsTab")).IsChecked = true;
        Pump(300);
        Render(Window, Shot);
        List<Sequence.App.Controls.EffectsPanel.Entry> Catalog = Sequence.App.Controls.EffectsPanel.Catalog();
        Check(Catalog.Any(Item => Item.Group == "Transitions") && Catalog.Any(Item => Item.Effect == "Blur"), "The effects library should list effects and transitions");
        TimelineClip Video = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        TimelineClip Sound = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Audio);
        int Before = Video.Effects.Count;
        Sequence.App.Controls.EffectsPanel.Apply(Editor, Catalog.First(Item => Item.Effect == "Blur"), [Video, Sound]);
        Check(Video.Effects.Count == Before + 1 && Sound.Effects.All(Effect => Effect.Kind != "Blur"), "A picture effect from the library should land on picture clips only");
        Sequence.App.Controls.EffectsPanel.Apply(Editor, Catalog.First(Item => Item.Transition == TransitionKind.Glitch), [Video]);
        Check(Video.Transition == TransitionKind.Glitch, "A transition from the library should apply to the clip");
        Editor.Undo();
        Editor.Undo();
        TimelineClip Restored = Editor.Project.AllClips.First(Clip => Clip.Id == Video.Id);
        Check(Restored.Effects.Count == Before && Restored.Transition != TransitionKind.Glitch, "Library edits should undo");
        TimelineClip Title = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Text);
        Sequence.App.Controls.EffectsPanel.Apply(Editor, Catalog.First(Item => Item.Motion == TextReveal.Typewriter && !Item.Exit), [Title, Restored]);
        Sequence.App.Controls.EffectsPanel.Apply(Editor, Catalog.First(Item => Item.Motion == TextReveal.Slide && Item.Exit), [Title]);
        Check(Title.TextReveal == TextReveal.Typewriter && Title.TextRevealUnit == TextUnit.Character && Title.TextExit == TextReveal.Slide,
            "Text animations from the library should set how a title comes in and goes out");
        Editor.Undo();
        Editor.Undo();
        ((RadioButton)Pool.FindName("MediaTab")).IsChecked = true;
        Pump(200);
    }

    private static void CheckCrashWindow(MainWindow Window, string Shot)
    {
        CrashReporter.Install(Application.Current);
        int Before = Directory.Exists(CrashReporter.Folder) ? Directory.GetFiles(CrashReporter.Folder, "error-*.txt").Length : 0;
        bool Opened = false;
        DispatcherTimer Closer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        Closer.Tick += (_, _) =>
        {
            if (Application.Current.Windows.OfType<CrashWindow>().FirstOrDefault() is { } Shown)
            {
                Closer.Stop();
                Opened = true;
                Visuals(Shown).OfType<Expander>().First().IsExpanded = true;
                Shown.UpdateLayout();
                Render(Shown, Shot);
                Shown.Close();
            }
        };
        Closer.Start();
        Window.Dispatcher.BeginInvoke(() => throw new InvalidOperationException("A test error from the UI smoke test"));
        Pump(2000);
        Closer.Stop();
        Check(Opened && Window.IsVisible, "An error on the UI thread should open the crash window and keep Sequence running");
        Check(Directory.GetFiles(CrashReporter.Folder, "error-*.txt").Length == Before + 1, "The error should be logged in the crashes folder");
    }

    private static void CheckWelcome(MainWindow Window, string Shot)
    {
        ShortcutSheetWindow Sheet = new(Window.Commands) { Owner = Window };
        Render(Sheet, Path.ChangeExtension(Shot, ".shortcuts.png"));
        Check(Visuals(Sheet).OfType<Sequence.App.Controls.ShortcutSheet>().Single().Height > 1000, "The shortcut sheet should lay out the keyboard and every list");
        Sheet.Close();
        WelcomeWindow Welcome = new(Window.Commands) { Owner = Window };
        Welcome.Show();
        Pump(300);
        Render(Welcome, Shot);
        Welcome.Close();
        Check(EngineSettings.Current.Welcomed, "Closing the welcome window should stop it showing again");
        PlaybackTuner.Choice Picked = Wait(PlaybackTuner.RunAsync());
        Check(!double.IsNaN(Picked.FramesPerSecond) && Picked.FramesPerSecond > 0 && new ProjectState().PreviewQuality == Picked.PreviewQuality && new ProjectState().UseProxies == Picked.UseProxies,
            $"The playback test should time real decoding and set new projects' preview, got {Picked}");
        Console.WriteLine(PlaybackTuner.Describe(Picked));
    }

    private static void Stretch(Sequence.App.Controls.ViewerOverlay Overlay, double Factor)
    {
        (Layer Layer, Rect Area) = ((Layer, Rect))Call(Overlay, "Current")!;
        Point[] Box = Sequence.App.Controls.ViewerOverlay.Corners(Layer, Area);
        Point Centre = new((Box[0].X + Box[2].X) / 2, (Box[0].Y + Box[2].Y) / 2);
        Check((bool)Call(Overlay, "Press", Box[0])!, "Pressing a selected title's corner should grab it");
        Call(Overlay, "DragTo", Centre + (Box[0] - Centre) * Factor);
        Call(Overlay, "Release");
        Pump(200);
    }

    private static void CheckLeavingBox(MainWindow Window, MainViewModel Editor)
    {
        TimelineClip Video = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        Editor.Select([Video], Video);
        Pump(300);
        double Before = Video.Zoom;
        TextBox Box = Visuals(Window).OfType<TextBox>().First(Item => Item is { Tag: "Zoom", IsVisible: true });
        System.Windows.Input.Keyboard.Focus(Box);
        Check(Box.IsKeyboardFocused, "The zoom box should take the keyboard");
        Box.Text = "1.7";
        Visuals(Window).OfType<Sequence.App.Controls.TimelineView>().First().RaiseEvent(
            new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent });
        Editor.EndGesture();
        Check(System.Windows.Input.Keyboard.FocusedElement is not TextBox && !Box.IsFocused, "Clicking the timeline should leave the text box");
        Check(Math.Abs(Video.Zoom - 1.7) < 1e-6, $"Clicking the timeline should keep the typed zoom, got {Video.Zoom}");
        Editor.Undo();
        Check(Editor.Project.AllClips.First(Clip => Clip.Id == Video.Id).Zoom == Before, "One undo should take back the typed zoom");
    }

    private static void CheckTimelineTools(MainWindow Window, MainViewModel Editor, string Shot)
    {
        Sequence.App.Controls.TimelineView Timeline = Visuals(Window).OfType<Sequence.App.Controls.TimelineView>().First();
        TimelineClip Video = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        Editor.Select([Video], Video);
        Video.Animation.Add(new PropertyKeyframe("Opacity", 1, 1));
        Video.Animation.Add(new PropertyKeyframe("Opacity", 3, 0.5));
        Video.Animation.Add(new PropertyKeyframe("Zoom", 1, 1));
        Video.Animation.Add(new PropertyKeyframe("Zoom", 2, 1.4));
        Editor.NotifyAnimation();
        Editor.PlayheadSeconds = Video.End + 2;
        Pump(300);
        Sequence.App.Controls.ClipLane Lane = Visuals(Window).OfType<Sequence.App.Controls.ClipLane>().First(Item => Item.Track?.Clips.Contains(Video) == true);
        List<(string? Property, double Y)> Rows = Lane.KeyRows(Video);
        Check(Rows.Select(Row => Row.Property).SequenceEqual(["Opacity", "Zoom"]), $"The selected clip should show a keyframe row per animated setting, got {string.Join(", ", Rows.Select(Row => Row.Property ?? "all"))}");
        double Pixels = Editor.PixelsPerSecond;
        Point Spot(string Property, double Time) => new(Lane.Bounds(Video).X + Time * Pixels, Rows.First(Row => Row.Property == Property).Y);
        Check(Lane.KeysAt(Video, Spot("Opacity", 1)) is ("Opacity", [{ Time: 1 }]), "Pressing a diamond should find its keyframe");

        Drag(Timeline, Editor, Lane, Video, Spot("Opacity", 1), 2);
        Check(Video.KeysFor("Opacity")[0].Time == 1, "A two pixel wobble shouldn't move a keyframe");
        Drag(Timeline, Editor, Lane, Video, Spot("Opacity", 1), 0.5 * Pixels + 1);
        double Moved = Video.KeysFor("Opacity")[0].Time;
        Check(Math.Abs(Moved - 1.5) < Editor.FrameSeconds / 2 + 1e-9 && Math.Abs(Moved / Editor.FrameSeconds - Math.Round(Moved / Editor.FrameSeconds)) < 1e-6,
            $"Dragging a keyframe half a second should land it on a frame near 1.5 s, got {Moved}");
        Check(Video.KeysFor("Zoom")[0].Time == 1, "Dragging an opacity key shouldn't move the zoom keys");
        Drag(Timeline, Editor, Lane, Video, Spot("Opacity", Moved), 50 * Pixels);
        Check(Math.Abs(Video.KeysFor("Opacity")[0].Time - (3 - Editor.FrameSeconds)) < 1e-6, "A keyframe should stop a frame before its neighbour");
        Editor.Undo();
        Video = Editor.SelectedClip!;
        Check(Math.Abs(Video.KeysFor("Opacity")[0].Time - Moved) < 1e-6, "Undo should put the keyframe back after one drag");
        Pump(200);
        Lane = Visuals(Window).OfType<Sequence.App.Controls.ClipLane>().First(Item => Item.Track?.Clips.Contains(Video) == true);
        Rows = Lane.KeyRows(Video);

        Editor.BeginGesture();
        Call(Timeline, "StartTimelineKeys", Lane, Video, Spot("Zoom", 2), 1, false);
        Rest(Timeline);
        Editor.EndGesture();
        Check(Editor.KeyframesFocused && Editor.SelectedKeyframes.Single().Property == "Zoom", "Clicking a keyframe should select it and give keyframes the Delete key");
        Editor.DeleteSelected(false);
        Check(Video.KeysFor("Zoom").Length == 1 && Editor.Project.AllClips.Contains(Video), "Delete should remove the keyframe, not the clip");
        Rows = Lane.KeyRows(Video);
        Check((bool)Call(Timeline, "StartTimelineKeys", Lane, Video, Spot("Opacity", 2.2), 2, false)!, "Double-clicking an empty part of a row should add a keyframe");
        Rest(Timeline);
        Check(Video.KeysFor("Opacity").Length == 3, "The double-click should have added an opacity keyframe");
        Editor.SelectedKeyframes.Clear();
        Editor.SelectedKeyframes.Add(Video.KeysFor("Opacity")[0]);
        ContextMenu Easing = (ContextMenu)Call(Timeline, "KeyMenu", Video)!;
        MenuItem Bounce = Easing.Items.OfType<MenuItem>().First(Item => (string)Item.Header == "Bounce");
        Bounce.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(Video.KeysFor("Opacity")[0].Easing == KeyEasing.Bounce, "The keyframe menu should change the easing");

        TimelineClip Still = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Image);
        Editor.Select([Still], Still);
        Editor.ApplyTransition(TransitionKind.WipeLeft);
        Pump(200);
        Check(Lane.TransitionBand(Still) is { } Band && Math.Abs(Band.X - Still.Start * Pixels) < 1, "A transition on a cut should show as a band on the timeline");
        double Length = Still.TransitionSeconds;
        Drag(Timeline, Editor, Lane, Still, new Point(Lane.TransitionBand(Still)!.Value.Right, 6), 0.5 * Pixels);
        Check(Math.Abs(Still.TransitionSeconds - (Length + 0.5)) < 0.02, $"Dragging the transition's edge should lengthen it, went from {Length} to {Still.TransitionSeconds}");
        Editor.Select([Video], Video);
        Pump(400);
        Render(Window, Path.ChangeExtension(Shot, ".timeline-keys.png"));

        MediaAsset Film = Video.Asset!;
        int Root = Editor.AssetView.Cast<MediaAsset>().Count();
        Editor.NewBin("Footage");
        Editor.MoveToBin([Film], "Footage");
        Check(Editor.AssetView.Cast<MediaAsset>().Count() == Root - 1 && Editor.ChildBins.Single() is { Name: "Footage", Count: 1 }, "Moving a clip into a bin should take it off the top level");
        Editor.CurrentBin = "Footage";
        Check(Editor.AssetView.Cast<MediaAsset>().Single() == Film && Editor.InBin, "Opening the bin should show what's in it");
        Editor.RenameBin("Footage", "Day 1");
        Check(Film.Bin == "Day 1" && Editor.CurrentBin == "Day 1", "Renaming a bin should move its media with it");
        Editor.SetLabel([Film], "Green");
        Editor.ToggleFavorite([Film]);
        Editor.SetNotes(Film, "Best take of the harbour");
        Editor.CurrentBin = "";
        Editor.SearchText = "harbour";
        Check(Editor.AssetView.Cast<MediaAsset>().Single() == Film, "Search should find notes in any bin");
        Editor.SearchText = "";
        Editor.AssetFilter = "Favorites";
        Check(Editor.AssetView.Cast<MediaAsset>().All(Asset => Asset.Favorite), "The favourites filter should only show favourites");
        Editor.AssetFilter = "All";
        Film.MarkIn = 1;
        Film.MarkOut = 3;
        Editor.MakeSubclip(Film);
        MediaAsset Part = Editor.Project.Assets.Single(Asset => Asset.IsSubclip);
        Editor.AppendAsset(Part);
        TimelineClip Placed = Editor.Project.AllClips.First(Clip => Clip.Asset == Part && Clip.Kind == MediaKind.Video);
        Check(Placed.InPoint == 1 && Math.Abs(Placed.Duration - 2) < 1e-6 && Part.Bin == "Day 1", "A subclip should drop in with only its marked part");
        Editor.CurrentBin = "Day 1";
        Editor.MediaAsList = true;
        Editor.SortMedia("Duration");
        Pump(300);
        Sequence.App.Controls.MediaPoolPanel Pool = Visuals(Window).OfType<Sequence.App.Controls.MediaPoolPanel>().First();
        RenderElement(Pool, Path.ChangeExtension(Shot, ".bins.png"));
        Editor.MediaAsList = false;
        Editor.CurrentBin = "";
        Editor.DeleteBin("Day 1");
        Check(Film.Bin.Length == 0 && Editor.Project.Bins.Count == 0, "Removing a bin should keep its media");

        string Exchange = Path.Combine(Path.GetDirectoryName(Shot)!, "exchange.xml");
        Guid Main = Editor.Project.OpenSequenceId;
        int Sequences = Editor.Project.Sequences.Count;
        Editor.ExportTimeline(Exchange);
        Editor.ImportTimeline(Exchange);
        Check(Editor.Project.Sequences.Count == Sequences + 1 && Editor.Project.Tracks.SelectMany(Track => Track.Clips).Count(Clip => Clip.Kind == MediaKind.Video) >= 2,
            $"Exporting and importing the timeline should bring it back as a new timeline: {Editor.Status}");
        Editor.OpenSequence(Main);

        Transcriber.Save(Film, [new(0.4, 0.8, "Welcome"), new(0.8, 1.1, "to"), new(1.1, 1.6, "the"), new(1.6, 2.2, "harbour."), new(4.0, 4.4, "It's"), new(4.4, 5.0, "early.")]);
        Editor.Select([], null);
        TranscriptWindow Words = new(Editor) { Owner = Window };
        Render(Words, Path.ChangeExtension(Shot, ".transcript.png"));
        Check(Words.Lines.Count >= 2 && Words.Lines[0].Text == "Welcome to the harbour." && Words.Lines[1].Text == "It's early." && Words.Lines[0].Time.Contains('–'),
            $"The transcript should list each line with its time, got {string.Join(" | ", Words.Lines.Select(Line => $"{Line.Time} {Line.Text}"))}");
        Words.Lines[0].Text = "Welcome to the harbor.";
        Call(Words, "CaptionsClick", Words, new RoutedEventArgs());
        Call(Words, "CaptionsClick", Words, new RoutedEventArgs());
        List<TimelineClip> Captioned = [.. Editor.Project.Tracks.Where(Track => Track.IsCaptions).SelectMany(Track => Track.Clips)];
        Check(Captioned.Count(Caption => Caption.Text == "Welcome to the harbor.") == 1 && Captioned.Count(Caption => Caption.Text == "It's early.") == 1 && Captioned.All(Caption => Caption.Text != "Welcome to the harbour."),
            $"Edited lines should become captions, and adding them again should replace them, got {string.Join(" | ", Captioned.Select(Caption => Caption.Text))}");
        ((TextBox)Words.FindName("Find")).Text = "early";
        Pump(50);
        Check(System.Windows.Data.CollectionViewSource.GetDefaultView(Words.Lines).Cast<object>().Count() == 1, "Searching the transcript should show only the lines with those words");
        ((TextBox)Words.FindName("Find")).Text = "";
        ((CheckBox)Words.FindName("Karaoke")).IsChecked = true;
        Call(Words, "CaptionsClick", Words, new RoutedEventArgs());
        TimelineClip Sung = Editor.Project.Tracks.Where(Track => Track.IsCaptions).SelectMany(Track => Track.Clips).Single(Caption => Caption.Text == "It's early.");
        Check(Sung.TextKaraoke && Sung.WordTimes.Count == 2 && Math.Abs(Sung.WordTimes[1] - 0.4) < 0.01, $"Captions added with Highlight each word should be karaoke captions that know their word timing, got {string.Join(", ", Sung.WordTimes)}");
        Pump(200);
        Render(Words, Path.ChangeExtension(Shot, ".transcript-lines.png"));
        ((RadioButton)Words.FindName("TextTab")).IsChecked = true;
        Pump(100);
        Check(((TextBox)Words.FindName("Words")).Text.Contains("Welcome to the harbour.", StringComparison.Ordinal), "Edit by text should show the words on this timeline");
        Words.Close();

        Editor.Select([Sung], Sung);
        TextToSpeechWindow Speaker = new(Editor, Path.GetDirectoryName(Shot)!) { Owner = Window };
        Render(Speaker, Path.ChangeExtension(Shot, ".speech.png"));
        TextBox Said = (TextBox)Speaker.FindName("Words");
        Check(Said.Text == "It's early." && Said.IsReadOnly, $"Text to speech should offer to read the selected caption, got {Said.Text}");
        if (((ComboBox)Speaker.FindName("Voice")).Items.Count > 0)
        {
            int Tracks = Editor.Project.Tracks.Count;
            Call(Speaker, "AddClick", Speaker, new RoutedEventArgs());
            for (int Wait = 0; Wait < 100 && Editor.Project.Tracks.Count == Tracks; Wait++)
            {
                Pump(100);
            }

            TimelineClip? Voice = Editor.Project.Tracks.LastOrDefault(Track => Track.Kind == TrackKind.Audio)?.Clips.FirstOrDefault();
            Check(Voice is not null && Math.Abs(Voice.Start - Sung.Start) < 0.01 && Voice.Duration > 0.3, $"Reading a caption aloud should put the voice under it on a new track: {Editor.Status}");
            Editor.Undo();
            Editor.Undo();
        }
        else
        {
            Speaker.Close();
        }

        Editor.Undo();
        Editor.Undo();
        Editor.Undo();
    }

    private static void CheckProTools(MainWindow Window, MainViewModel Editor, string Shot)
    {
        Sequence.App.Controls.InspectorPanel Inspector = Visuals(Window).OfType<Sequence.App.Controls.InspectorPanel>().First();
        TimelineClip Video = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        Editor.Select([Video], Video);
        Editor.CopySelection();
        Render((Window)Activator.CreateInstance(typeof(PasteAttributesWindow), true)!, Path.ChangeExtension(Shot, ".paste-attributes.png"));

        Image Screen = (Image)Window.FindName("Screen");
        FullScreenWindow Full = new(Window, Screen) { Owner = Window };
        Full.Show();
        Pump(400);
        Check(((Image)Full.Content).Source == Screen.Source, "The full-screen viewer should show the same picture as the viewer");
        Full.Close();

        Editor.PlayheadSeconds = Video.Start + 0.5;
        Wait(Editor.GrabStillAsync());
        Check(Editor.StillViews.Single().Picture is not null, "A grabbed still should show in the gallery");
        Editor.CompareStill(Editor.Project.Stills[0]);
        Editor.Wipe = 0.4;
        Editor.AddModelMask(Sequence.App.Services.MaskStore.BuiltIn.Id);
        Wait(Editor.PickSubjectAtAsync(Editor.Project.CanvasWidth * 0.5, Editor.Project.CanvasHeight * 0.5));
        Check(Video.Masks.Any(Mask => Mask.IsModel) && Sequence.App.Services.MaskStore.Find(Video, Video.Masks.Last()) is not null, $"Picking a subject should mask it on every frame: {Editor.Status}");
        Tab(Inspector, "EffectsTab");
        Unfold(Inspector);
        RenderInspector(Inspector, Path.ChangeExtension(Shot, ".gallery.png"));
        Pump(400);
        Render(Window, Path.ChangeExtension(Shot, ".compare.png"));
        Editor.CompareStill(Editor.Project.Stills[0]);
        Tab(Inspector, "ClipTab");

        TimelineClip Sound = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Audio);
        Editor.Select([Sound], Sound);
        Editor.VoiceIsolated = true;
        Sound.DialogueLeveler = true;
        Unfold(Inspector);
        RenderInspector(Inspector, Path.ChangeExtension(Shot, ".voice.png"));
        Check(Editor.IsolationAmount == "Strong", "Turning voice isolation on should pick the middle strength");

        Editor.Select([Video], Video);
        Editor.DuplicateSelected();
        TimelineClip Copy = Editor.SelectedClip!;
        Track Upper = Editor.AddTrack(TrackKind.Video);
        Editor.MoveToTrack(Copy, Upper);
        Copy.Start = Video.Start;
        foreach (TimelineClip Partner in Editor.Partners(Copy))
        {
            Partner.Start = Video.Start;
        }

        Editor.NotifyTimelineChanged();
        Editor.Select([Video, Copy], Video);
        Wait(Editor.MakeMulticamAsync(false));
        Check(Editor.HasMulticam && Editor.IsMulticamSelected, $"Two angles should make a multicam clip: {Editor.Status}");
        Editor.PlayheadSeconds = Editor.SelectedClip!.Start + 0.5;
        Window.ShowMulticam(true);
        Pump(800);
        Check(Editor.AngleCells.Count == 2, "The multicam viewer should label both angles");
        Render(Window, Path.ChangeExtension(Shot, ".multicam.png"));
        Editor.SwitchAngle(1);
        Unfold(Inspector);
        RenderInspector(Inspector, Path.ChangeExtension(Shot, ".multicam-inspector.png"));
        Window.ShowMulticam(false);
        Editor.Loop = true;
        Check(Window.Commands.Find("loop") is { } Loop && Loop.Bindings.Count > 0, "Loop playback should have a shortcut");
        Editor.Loop = false;
    }

    private static void RenderElement(FrameworkElement Element, string FilePath)
    {
        RenderTargetBitmap Bitmap = new((int)Element.ActualWidth, Math.Max(1, (int)Element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        Bitmap.Render(Element);
        PngBitmapEncoder Encoder = new();
        Encoder.Frames.Add(BitmapFrame.Create(Bitmap));
        using FileStream Stream = File.Create(FilePath);
        Encoder.Save(Stream);
    }

    private static void Tab(Sequence.App.Controls.InspectorPanel Inspector, string Name)
    {
        ((RadioButton)Inspector.FindName(Name)).IsChecked = true;
        Pump(300);
    }

    private static void Unfold(DependencyObject Root)
    {
        foreach (Expander Fold in Visuals(Root).OfType<Expander>())
        {
            Fold.IsExpanded = true;
        }

        Pump(300);
    }

    private static void RenderInspector(Sequence.App.Controls.InspectorPanel Inspector, string FilePath)
    {
        FrameworkElement Page = (StackPanel)Visuals(Inspector).OfType<ScrollViewer>().First(Viewer => Viewer.Content is StackPanel).Content;
        RenderTargetBitmap Bitmap = new((int)Page.ActualWidth, Math.Max(1, (int)Page.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        System.Windows.Shapes.Rectangle Backdrop = new() { Width = Page.ActualWidth, Height = Page.ActualHeight, Fill = (Brush)Inspector.FindResource("PanelBrush") };
        Backdrop.Measure(new Size(Page.ActualWidth, Page.ActualHeight));
        Backdrop.Arrange(new Rect(0, 0, Page.ActualWidth, Page.ActualHeight));
        Bitmap.Render(Backdrop);
        Bitmap.Render(Page);
        PngBitmapEncoder Encoder = new();
        Encoder.Frames.Add(BitmapFrame.Create(Bitmap));
        using FileStream Stream = File.Create(FilePath);
        Encoder.Save(Stream);
    }

    private static void CheckNames(Window Window)
    {
        List<string> Unnamed = [];
        foreach (Control Item in Visuals(Window).OfType<Control>().Where(Item => Item.IsVisible && Item is System.Windows.Controls.Primitives.ButtonBase or ComboBox or TextBox or Slider))
        {
            if (Item.TemplatedParent is Control)
            {
                continue;
            }

            string Name = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(Item)?.GetName() ?? "";
            if (Name.Trim().Length == 0 || Name.All(Letter => Letter is >= '\uE000' and <= '\uF8FF' || char.IsWhiteSpace(Letter)))
            {
                DependencyObject? Up = System.Windows.Media.VisualTreeHelper.GetParent(Item);
                while (Up is not null and not FrameworkElement { Name.Length: > 0 })
                {
                    Up = System.Windows.Media.VisualTreeHelper.GetParent(Up);
                }

                Unnamed.Add($"{Item.GetType().Name} under {(Up as FrameworkElement)?.Name}");
            }
        }

        Check(Unnamed.Count == 0, $"Every control in {Window.GetType().Name} should have a name a screen reader can say, {Unnamed.Count} don't, the first is {Unnamed.FirstOrDefault()}");
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject Root)
    {
        for (int Index = 0; Index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(Root); Index++)
        {
            DependencyObject Child = System.Windows.Media.VisualTreeHelper.GetChild(Root, Index);
            yield return Child;
            foreach (DependencyObject Deeper in Visuals(Child))
            {
                yield return Deeper;
            }
        }
    }

    private static void CheckCommands(MainWindow Window)
    {
        List<string> Missing = [];
        foreach (MenuItem Item in Window.EditorMenu.Items.OfType<MenuItem>().SelectMany(Descendants))
        {
            if (Item.Items.Count == 0 && Item.Tag is not string && Item.Header is string Header && Item.IsEnabled && Item.ItemsSource is null && Item.Name.Length == 0 && Item.Parent is MenuItem { Name: not "ThemeMenu" })
            {
                Missing.Add(Header);
            }
            else if (Item.Tag is string Id && Window.Commands.Find(Id) is null && Item.Parent is MenuItem { Name: not "ThemeMenu" })
            {
                Missing.Add(Id);
            }
        }

        Check(Missing.Count == 0, $"Every menu action should be a command, these aren't: {string.Join(", ", Missing)}");
        string Folder = Path.Combine(Path.GetTempPath(), $"SequenceKeys-{Guid.NewGuid():N}");
        try
        {
            CommandTable Table = new(Window.Commands.Commands, Folder);
            EditorCommand Split = Table.Find("split")!;
            EditorCommand Duplicate = Table.Find("duplicate")!;
            Chord CtrlB = Chord.Parse("Ctrl+B")!.Value;
            Check(Table.Owner(CtrlB) == Split, "Ctrl+B should split by default");
            Check(Table.Bind(Duplicate, CtrlB) == Split && Table.Owner(CtrlB) == Duplicate && !Split.Bindings.Contains(CtrlB), "Binding a taken key should report and move it");
            Check(new CommandTable(Window.Commands.Commands, Folder).Owner(CtrlB) == Duplicate, "Shortcuts should be saved for the next session");
            Table.UsePreset("Premiere Pro");
            Check(Table.Owner(Chord.Parse("Ctrl+K")!.Value) == Split && Table.Owner(CtrlB) is null, "The Premiere preset should move split to Ctrl+K");
            Check(Chord.Parse("Ctrl+Shift+=") == new Chord(Key.OemPlus, ModifierKeys.Control | ModifierKeys.Shift) && Chord.Parse("Shift+Del")!.Value.ToString() == "Shift+Del", "Shortcut names should round-trip");
            Check(CommandPaletteWindow.Match(Table.Commands, "rip del").First().Id == "ripple-delete", "The palette should find ripple delete from part of its name");
            foreach (string Preset in CommandTable.PresetNames)
            {
                Table.UsePreset(Preset);
                string[] Clashes = Table.Commands.SelectMany(Command => Command.Bindings.Select(Binding => (Binding, Command.Id))).GroupBy(Pair => Pair.Binding)
                    .Where(Group => Group.Count() > 1).Select(Group => $"{Group.Key}: {string.Join(" and ", Group.Select(Pair => Pair.Id))}").ToArray();
                Check(Clashes.Length == 0, $"The {Preset} layout gives one key to two commands: {string.Join("; ", Clashes)}");
            }

            Table.UsePreset("Sequence");
        }
        finally
        {
            Directory.Delete(Folder, true);
            Window.Commands.UsePreset(Window.Commands.Preset);
        }

        static IEnumerable<MenuItem> Descendants(MenuItem Item) => Item.Items.OfType<MenuItem>().SelectMany(Descendants).Prepend(Item);
    }

    private static void CheckDiscord()
    {
        string Prefix = $"sequence-test-{Guid.NewGuid():N}-";
        using DiscordPresence Closed = new("123", Prefix);
        System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        Wait(Closed.SetEnabledAsync(true));
        Wait(Closed.ShowAsync("Editing a project", "Cutting"));
        Check(!Closed.IsConnected && Clock.ElapsedMilliseconds < 3000, $"Discord being closed shouldn't cause errors or long waits, it took {Clock.ElapsedMilliseconds} ms");

        List<int> Opcodes = [];
        List<string> Bodies = [];
        using System.IO.Pipes.NamedPipeServerStream Server = new($"{Prefix}0", System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        Task Listener = Task.Run(async () =>
        {
            await Server.WaitForConnectionAsync();
            byte[] Header = new byte[8];
            while (true)
            {
                try
                {
                    await Server.ReadExactlyAsync(Header);
                }
                catch (EndOfStreamException)
                {
                    return;
                }

                byte[] Body = new byte[BitConverter.ToInt32(Header, 4)];
                await Server.ReadExactlyAsync(Body);
                lock (Opcodes)
                {
                    Opcodes.Add(BitConverter.ToInt32(Header, 0));
                    Bodies.Add(System.Text.Encoding.UTF8.GetString(Body));
                }

                if (BitConverter.ToInt32(Header, 0) == 0)
                {
                    byte[] Ready = System.Text.Encoding.UTF8.GetBytes("{\"evt\":\"READY\"}");
                    await Server.WriteAsync(BitConverter.GetBytes(1).Concat(BitConverter.GetBytes(Ready.Length)).Concat(Ready).ToArray());
                }
            }
        });
        using DiscordPresence Open = new("123", Prefix);
        Wait(Open.ShowAsync("Editing a project", "Cutting", "editing"));
        Wait(Open.SetEnabledAsync(true));
        Check(Open.IsConnected, "Turning Discord on should connect");
        Wait(Open.SetEnabledAsync(false));
        Check(!Open.IsConnected, "Turning Discord off should disconnect");
        Listener.Wait(2000);
        lock (Opcodes)
        {
            Check(Opcodes.SequenceEqual([0, 1, 1]), $"Discord should get a handshake, the activity and a clear, got {string.Join(",", Opcodes)}");
            Check(Bodies[1].Contains("\"large_image\":\"sequence\"") && Bodies[1].Contains("\"small_image\":\"editing\""), $"The activity should name its art, got {Bodies[1]}");
            Check(Bodies[1].Contains($"\"url\":\"{Config.ReleasesUrl}/latest\""), $"The activity should link to the download, got {Bodies[1]}");
        }
    }

    private static void CheckLivePreview(MainWindow Window)
    {
        PlaybackEngine Engine = (PlaybackEngine)typeof(MainWindow).GetField("Engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Window)!;
        TimelineClip Video = Window.Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        Check(Engine.HasVideo, "The video engine should start in the editor");
        Window.Editor.PlayheadSeconds = Video.Start + 1;
        Pump(1500);
        Check(Engine.PresentedFrames > 0 && Math.Abs(Engine.ShownSeconds - (Video.InPoint + 1)) < 0.05, $"The viewer should show the frame under the playhead, it shows {Engine.ShownSeconds:0.000}s");
        long Before = Engine.PresentedFrames;
        long Readbacks = Gpu.Readbacks;
        Engine.Play();
        Pump(1000);
        Engine.Pause();
        Check(Engine.PresentedFrames - Before >= 20, $"Playback should keep presenting frames, it presented {Engine.PresentedFrames - Before} in a second");
        Check(Gpu.IsSoftware || Gpu.Readbacks == Readbacks, "Preview should never copy frames back to the CPU");
    }

    private static void CheckScrub(MainWindow Window)
    {
        PlaybackEngine Engine = (PlaybackEngine)typeof(MainWindow).GetField("Engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Window)!;
        MainViewModel Editor = Window.Editor;
        TimelineClip Video = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        foreach ((double From, double To, string Way) in new[] { (Video.Start + 7.5, Video.Start + 0.5, "backwards"), (Video.Start + 0.5, Video.Start + 7.5, "forwards") })
        {
            Editor.PlayheadSeconds = From;
            ((Sequence.App.Engine.FrameServer)typeof(PlaybackEngine).GetField("Frames", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Engine)!).Reset();
            Pump(800);
            long Before = Engine.PresentedFrames;
            Editor.Scrubbing = true;
            const int Steps = 60;
            int Exact = 0;
            int Heard = 0;
            FieldInfo SoundField = typeof(PlaybackEngine).GetField("Sound", BindingFlags.Instance | BindingFlags.NonPublic)!;
            for (int Step = 1; Step <= Steps; Step++)
            {
                Editor.PlayheadSeconds = Math.Round((From + (To - From) * Step / Steps) * 30) / 30;
                Pump(25);
                Exact += Math.Abs(Engine.ShownSeconds - (Video.InPoint + Editor.PlayheadSeconds - Video.Start)) < 0.02 ? 1 : 0;
                Heard += SoundField.GetValue(Engine) is Sequence.App.Engine.AudioPlayer { Playing: true } ? 1 : 0;
            }

            long During = Engine.PresentedFrames - Before;
            Editor.Scrubbing = false;
            Pump(300);
            Sequence.App.Engine.AudioPlayer? Player = SoundField.GetValue(Engine) as Sequence.App.Engine.AudioPlayer;
            Check(Player is null || Heard > Steps / 2 && !Player.Playing, $"Scrubbing should play bursts of sound while dragging and stop after, heard it on {Heard} of {Steps} steps");
            System.Diagnostics.Stopwatch Settle = System.Diagnostics.Stopwatch.StartNew();
            while (Math.Abs(Engine.ShownSeconds - (Video.InPoint + To - Video.Start)) > 0.05 && Settle.ElapsedMilliseconds < 5000)
            {
                Pump(20);
            }

            Console.WriteLine($"Scrubbing {Way}: {During} pictures, exact frame shown on {Exact} of {Steps} steps, sound on {Heard}, {Settle.ElapsedMilliseconds} ms to the exact frame after letting go");
            Check(During >= Steps / 2 && Settle.ElapsedMilliseconds < 1000, $"Scrubbing {Way} through a long-GOP clip should keep the viewer moving and land on the exact frame quickly");
        }
    }

    private static void CheckDropsWhilePlaying(MainWindow Window, string[] Files)
    {
        PlaybackEngine Engine = (PlaybackEngine)typeof(MainWindow).GetField("Engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Window)!;
        MainViewModel Editor = Window.Editor;
        string Saved = ProjectService.Serialize(Editor.Project);
        Editor.PlayheadSeconds = 0;
        Engine.Play();
        for (int Round = 0; Round < 4; Round++)
        {
            foreach (MediaAsset Asset in Wait(Window.ImportPathsAsync(Files)))
            {
                foreach (Track Target in Editor.Project.Tracks.ToList())
                {
                    Editor.PlaceAsset(Asset, Target, Round * 0.7 + Target.Clips.Count * 0.3);
                    Pump(15);
                }
            }

            Editor.AddTrack(TrackKind.Audio);
            Editor.AddTrack(TrackKind.Video);
        }

        Pump(1500);
        Engine.Pause();
        Check(Editor.Project.AllClips.Count() > 40, "Dropping clips while playing should add them");
        Editor.LoadProject(ProjectService.Relink(ProjectService.Deserialize(Saved)));
        Pump(500);
    }

    private static void CheckRenderQueue(MainViewModel Editor)
    {
        string Folder = Path.Combine(Path.GetTempPath(), $"SequenceQueue-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Folder);
        try
        {
            RenderQueue Queue = new(Folder);
            string Saved = ProjectService.Serialize(Editor.Project);
            RenderJob Job = Queue.Add(Editor.Project, Path.Combine(Folder, "queued.mp4"), FfmpegExportService.Presets[3], null);
            Editor.LoadProject(new ProjectState());
            while (Job.State == RenderState.Rendering && Job.Progress < 0.2)
            {
                Pump(50);
            }

            Queue.Pause(Job);
            Pump(300);
            double Held = Job.Progress;
            Pump(1200);
            Check(Job.State == RenderState.Paused && Job.Progress == Held, $"A paused export should stop rendering, it moved from {Held:P0} to {Job.Progress:P0}");
            Queue.Resume(Job);
            Wait(Queue.WhenIdleAsync());
            Check(Job.State == RenderState.Done && File.Exists(Job.OutputPath), $"Closing the project shouldn't stop its queued export, it ended {Job.State}: {Job.Message}");

            string Crashed = Path.Combine(Folder, "crashed");
            Directory.CreateDirectory(Crashed);
            RenderJob Interrupted = new() { Name = "Interrupted", OutputPath = Path.Combine(Folder, "resumed.mp4"), PresetName = "Fastest", ProjectJson = Saved, State = RenderState.Rendering, Progress = 0.4 };
            File.WriteAllText(Path.Combine(Crashed, "render-queue.json"), System.Text.Json.JsonSerializer.Serialize(new[] { Interrupted }));
            RenderQueue Restored = new(Crashed);
            Check(Restored.Jobs is [{ State: RenderState.Queued }], "An export that was rendering when Sequence closed should be queued again");
            Restored.Start();
            Wait(Restored.WhenIdleAsync());
            Check(Restored.Jobs[0].State == RenderState.Done && File.Exists(Restored.Jobs[0].OutputPath), $"A restarted export should finish, it ended {Restored.Jobs[0].State}: {Restored.Jobs[0].Message}");
            Editor.LoadProject(ProjectService.Deserialize(Saved));
        }
        finally
        {
            Directory.Delete(Folder, true);
        }
    }

    private static void CheckEditing(MainViewModel Editor)
    {
        int Count = Editor.Project.AllClips.Count();
        TimelineClip Video = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        Check(Video.IsLinked && Editor.Partners(Video).Count() == 1, "Video with sound should land with a linked audio clip");

        Editor.SelectedClip = Video;
        Editor.PlayheadSeconds = Video.Start + 2;
        Check(Editor.Split() && Editor.Project.AllClips.Count() == Count + 2, "Split should cut the clip and its linked audio");
        Editor.Undo();
        Check(Editor.Project.AllClips.Count() == Count, "Undo should bring back the uncut clip");
        Editor.Redo();
        Check(Editor.Project.AllClips.Count() == Count + 2, "Redo should cut it again");
        Editor.Undo();

        Track Music = Editor.AudioTracks.Last();
        MediaAsset Song = Music.Clips[0].Asset!;
        Editor.PlaceAsset(Song, Music, 1);
        Check(Music.Clips.Count == 2 && Math.Abs(Music.Clips[0].Duration - 1) < 0.001, "Dropping over a clip should trim what was underneath");
        Editor.Undo();
        Track Restored = Editor.AudioTracks.Last();
        int Tracks = Editor.Project.Tracks.Count;
        Track Extra = Editor.AddTrack(TrackKind.Audio);
        Editor.DeleteTrack(Extra);
        Check(Editor.Project.Tracks.Count == Tracks
            && Editor.AudioTracks.Select(Track => Track.Name).SequenceEqual(Enumerable.Range(1, Editor.AudioTracks.Count()).Select(Index => $"A{Index}")),
            "Deleting a track should remove it and keep names in order");
        Check(Restored.Clips.Count == 1 && Math.Abs(Restored.Clips[0].Duration - Song.Duration) < 0.001, "Undo should restore the overwritten clip");

        Video = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        Editor.SelectedClip = Video;
        Count = Editor.Project.AllClips.Count();
        Editor.DuplicateSelected();
        Check(Editor.Project.AllClips.Count() == Count + 2, "Duplicate should copy linked video and audio");
        Editor.Undo();

        Video = Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        Check(Editor.ClipAt(Editor.TrackOf(Video), Video.Start + 0.1) == Video, "The timeline index should resolve clips at the playhead");
        Track Locked = Editor.TrackOf(Video);
        Locked.Locked = true;
        Editor.SelectedClip = Video;
        Count = Editor.Project.AllClips.Count();
        Editor.DeleteSelected(false);
        Check(Editor.Project.AllClips.Count() == Count, "Locked tracks should reject destructive edits");
        Locked.Locked = false;

        Editor.PlayheadSeconds = 0.5;
        Editor.AddMarker();
        Editor.SetRangeIn();
        Editor.PlayheadSeconds = 1.5;
        Editor.SetRangeOut();
        ProjectState Saved = ProjectService.Deserialize(ProjectService.Serialize(Editor.Project));
        Check(Saved.Markers.Count == 1 && Saved.RangeIn == 0.5 && Saved.RangeOut == 1.5, "Markers and timeline ranges should survive a project round trip");
    }

    private static void CheckCuts()
    {
        MainViewModel Editor = new();
        foreach (MediaAsset Asset in MediaImportService.CreateAssets([@"C:\Clips\A.mp4", @"C:\Clips\B.mp4", @"C:\Clips\C.mp4"]))
        {
            Editor.AppendAsset(Asset);
        }

        List<TimelineClip> Clips = [.. Editor.Project.Tracks[0].Clips];
        foreach ((double Time, int Index) in new[] { (5.0, 0), (15.0, 1), (25.0, 2) })
        {
            List<Layer> Layers = RenderPlan.At(Editor.Project, Time);
            Check(Layers is [{ } Only] && Only.Clip == Clips[Index] && Math.Abs(Only.SourceTime - (Time - Clips[Index].Start)) < 1e-9, $"The frame at {Time}s should come from clip {Index + 1}");
        }

        Clips[1].Transition = TransitionKind.Dissolve;
        Clips[1].TransitionSeconds = 1;
        List<Layer> Mixed = RenderPlan.At(Editor.Project, Clips[1].Start + 0.5);
        Check(Mixed.Count == 2 && Mixed[0].Clip == Clips[0] && Mixed[0].Alpha == 1 && Math.Abs(Mixed[1].Alpha - 0.5) < 1e-9, "A dissolve should draw the outgoing clip under the incoming one at half strength");
        Check(RenderPlan.Upcoming(Editor.Project, Clips[2].Start - 1, 2).Single() == Clips[2], "The next clip should be warmed up before its cut");
    }

    private static void CheckRippleDelete()
    {
        MainViewModel Editor = new();
        foreach (MediaAsset Asset in MediaImportService.CreateAssets([@"C:\Clips\A.mp4", @"C:\Clips\B.mp4", @"C:\Clips\C.mp4"]))
        {
            Editor.Project.Assets.Add(Asset);
            Editor.AppendAsset(Asset);
        }

        List<double> Starts() => Editor.Project.Tracks.First(Track => Track.Kind == TrackKind.Video).Clips.Select(Clip => Clip.Start).Order().ToList();
        List<double> Before = Starts();

        Editor.SelectedClip = Editor.Project.Tracks.First(Track => Track.Kind == TrackKind.Video).Clips.First(Clip => Clip.Start == 0);
        Editor.DeleteSelected(true);
        Check(Starts().SequenceEqual([Before[0], Before[1]]), "Ripple delete should close the gap it leaves");
        Editor.Undo();
        Check(Starts().SequenceEqual(Before), "Undo should bring back a ripple-deleted clip and move the others back");

        Editor.SelectedClip = Editor.Project.Tracks.First(Track => Track.Kind == TrackKind.Video).Clips.First(Clip => Clip.Start == 0);
        Editor.DeleteSelected(false);
        Check(Starts().SequenceEqual([Before[1], Before[2]]), "A plain delete should leave the gap in place");

        Editor.Undo();
        Editor.Project.Markers.Add(new TimelineMarker { Time = 12 });
        Editor.Project.Markers.Add(new TimelineMarker { Time = 25 });
        ProjectState Range = ProjectService.CropToRange(Editor.Project, Before[0] + 5, Before[1] + 5);
        List<TimelineClip> Cropped = Range.Tracks.First(Track => Track.Kind == TrackKind.Video).Clips.OrderBy(Clip => Clip.Start).ToList();
        Check(Cropped.Count == 2 && Cropped[0].Start == 0 && Cropped[0].InPoint == 5 && Cropped[1].Start == 5 && Math.Abs(Range.Duration - 10) < 1e-9 && Cropped.All(Clip => Clip.Asset is not null),
            "Cropping to a range should trim the edge clips, shift them to zero and keep their media linked");
        Check(Range.Markers.Count == 1 && Math.Abs(Range.Markers[0].Time - 7) < 1e-9, "Cropping should keep markers inside the range and shift them");

        TimelineClip Middle = Editor.Project.AllClips.Single(Clip => Clip.Start == Before[1]);
        ProjectState Single = ProjectService.IsolateClips(Editor.Project, [Middle]);
        Check(Single.AllClips.Count() == 1 && Single.AllClips.Single() is { Start: 0, Asset: not null } Only && Only.Duration == Middle.Duration && Single.Markers.Count == 0,
            "Exporting one clip should leave just that clip, starting at zero");

        Editor.PlayheadSeconds = 0;
        Check(Editor.FindNext("b") && Editor.PlayheadSeconds == Before[1] && Editor.SelectedClip?.Name == "B", "Search should jump to and select a matching clip");
        Check(Editor.FindNext("MARKER") && Editor.PlayheadSeconds == 12 && Editor.FindNext("marker") && Editor.PlayheadSeconds == 25 && Editor.FindNext("marker") && Editor.PlayheadSeconds == 12,
            "Search should step through markers in order, ignore case and wrap around");
        Check(!Editor.FindNext("nothing like this"), "Search should report when nothing matches");
    }

    private static void CheckPlugins()
    {
        string Root = Path.Combine(Path.GetTempPath(), $"SequencePlugins-{Guid.NewGuid():N}");
        string Folder = Path.Combine(Root, "plugins");
        Directory.CreateDirectory(Folder);
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "RoughCutPlugin.dll"), Path.Combine(Folder, "RoughCutPlugin.dll"));
            File.Copy(Path.Combine(AppContext.BaseDirectory, "DuotonePlugin.dll"), Path.Combine(Folder, "DuotonePlugin.dll"));
            File.WriteAllBytes(Path.Combine(Folder, "Broken.dll"), [1, 2, 3, 4]);

            MainViewModel Editor = new();
            foreach (MediaAsset Asset in MediaImportService.CreateAssets([@"C:\Clips\A.mp4", @"C:\Clips\B.mp4", @"C:\Clips\C.mp4"]))
            {
                Editor.Project.Assets.Add(Asset);
                Editor.AppendAsset(Asset);
            }

            foreach (double Time in new[] { 3.0, 4.0, 25.0 })
            {
                Editor.Project.Markers.Add(new TimelineMarker { Time = Time });
            }

            PluginService Plugins = new(Root) { Project = new PluginProjectAccess(Editor) };
            Plugins.LoadFrom(Folder);
            Check(Plugins.Records.Single(Record => Record.FileName == "RoughCutPlugin.dll").State == PluginState.Loaded, "The sample plugin should load");
            Check(Plugins.Records.Single(Record => Record.FileName == "Broken.dll") is { State: PluginState.Failed, Message.Length: > 0 }, "A broken plugin should be listed as failed with a reason");

            int Tracks = Editor.Project.Tracks.Count;
            Wait(Plugins.Commands.Single().ExecuteAsync(new Dictionary<string, string>(), CancellationToken.None));
            List<TimelineClip> Cut = Editor.Project.Tracks.First().Clips.OrderBy(Clip => Clip.Start).ToList();
            Check(Editor.Project.Tracks.Count == Tracks + 1
                && Cut.Select(Clip => (Clip.Start, Clip.InPoint, Clip.OutPoint)).SequenceEqual([(31.0, 1.0, 7.0), (37.0, 3.0, 8.0)]),
                $"The rough cut should merge nearby markers and lay the pieces end to end, got {string.Join(", ", Cut.Select(Clip => $"{Clip.Start}:{Clip.InPoint}-{Clip.OutPoint}"))}");
            Editor.Undo();
            Check(Editor.Project.Tracks.Count == Tracks && Editor.Project.AllClips.Count() == 3 && Editor.Project.Markers.Count == 3, "One undo should take the whole rough cut back");

            bool Refused = false;
            try
            {
                Plugins.Project.Edit("Bad edit", Session =>
                {
                    Session.AddMarker(1, "Kept only if the edit succeeds");
                    Session.AddClip(new ClipRequest(0, Guid.NewGuid().ToString(), 0, 0, 1));
                });
            }
            catch (ArgumentException)
            {
                Refused = true;
            }

            Check(Refused && Editor.Project.Markers.Count == 3, "A plugin edit that fails partway should leave the project as it was");

            CheckShaderPlugin(Plugins);
            Plugins.SetEnabled(Plugins.Records.Single(Record => Record.FileName == "RoughCutPlugin.dll"), false);
            PluginService Restarted = new(Root);
            Restarted.LoadFrom(Folder);
            Check(Restarted.Records.Single(Record => Record.FileName == "RoughCutPlugin.dll").State == PluginState.Disabled && Restarted.Commands.Count == 0, "A plugin that was turned off should stay off after a restart");
        }
        finally
        {
            try
            {
                Directory.Delete(Root, true);
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static void CheckReopen(string Video)
    {
        string ProjectPath = Path.Combine(Path.GetTempPath(), $"SequenceReopen-{Guid.NewGuid():N}.sequence");
        MainViewModel Author = new();
        Author.LoadProject(new ProjectState { ProjectName = "Reopen" });
        MediaAsset Asset = MediaImportService.CreateAssets([Video])[0];
        Wait(Author.ImportAsync([Asset]));
        Author.AppendAsset(Asset);
        Wait(new ProjectService(Path.Combine(Path.GetTempPath(), $"SequenceReopenData-{Guid.NewGuid():N}")).CreateAsync(Author.Project, ProjectPath));
        MainWindow Host = new() { Width = 1400, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10_000, Top = -10_000, ShowInTaskbar = false };
        Host.Show();
        Pump(200);
        Wait(Dispatcher.CurrentDispatcher.InvokeAsync(() => Host.OpenProjectAsync(ProjectPath)).Task.Unwrap());
        Pump(2000);
        ProjectService Projects = (ProjectService)typeof(MainWindow).GetField("ProjectService", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Host)!;
        Check(!Projects.IsDirty(Host.Editor.Project), "Opening a project and changing nothing should leave it saved");
        string Other = Path.ChangeExtension(ProjectPath, ".other.sequence");
        File.Copy(ProjectPath, Other);
        ProjectLibrary.Add(Other);
        MenuItem FileMenu = Host.EditorMenu.Items.OfType<MenuItem>().First();
        FileMenu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, FileMenu));
        List<string> Recent = Host.RecentMenu.Items.OfType<RecentProject>().Select(Item => Item.FilePath).ToList();
        Check(Recent.Contains(Other) && !Recent.Contains(ProjectPath), "Open recent should list other projects but not the open one");
        File.Delete(Other);
        typeof(MainWindow).GetField("CloseConfirmed", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Host, true);
        Host.Close();
        File.Delete(ProjectPath);
    }

    private static void CheckQuickOpen(string Video, string Shot)
    {
        MainWindow Host = new() { Width = 1400, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10_000, Top = -10_000, ShowInTaskbar = false };
        Host.Show();
        Pump(200);
        Wait(Dispatcher.CurrentDispatcher.InvokeAsync(() => Host.QuickOpenAsync(Video)).Task.Unwrap());
        Pump(300);
        QuickOpenWindow Quick = Application.Current.Windows.OfType<QuickOpenWindow>().Last(Item => Item.Owner == Host);
        Quick.Left = -10_000;
        Quick.Mark(1, 3.5);
        Pump(400);
        Render(Quick, Shot);
        Check(Quick.Marked == (1, 3.5), "Quick open should keep the marks");
        Wait(Dispatcher.CurrentDispatcher.InvokeAsync(() => Host.StartProjectFromAsync(Quick.Asset, Quick.Marked.In, Quick.Marked.Out)).Task.Unwrap());
        Quick.Close();
        TimelineClip Placed = Host.Editor.Project.AllClips.First(Clip => Clip.Kind == MediaKind.Video);
        Check(Host.IsEditing && Placed.InPoint == 1 && Math.Abs(Placed.Duration - 2.5) < 1e-6 && Host.Editor.Project.CanvasWidth == Quick.Asset.Width
            && Host.Editor.Project.AllClips.Count(Clip => Clip.Kind == MediaKind.Audio) == 1,
            "A quick-opened clip should land on a new project's timeline with its marks and sound");
        DispatcherTimer Dismiss = new() { Interval = TimeSpan.FromMilliseconds(200) };
        Dismiss.Tick += (_, _) =>
        {
            foreach (PromptWindow Prompt in Application.Current.Windows.OfType<PromptWindow>().ToList())
            {
                Prompt.Close();
            }
        };
        Dismiss.Start();
        Call(Host, "CloseButtonClick", Host, new RoutedEventArgs());
        Pump(400);
        Check(Host.IsVisible && !Host.IsEditing, "The close button in the editor should go back to the projects screen, not quit");
        Call(Host, "CloseButtonClick", Host, new RoutedEventArgs());
        Pump(400);
        Dismiss.Stop();
        Check(!Host.IsVisible, "The close button on the projects screen should quit");
        Host.Close();
        foreach (QuickOpenWindow Left in Application.Current.Windows.OfType<QuickOpenWindow>().ToList())
        {
            Left.Close();
        }

        Pump(200);
    }

    private static void CheckShaderPlugin(PluginService Plugins)
    {
        Check(Plugins.Records.Single(Record => Record.FileName == "DuotonePlugin.dll").State == PluginState.Loaded && EffectCatalog.Find("plugin:sample.duotone") is not null,
            "A third-party shader effect should load into the effect list");
        ProjectState Project = new() { CanvasWidth = 160, CanvasHeight = 90, FramesPerSecond = 10 };
        TimelineClip Card = new() { Kind = MediaKind.Shape, OutPoint = 1, Shape = new ShapeStyle { Width = 160, Height = 90, Fill = "#4DD6FF" } };
        Project.Tracks[0].Clips.Add(Card);
        byte[] Plain;
        using (OffscreenRenderer Renderer = new(Project, new Dictionary<TimelineClip, GpuFrame?>()))
        {
            Plain = Renderer.RenderOne(0.5);
        }

        Card.Effects.Add(new ClipEffect { Kind = "plugin:sample.duotone" });
        using (OffscreenRenderer Renderer = new(Project, new Dictionary<TimelineClip, GpuFrame?>()))
        {
            byte[] Toned = Renderer.RenderOne(0.5);
            Check(!Toned.AsSpan().SequenceEqual(Plain) && !Compositor.ShaderErrors.ContainsKey("plugin:sample.duotone"), "A third-party shader effect should render");
        }

        string Output = Path.Combine(Path.GetTempPath(), $"SequenceDuotone-{Guid.NewGuid():N}.mp4");
        try
        {
            Project.EncoderPreference = "CPU (libx264)";
            Wait(new FfmpegExportService().ExportAsync(Project, Output, FfmpegExportService.Presets[4], new Progress<double>(), CancellationToken.None));
            Check(new FileInfo(Output).Length > 500, "A third-party shader effect should export");
        }
        finally
        {
            File.Delete(Output);
        }

        PluginRecord Duotone = Plugins.Records.Single(Record => Record.FileName == "DuotonePlugin.dll");
        Plugins.TurnOff(Duotone, "Smoke test");
        Check(EffectCatalog.Find("plugin:sample.duotone") is null, "Turning a plugin off should take its effects away");
        for (int Attempt = 0; Attempt < 20 && System.Runtime.Loader.AssemblyLoadContext.All.Any(Context => Context.Name == "DuotonePlugin"); Attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Check(!System.Runtime.Loader.AssemblyLoadContext.All.Any(Context => Context.Name == "DuotonePlugin"), "Turning a plugin off should unload it without a restart");
        Plugins.SetEnabled(Duotone, true);
        Check(Duotone.State == PluginState.Loaded && EffectCatalog.Find("plugin:sample.duotone") is not null, "Turning a plugin back on should load it again without a restart");
    }

    private static void CheckProjectFormat()
    {
        string Saved = ProjectService.Serialize(new ProjectState());
        int At = Saved.IndexOf("formatVersion");
        Check(At > 0 && At < Saved.IndexOf("projectName"), "Projects should lead with their format version");
        Check(ProjectService.Deserialize("""{ "projectName": "Old" }""").ProjectName == "Old", "Projects saved before format versions should still open");
        bool Refused = false;
        try
        {
            ProjectService.Deserialize("""{ "formatVersion": 99 }""");
        }
        catch (InvalidDataException)
        {
            Refused = true;
        }

        Check(Refused, "Projects from a newer Sequence should be refused instead of silently losing data");

        ProjectState Old = ProjectService.Deserialize(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "project-before-versions.sequence")));
        TimelineClip Video = Old.AllClips.Single(Clip => Clip.Kind == MediaKind.Video);
        Check(Old.FormatVersion == 1 && Old.CanvasHeight == 1920 && Old.Tracks.Count == 3 && Video.Keyframes.Count == 2 && Video.LinkId != Guid.Empty
            && Old.AllClips.Single(Clip => Clip.Kind == MediaKind.Text).Text == "Hello" && Old.RangeOut == 9 && Old.Markers.Single().Name == "Laugh",
            "A project from before format versions should open with everything in it");
        string Resaved = ProjectService.Serialize(Old);
        Check(ProjectService.Serialize(ProjectService.Deserialize(Resaved)) == Resaved, "Saving and reopening an older project should change nothing");
    }

    private static void CheckAiControl(MainWindow Window, string VideoPath, string Shot)
    {
        PluginProjectAccess Access = new(Window.Editor, Window);
        static bool Refused(Action Work)
        {
            try
            {
                Work();
                return false;
            }
            catch (Exception Error) when (Error is ArgumentException or InvalidOperationException)
            {
                return true;
            }
        }

        Check(Config.CommandsWithWindows.All(Id => Window.Commands.Find(Id) is not null), "Every command kept from AI apps should exist");
        Check(Refused(() => Access.Edit("Nowhere", Editor => Editor.AddMarker(1, "Lost"))), "An AI app shouldn't edit when no project is open");
        string FilePath = Wait(Access.CreateAsync("AI cut", 1080, 1920, 30));
        Check(Window.IsEditing && File.Exists(FilePath), "An AI app should be able to start a project");
        AssetSnapshot Video = Wait(Access.ImportAsync([VideoPath])).Single();
        string First = "";
        Access.Edit("Clip", Editor => First = Editor.AddClip(new ClipRequest(0, Video.Id, 0, 0, 2)));
        Access.Select([First]);
        Access.RunCommand("duplicate");
        Check(Access.Read().Tracks[0].Clips.Count == 2, "An AI app should be able to run editor commands on a selection");
        Access.RunCommand("undo");
        Check(Access.Read().Tracks[0].Clips.Count == 1 && Refused(() => Access.RunCommand("export")), "Undo should work from an AI app, and commands that open windows should be refused");
        Check(Refused(() => Wait(Access.CreateAsync("Another", 1080, 1920, 30))), "Unsaved work should be saved before another project opens");
        Check(Wait(Access.SaveAsync()) == FilePath, "Saving should keep the project where it is");
        Access.Select([First]);
        string Said = Access.RunCommand("stabilize");
        WorkState Early = Wait(Access.WaitAsync(0, CancellationToken.None));
        WorkState Late = Wait(Access.WaitAsync(50, CancellationToken.None));
        Check(!Early.CommandsDone && !Early.Done && Late.Done && Late.Status != Said && !Late.Status.EndsWith('\u2026'), $"Waiting should last until a background command has finished, got {Early} then {Late}");
        Wait(Access.SaveAsync());
        Wait(Access.OpenAsync(FilePath));
        Check(Access.Read().Tracks[0].Clips.Count == 1, "An AI app should be able to open a saved project");

        string Output = Path.Combine(Path.GetDirectoryName(FilePath)!, "AI cut.mp4");
        File.WriteAllText(Output, "keep me");
        string Exported = Access.Export(Output, "Fastest", false);
        RenderQueue Queue = (RenderQueue)typeof(MainWindow).GetField("Queue", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Window)!;
        ExportState Finished = Wait(Access.WaitAsync(50, CancellationToken.None)).Exports.Last();
        Check(Finished is { State: "Done", Finished: true } && Finished.FilePath == Exported && !Queue.HasWork, $"Waiting should last until an export has finished and say where it went, got {Finished}");
        Check(Exported != Output && new FileInfo(Exported).Length > 1000 && File.ReadAllText(Output) == "keep me", "Exporting should finish without replacing a file that was there");
        ProjectLibrary.Remove(FilePath);
        List<string> Known = ProjectLibrary.Recent();
        ProjectLibrary.Keep([FilePath, .. Known]);
        Check(ProjectLibrary.Recent().SequenceEqual([.. Known, FilePath]), "Projects in the old folder should stay listed after choosing another, behind the recent ones");
        typeof(MainWindow).GetMethod("ShowLibrary", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Window, null);
        Pump(500);
        Sequence.App.Controls.LibraryView Library = Visuals(Window).OfType<Sequence.App.Controls.LibraryView>().Single();
        Check(((Button)Library.FindName("ChangeFolder")).IsVisible && ((TextBlock)Library.FindName("Summary")).Text.EndsWith($"New projects are kept in {ProjectLibrary.DefaultFolder}", StringComparison.Ordinal),
            "Where new projects are kept should show and be changeable once there are projects");
        Render(Window, Shot);
    }

    private static void CheckUpdates()
    {
        const string Json = """
            {
              "tag_name": "v99.0.0",
              "name": "Sequence 0.3.0",
              "body": "Release notes",
              "html_url": "https://github.com/zlpds/Sequence/releases/tag/v0.3.0",
              "assets": [
                {
                  "name": "SequenceSetup.exe",
                  "browser_download_url": "https://github.com/zlpds/Sequence/releases/download/v0.3.0/SequenceSetup.exe",
                  "size": 1024,
                  "digest": "sha256:2151b604e3429bff440b9fbc03eb3617bc2603cda96c95b9bb05277f9ddba255"
                }
              ]
            }
            """;
        UpdateRelease Release = UpdateService.ParseRelease(Json);
        Check(UpdateService.CurrentVersion > new Version(0, 0, 0), "The app version should come from the shared build version");
        Check(UpdateService.IsNewer(Release.Tag, UpdateService.CurrentVersion) && !UpdateService.IsNewer("v0.0.1", UpdateService.CurrentVersion), "Update versions should compare numerically");
        Check(!UpdateService.Installing, "Sequence should open when nothing is being installed");
        using (new Mutex(false, Config.UpdateLockName))
        {
            Check(UpdateService.Installing, "Sequence should know when its installer is running");
        }

        Check(Release.Installer is { Size: 1024, Digest: not null }, "GitHub release assets should include the installer digest");

        List<System.Windows.Documents.Inline> Notes = PromptWindow.Format("**Full Changelog**: https://github.com/zlpds/Sequence/compare/v0.2.0...v0.3.0 and [notes](https://example.com)");
        Check(Notes.OfType<System.Windows.Documents.Bold>().Count() == 1 && Notes.OfType<System.Windows.Documents.Hyperlink>().Count() == 2, "Release notes should show bold text and clickable links");
    }

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }

    private static void Render(Window Target, string FilePath)
    {
        Target.WindowStartupLocation = WindowStartupLocation.Manual;
        Target.Left = -10_000;
        Target.ShowInTaskbar = false;
        Target.Show();
        Pump(300);
        RenderTargetBitmap Bitmap = new((int)Target.ActualWidth, (int)Target.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        Bitmap.Render(Target);
        PngBitmapEncoder Encoder = new();
        Encoder.Frames.Add(BitmapFrame.Create(Bitmap));
        using FileStream Stream = File.Create(FilePath);
        Encoder.Save(Stream);
        CheckNames(Target);
    }

    private static T Wait<T>(Task<T> Work)
    {
        Wait((Task)Work);
        return Work.Result;
    }

    private static void Wait(Task Work)
    {
        DispatcherFrame Frame = new();
        Work.ContinueWith(_ => Frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(Frame);
        Work.GetAwaiter().GetResult();
    }

    private static void Pump(int Milliseconds)
    {
        DispatcherFrame Frame = new();
        DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(Milliseconds) };
        Timer.Tick += (_, _) =>
        {
            Timer.Stop();
            Frame.Continue = false;
        };
        Timer.Start();
        Dispatcher.PushFrame(Frame);
    }

}
