using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Services;

public sealed class PlaybackEngine : IDisposable
{
    private sealed class Deck
    {
        public Deck()
        {
            Player.MediaOpened += (_, _) => Ready = true;
        }

        public MediaPlayer Player { get; } = new();
        public string? FilePath { get; private set; }
        public bool Ready { get; private set; }

        public void Open(string FilePath)
        {
            this.FilePath = FilePath;
            Ready = false;
            Player.Open(new Uri(FilePath, UriKind.Absolute));
        }
    }

    private sealed class Voice
    {
        public Deck Active { get; set; } = new();
        public Deck Spare { get; set; } = new();
        public TimelineClip? Clip { get; set; }
        public TimelineClip? SpareClip { get; set; }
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
    private bool StandbyWarm;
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
        ParkStandby();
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
            Close(Voice);
        }

        Voices.Clear();
        (Video as IDisposable)?.Dispose();
        (Standby as IDisposable)?.Dispose();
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
        ParkStandby();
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
        if (Clip is null)
        {
            Prefetch(null);
            Video.Pause();
            VideoClip = null;
            Clock.Follow(0);
            return;
        }

        bool InStandby = Clip != VideoClip && (Clip == StandbyClip || !SamePath(Clip.FilePath, Video.SourcePath) && SamePath(Clip.FilePath, Standby.SourcePath));
        if (InStandby && !Standby.IsReady)
        {
            Video.Pause();
            return;
        }

        if (InStandby)
        {
            Swap(Clip);
        }

        Prefetch(Clip);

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
        bool Cut = Clip != VideoClip && !(VideoClip is not null && Continues(VideoClip, Clip)) && Math.Abs(Drift) > ViewModel.FrameSeconds;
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
            Clock.Follow(Drift);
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
            Standby.Pause();
            Standby.ScrubbingEnabled = !ViewModel.IsPlaying;
            Standby.Position = TimeSpan.FromSeconds(ViewModel.IsPlaying && Standby.NeedsWarmup ? Math.Max(0, Next.InPoint - Config.PlaybackWarmupSeconds) : Next.InPoint);
            StandbyClip = Next;
            StandbyWarm = false;
        }
        else if (StandbyClip == Next && Standby.NeedsWarmup && ViewModel.IsPlaying && !WaitingForVideo)
        {
            double Remaining = Next.Start - ViewModel.PlayheadSeconds;
            if (!StandbyWarm && !Standby.IsPlaying && Remaining <= Config.PlaybackWarmupLeadSeconds)
            {
                Standby.Play();
            }
            else if (!StandbyWarm && Standby.IsPlaying && Standby.Position.TotalSeconds >= Next.InPoint - ViewModel.FrameSeconds)
            {
                Standby.Pause();
                StandbyWarm = true;
            }
        }
    }

    private void ParkStandby()
    {
        if (Standby.NeedsWarmup)
        {
            Standby.Pause();
            StandbyClip = null;
            StandbyWarm = false;
        }
    }

    private void Swap(TimelineClip Clip)
    {
        bool Parked = Clip == StandbyClip && (StandbyWarm || !ViewModel.IsPlaying || !Standby.NeedsWarmup);
        (Video, Standby) = (Standby, Video);
        Standby.Pause();
        Standby.IsShown = false;
        Standby.ScrubbingEnabled = true;
        Video.IsShown = true;
        Video.ScrubbingEnabled = !ViewModel.IsPlaying;
        VideoClip = Parked ? Clip : null;
        VideoHasStarted = Parked;
        StandbyClip = null;
        StandbyWarm = false;
        LastVideoPosition = -1;
    }

    private void SyncAudio()
    {
        ProjectState Project = ViewModel.Project;
        List<Track> Tracks = ViewModel.AudioTracks.ToList();
        foreach (Track Stale in Voices.Keys.Except(Tracks).ToList())
        {
            Close(Voices[Stale]);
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
                Voices[Track] = Voice;
            }

            TimelineClip? Clip = ViewModel.ClipAt(Track, Time);
            TimelineClip? Previous = Voice.Clip;
            bool ClipChanged = Previous != Clip;
            bool Seamless = ClipChanged && Previous is not null && Clip is not null && Continues(Previous, Clip);
            bool Parked = false;
            Voice.Clip = Clip;
            string? Source = AudioSource(Clip);
            if (Clip is not null && !SamePath(Source, Voice.Active.FilePath) && SamePath(Source, Voice.Spare.FilePath) && Voice.Spare.Ready)
            {
                Stop(Voice);
                (Voice.Active, Voice.Spare) = (Voice.Spare, Voice.Active);
                Parked = Clip == Voice.SpareClip;
                Voice.HasStarted = Parked;
                Voice.SpareClip = null;
            }

            PrefetchAudio(Voice, Track, Time);
            Deck Active = Voice.Active;
            double Level = 0;
            if (Clip is null)
            {
                Stop(Voice);
            }
            else if (!SamePath(Source, Active.FilePath))
            {
                Stop(Voice);
                Voice.HasStarted = false;
                Active.Open(Source!);
            }
            else if (Active.Ready)
            {
                double Local = Time - Clip.Start;
                double SourceTime = Clip.InPoint + Local;
                double Gain = Clip.Volume
                    * Track.GainWith(AnySolo)
                    * Clip.FadeLevelAt(Local)
                    * AudioCrossfade.LevelAt(Project, Track, Clip, Time, AnySolo);
                Active.Player.Volume = Math.Clamp(Gain * Project.MasterGain, 0, 1);
                Active.Player.Balance = Track.Pan;

                double Position = Active.Player.Position.TotalSeconds;
                bool Settled = Voice.SinceStart.Elapsed.TotalSeconds > Config.PlaybackAudioSettleSeconds;
                bool Drifted = Settled && Math.Abs(Position - SourceTime) > Config.PlaybackAudioDriftSeconds;
                bool StartDrifted = !Voice.Playing && NeedsStartSeek(Voice.HasStarted, Position, SourceTime, ViewModel.FrameSeconds);
                if (AudioSeekPending || StartDrifted || Drifted || (ClipChanged && !Seamless && !Parked))
                {
                    Active.Player.Position = TimeSpan.FromSeconds(SourceTime);
                    Voice.SinceStart.Restart();
                }

                if (!Voice.Playing)
                {
                    Active.Player.Play();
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

    private void PrefetchAudio(Voice Voice, Track Track, double Time)
    {
        TimelineClip? Next = ViewModel.NextClipAfter(Track, Time);
        string? Source = AudioSource(Next);
        if (Next is null || Voice.Clip is not null && Continues(Voice.Clip, Next) || SamePath(Source, Voice.Active.FilePath))
        {
            return;
        }

        if (!SamePath(Source, Voice.Spare.FilePath))
        {
            Voice.SpareClip = null;
            Voice.Spare.Open(Source!);
        }
        else if (Voice.Spare.Ready && Voice.SpareClip != Next)
        {
            Voice.Spare.Player.Position = TimeSpan.FromSeconds(Next.InPoint);
            Voice.SpareClip = Next;
        }
    }

    private static string? AudioSource(TimelineClip? Clip) => Clip?.Asset?.AudioProxyPath ?? Clip?.FilePath;

    private static void Close(Voice Voice)
    {
        Voice.Active.Player.Close();
        Voice.Spare.Player.Close();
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
            Voice.Active.Player.Pause();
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
