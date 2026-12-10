using System.Windows;
using System.Windows.Controls;

namespace Sequence.App.Services;

internal interface IVideoPlayback
{
    event Action? Opened;

    string? SourcePath { get; }
    bool IsReady { get; }
    bool IsPlaying { get; }
    bool IsShown { set; }
    bool ScrubbingEnabled { set; }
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
