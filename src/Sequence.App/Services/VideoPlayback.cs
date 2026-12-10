using System.Windows;
using System.Windows.Controls;
using FlyleafLib.MediaPlayer;
using FlyleafConfig = FlyleafLib.Config;

namespace Sequence.App.Services;

internal interface IVideoPlayback
{
    event Action? Opened;

    string? SourcePath { get; }
    bool IsReady { get; }
    bool IsPlaying { get; }
    bool IsShown { set; }
    bool ScrubbingEnabled { set; }
    bool NeedsWarmup { get; }
    TimeSpan Position { get; set; }

    void Open(string FilePath);
    void Play();
    void Pause();
}

internal sealed class MediaElementPlayback : IVideoPlayback
{
    private readonly MediaElement Element;

    public MediaElementPlayback(MediaElement Element)
    {
        this.Element = Element;
        Element.MediaOpened += (_, _) =>
        {
            IsReady = true;
            Opened?.Invoke();
        };
        Element.MediaFailed += (_, _) => IsReady = false;
    }

    public event Action? Opened;

    public string? SourcePath { get; private set; }
    public bool IsReady { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool IsShown { set => Element.Visibility = value ? Visibility.Visible : Visibility.Hidden; }
    public bool ScrubbingEnabled { set => Element.ScrubbingEnabled = value; }
    public bool NeedsWarmup => true;
    public TimeSpan Position { get => Element.Position; set => Element.Position = value; }

    public void Open(string FilePath)
    {
        SourcePath = FilePath;
        IsReady = false;
        IsPlaying = false;
        Element.Source = new Uri(FilePath, UriKind.Absolute);
        Element.Play();
        Element.Pause();
    }

    public void Play()
    {
        Element.Play();
        IsPlaying = true;
    }

    public void Pause()
    {
        if (IsPlaying)
        {
            Element.Pause();
            IsPlaying = false;
        }
    }
}

internal sealed class FlyleafPlayback : IVideoPlayback, IDisposable
{
    private readonly Player Player;
    private readonly FrameBridge Bridge;
    private readonly Image Element;

    public FlyleafPlayback(Image Element)
    {
        this.Element = Element;
        FlyleafConfig Settings = new();
        Settings.Playback.AutoPlay = false;
        Settings.Playback.SeekAccurate = true;
        Settings.Playback.MinBufferDuration = TimeSpan.FromMilliseconds(Config.PlaybackBufferMilliseconds).Ticks;
        Settings.Video.MaxFrames = Config.PlaybackDecodedFrames;
        Player = new Player(Settings);
        Player.Renderer.AspectRatio = FlyleafLib.AspectRatio.Fill;
        Bridge = new FrameBridge(Player);
        Element.Source = Bridge.Image;
        Player.OpenCompleted += (_, Result) => Element.Dispatcher.BeginInvoke(() => Completed(Result.Url, Result.Error));
    }

    public event Action? Opened;

    public string? SourcePath { get; private set; }
    public bool IsReady { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool IsShown { set => Element.Visibility = value ? Visibility.Visible : Visibility.Hidden; }
    public bool ScrubbingEnabled { set { } }
    public bool NeedsWarmup => false;
    public TimeSpan Position { get => TimeSpan.FromTicks(Player.CurTime); set => Player.SeekAccurate((int)Math.Round(value.TotalMilliseconds)); }

    public static bool TryStart()
    {
        string Folder = Path.Combine(AppContext.BaseDirectory, Config.VideoLibraryFolder);
        if (!Directory.Exists(Folder))
        {
            return false;
        }

        try
        {
            FlyleafLib.Engine.Start(new FlyleafLib.EngineConfig { FFmpegPath = Folder, PluginsPath = null, DisableAudio = true, UIRefresh = false });
            FrameBridge.Initialize();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Open(string FilePath)
    {
        SourcePath = FilePath;
        IsReady = false;
        IsPlaying = false;
        Player.OpenAsync(FilePath, true, true, false, false);
    }

    public void Play()
    {
        Player.Play();
        IsPlaying = true;
    }

    public void Pause()
    {
        if (IsPlaying)
        {
            Player.Pause();
            IsPlaying = false;
        }
    }

    public void Dispose()
    {
        Bridge.Dispose();
        Player.Dispose();
    }

    private void Completed(string? Url, string? Error)
    {
        if (Error is not null || !string.Equals(Url, SourcePath, StringComparison.OrdinalIgnoreCase) || Player.VideoDemuxer.VideoStream is not { } Stream)
        {
            return;
        }

        Bridge.Resize((int)Stream.Width, (int)Stream.Height);
        IsReady = true;
        Opened?.Invoke();
    }
}
