using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Services;

public sealed class PlaybackEngine : IDisposable
{
    private sealed class Voice
    {
        public MediaPlayer Player { get; } = new();
        public TimelineClip? Clip { get; set; }
        public string? FilePath { get; set; }
        public bool Ready { get; set; }
        public bool Playing { get; set; }
        public bool HasStarted { get; set; }
        public Stopwatch SinceStart { get; } = new();
    }

    private readonly MainViewModel ViewModel;
    private readonly TimelinePlaybackClock Clock = new();
    private readonly Stopwatch SinceVideoSeek = new();
    private readonly Stopwatch SinceWaitStarted = new();
    private readonly Dictionary<Track, Voice> Voices = [];
    private readonly DispatcherTimer IdleTimer;
    private IVideoPlayback Video;
    private IVideoPlayback Standby;
    private TimelineClip? VideoClip;
    private TimelineClip? StandbyClip;
    private double LastPlayhead = -1;
    private double LastVideoPosition = -1;
    private double WaitFrom;
    private bool ForceSeek;
    private bool AudioSeekPending;
    private bool VideoHasStarted;
    private bool WaitingForVideo;

    public PlaybackEngine(MainViewModel ViewModel, MediaElement Primary, MediaElement Secondary)
        : this(ViewModel, new MediaElementPlayback(Primary), new MediaElementPlayback(Secondary))
    {
    }

    internal PlaybackEngine(MainViewModel ViewModel, IVideoPlayback Primary, IVideoPlayback Secondary)
    {
        this.ViewModel = ViewModel;
        Video = Primary;
        Standby = Secondary;
        Standby.IsShown = false;
        Primary.Opened += () => ForceSeek |= Video == Primary;
        Secondary.Opened += () => ForceSeek |= Video == Secondary;
        IdleTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(Config.IdleTickMilliseconds), DispatcherPriority.Render, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
    }

    public void Toggle()
    {
        if (ViewModel.IsPlaying)
        {
            Pause();
        }
        else
        {
            Play();
        }
    }

    public void Play()
    {
        bool Restarted = false;
        if (ViewModel.PlayheadSeconds >= ViewModel.DurationSeconds - 0.01)
        {
            ViewModel.PlayheadSeconds = 0;
            Restarted = true;
        }

        LastPlayhead = ViewModel.PlayheadSeconds;
        ForceSeek = Restarted;
        AudioSeekPending |= Restarted;
        Video.ScrubbingEnabled = false;
        ViewModel.IsPlaying = true;
        UseFrameClock(true);
        WaitForVideo();
    }

    public void Pause()
    {
        if (!ViewModel.IsPlaying)
        {
            return;
        }

        ViewModel.IsPlaying = false;
        UseFrameClock(false);
        WaitingForVideo = false;
        ViewModel.PlayheadSeconds = Math.Min(ViewModel.DurationSeconds, Clock.Pause());
        Video.Pause();
        StopVoices();
        Video.ScrubbingEnabled = true;
        LastPlayhead = ViewModel.PlayheadSeconds;
    }

    public void Dispose()
    {
        CompositionTarget.Rendering -= Render;
        IdleTimer.Stop();
        Video.Pause();
        Standby.Pause();
        foreach (Voice Voice in Voices.Values)
        {
            Voice.Player.Close();
        }

        Voices.Clear();
    }

    private void Render(object? Sender, EventArgs Event) => Tick();

    private void UseFrameClock(bool PerFrame)
    {
        CompositionTarget.Rendering -= Render;
        IdleTimer.IsEnabled = !PerFrame;
        if (PerFrame)
        {
            CompositionTarget.Rendering += Render;
        }
    }

    private void Tick()
    {
        if (Math.Abs(ViewModel.PlayheadSeconds - LastPlayhead) > 1e-6)
        {
            ForceSeek = true;
            AudioSeekPending = true;
            Clock.Seek(ViewModel.PlayheadSeconds);
            if (ViewModel.IsPlaying)
            {
                WaitForVideo();
            }
        }

        if (ViewModel.IsPlaying)
        {
            if (WaitingForVideo
                && (ViewModel.ViewerClip?.Kind != MediaKind.Video || SinceWaitStarted.Elapsed.TotalSeconds > Config.PlaybackStartTimeoutSeconds))
            {
                StartClock();
            }

            double Time = Clock.Position;
            if (Time >= ViewModel.DurationSeconds)
            {
                ViewModel.PlayheadSeconds = ViewModel.DurationSeconds;
                Pause();
            }
            else
            {
                ViewModel.PlayheadSeconds = Time;
            }
        }

        LastPlayhead = ViewModel.PlayheadSeconds;
        ViewModel.UpdateViewer();
        SyncVideo();
        if (!WaitingForVideo)
        {
            SyncAudio();
        }

        ForceSeek = false;
        if (ViewModel.IsPlaying && !WaitingForVideo)
        {
            AudioSeekPending = false;
        }
    }

    private void WaitForVideo()
    {
        Clock.Pause();
        Clock.Seek(ViewModel.PlayheadSeconds);
        StopVoices();
        WaitingForVideo = true;
        SinceWaitStarted.Restart();
    }

    private void StartClock()
    {
        WaitingForVideo = false;
        Clock.Start(ViewModel.PlayheadSeconds);
    }

    private void SyncVideo()
    {
        TimelineClip? Clip = ViewModel.ViewerClip?.Kind == MediaKind.Video ? ViewModel.ViewerClip : null;
        Prefetch(Clip);
        if (Clip is null)
        {
            Video.Pause();
            VideoClip = null;
            return;
        }

        if (Clip != VideoClip && Standby.IsReady && (Clip == StandbyClip || !SamePath(Clip.FilePath, Video.SourcePath) && SamePath(Clip.FilePath, Standby.SourcePath)))
        {
            Swap(Clip);
        }

        if (!SamePath(Clip.FilePath, Video.SourcePath))
        {
            VideoHasStarted = false;
            VideoClip = Clip;
            Video.Open(Clip.FilePath);
            return;
        }

        if (!Video.IsReady)
        {
            return;
        }

        double Target = ViewModel.SourceTimeAtPlayhead(Clip);
        double Position = Video.Position.TotalSeconds;
        double Drift = Position - Target;
        bool ShouldPlay = ViewModel.IsPlaying;
        bool Starting = ShouldPlay && !Video.IsPlaying;
        bool Settled = SinceVideoSeek.Elapsed.TotalSeconds >= Config.PlaybackVideoSettleSeconds;
        bool Cut = Clip != VideoClip && Math.Abs(Drift) > ViewModel.FrameSeconds;
        bool Lost = ShouldPlay && Settled && Math.Abs(Drift) > Config.PlaybackVideoDriftSeconds;
        bool StartDrifted = Starting && NeedsStartSeek(VideoHasStarted, Position, Target, ViewModel.FrameSeconds);
        bool Parked = !ShouldPlay && Math.Abs(Drift) > ViewModel.FrameSeconds / 2;
        bool Seeked = ForceSeek || Cut || Lost || StartDrifted || Parked;
        VideoClip = Clip;
        if (Seeked)
        {
            Video.Position = TimeSpan.FromSeconds(Target);
            SinceVideoSeek.Restart();
            WaitFrom = Target;
        }
        else if (ShouldPlay && Settled && !WaitingForVideo && Position != LastVideoPosition)
        {
            Clock.Nudge(Drift * Config.PlaybackClockFollowRate);
        }

        LastVideoPosition = Position;
        if (Starting)
        {
            WaitFrom = Seeked ? Target : Position;
            Video.Play();
            VideoHasStarted = true;
        }
        else if (!ShouldPlay)
        {
            Video.Pause();
        }
        else if (WaitingForVideo && Position > WaitFrom + 0.001)
        {
            StartClock();
        }
    }

    private void Prefetch(TimelineClip? Clip)
    {
        TimelineClip? Next = ViewModel.NextVisualClip();
        if (Next is not { Kind: MediaKind.Video } || Next == Clip || Clip is not null && Continues(Clip, Next))
        {
            return;
        }

        if (!SamePath(Next.FilePath, Standby.SourcePath))
        {
            StandbyClip = null;
            Standby.Open(Next.FilePath);
        }
        else if (Standby.IsReady && StandbyClip != Next)
        {
            Standby.Position = TimeSpan.FromSeconds(Next.InPoint);
            StandbyClip = Next;
        }
    }

    private void Swap(TimelineClip Clip)
    {
        bool Parked = Clip == StandbyClip;
        (Video, Standby) = (Standby, Video);
        Standby.Pause();
        Standby.IsShown = false;
        Standby.ScrubbingEnabled = true;
        Video.IsShown = true;
        Video.ScrubbingEnabled = !ViewModel.IsPlaying;
        VideoClip = Parked ? Clip : null;
        VideoHasStarted = Parked;
        StandbyClip = null;
        LastVideoPosition = -1;
    }

    private void SyncAudio()
    {
        ProjectState Project = ViewModel.Project;
        List<Track> Tracks = ViewModel.AudioTracks.ToList();
        foreach (Track Stale in Voices.Keys.Except(Tracks).ToList())
        {
            Voices[Stale].Player.Close();
            Voices.Remove(Stale);
        }

        bool AnySolo = Tracks.Any(Track => Track.Solo);
        if (!ViewModel.IsPlaying)
        {
            foreach (Track Track in Tracks)
            {
                Track.Meter = Math.Max(0, Track.Meter - 0.02);
            }

            Project.MasterMeter = Math.Max(0, Project.MasterMeter - 0.02);
            return;
        }

        double Time = ViewModel.PlayheadSeconds;
        double MasterLevel = 0;
        foreach (Track Track in Tracks)
        {
            if (!Voices.TryGetValue(Track, out Voice? Voice))
            {
                Voice = new Voice();
                Voice Owner = Voice;
                Voice.Player.MediaOpened += (_, _) => Owner.Ready = true;
                Voices[Track] = Voice;
            }

            TimelineClip? Clip = ViewModel.ClipAt(Track, Time);
            TimelineClip? Previous = Voice.Clip;
            bool ClipChanged = Previous != Clip;
            bool Seamless = ClipChanged && Previous is not null && Clip is not null && Continues(Previous, Clip);
            Voice.Clip = Clip;
            string? Source = Clip?.Asset?.AudioProxyPath ?? Clip?.FilePath;

            double Level = 0;
            if (Clip is null)
            {
                Stop(Voice);
            }
            else if (!SamePath(Source, Voice.FilePath))
            {
                Stop(Voice);
                Voice.FilePath = Source;
                Voice.Ready = false;
                Voice.HasStarted = false;
                Voice.Player.Open(new Uri(Source!, UriKind.Absolute));
            }
            else if (Voice.Ready)
            {
                double Local = Time - Clip.Start;
                double SourceTime = Clip.InPoint + Local;
                double Gain = Clip.Volume
                    * Track.GainWith(AnySolo)
                    * Clip.FadeLevelAt(Local)
                    * AudioCrossfade.LevelAt(Project, Track, Clip, Time, AnySolo);
                Voice.Player.Volume = Math.Clamp(Gain * Project.MasterGain, 0, 1);
                Voice.Player.Balance = Track.Pan;

                bool Settled = Voice.SinceStart.Elapsed.TotalSeconds > Config.PlaybackAudioSettleSeconds;
                bool Drifted = Settled && Math.Abs(Voice.Player.Position.TotalSeconds - SourceTime) > Config.PlaybackAudioDriftSeconds;
                bool StartDrifted = !Voice.Playing && NeedsStartSeek(Voice.HasStarted, Voice.Player.Position.TotalSeconds, SourceTime, ViewModel.FrameSeconds);
                if (AudioSeekPending || StartDrifted || Drifted || (ClipChanged && !Seamless))
                {
                    Voice.Player.Position = TimeSpan.FromSeconds(SourceTime);
                    Voice.SinceStart.Restart();
                }

                if (!Voice.Playing)
                {
                    Voice.Player.Play();
                    Voice.Playing = true;
                    Voice.HasStarted = true;
                }

                Level = PeakAt(Clip.Asset?.Peaks, SourceTime) * Gain;
            }

            Track.Meter = Math.Max(MeterScale(Level), Track.Meter - 0.02);
            MasterLevel = Math.Max(MasterLevel, Level * Project.MasterGain);
        }

        Project.MasterMeter = Math.Max(MeterScale(MasterLevel), Project.MasterMeter - 0.02);
    }

    private void StopVoices()
    {
        foreach (Voice Voice in Voices.Values)
        {
            Stop(Voice);
        }
    }

    private static void Stop(Voice Voice)
    {
        if (Voice.Playing)
        {
            Voice.Player.Pause();
            Voice.Playing = false;
        }
    }

    private bool Continues(TimelineClip Previous, TimelineClip Clip)
    {
        return SamePath(Previous.FilePath, Clip.FilePath)
            && Math.Abs(Previous.End - Clip.Start) <= ViewModel.FrameSeconds
            && Math.Abs(Previous.OutPoint - Clip.InPoint) <= ViewModel.FrameSeconds;
    }

    private static bool SamePath(string? Left, string? Right) => string.Equals(Left, Right, StringComparison.OrdinalIgnoreCase);

    private static double PeakAt(float[]? Peaks, double Seconds)
    {
        if (Peaks is null)
        {
            return 0;
        }

        int Index = (int)(Seconds * Config.PeaksPerSecond);
        double Peak = 0;
        for (int Offset = Math.Max(0, Index - 2); Offset < Math.Min(Peaks.Length, Index + 3); Offset++)
        {
            Peak = Math.Max(Peak, Peaks[Offset]);
        }

        return Peak;
    }

    private static double MeterScale(double Level)
    {
        return Level <= 0 ? 0 : Math.Clamp((20 * Math.Log10(Level) - Config.SilenceDb) / (6 - Config.SilenceDb), 0, 1);
    }

    internal static bool NeedsStartSeek(bool HasStarted, double Current, double Target, double FrameSeconds)
    {
        double Tolerance = HasStarted ? Config.PlaybackResumeToleranceSeconds : FrameSeconds / 2;
        return Math.Abs(Current - Target) > Tolerance;
    }
}
