using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Sequence.App.Engine;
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
    private readonly Stopwatch SinceWaitStarted = new();
    private readonly Dictionary<Track, Voice> Voices = [];
    private readonly Dictionary<TimelineClip, (string Key, GpuFrame? Frame)> Texts = [];
    private readonly DispatcherTimer IdleTimer;
    private readonly Dispatcher Ui = Dispatcher.CurrentDispatcher;
    private readonly Image? Screen;
    private ViewerSurface? Surface;
    private FrameServer? Frames;
    private Compositor? Compositor;
    private bool VideoTried;
    private double LastPlayhead = -1;
    private int LastSignature;
    private bool FrameWaiting;
    private bool RenderQueued;
    private bool AudioSeekPending;
    private bool WaitingForVideo;
    private bool LastComplete = true;
    private bool UsingProxies;
    private ProjectState? ProxyProject;
    private int ProxyAssets;
    private int AutoDrop;
    private double RenderMilliseconds;

    public PlaybackEngine(MainViewModel ViewModel, Image? Screen)
    {
        this.ViewModel = ViewModel;
        this.Screen = Screen;
        IdleTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(Config.IdleTickMilliseconds), DispatcherPriority.Render, (_, _) => Tick(), Dispatcher.CurrentDispatcher);
    }

    public event Action? FramePresented;

    private Scopes? Scope;
    private ViewerSurface? ScopeSurface;

    public ScopeKind ScopeKind { get; set; }

    public System.Windows.Media.ImageSource? ShowScopes()
    {
        if (!EnsureVideo())
        {
            return null;
        }

        Scope ??= new Scopes();
        ScopeSurface ??= new ViewerSurface { Copying = Gpu.IsSoftware };
        DrawScopes();
        return ScopeSurface.Source;
    }

    public void HideScopes()
    {
        Scope?.Dispose();
        ScopeSurface?.Dispose();
        (Scope, ScopeSurface) = (null, null);
    }

    public void DrawScopes()
    {
        if (Scope is null || ScopeSurface is null || Surface?.Picture is not { } Picture)
        {
            return;
        }

        ScopeSurface.Present(Config.ScopeWidth, Config.ScopeHeight, Target =>
        {
            Scope.Draw(Picture, Surface.Width, Surface.Height, Target, Config.ScopeWidth, Config.ScopeHeight, ScopeKind);
            return true;
        });
    }

    public bool HasVideo => EnsureVideo();
    internal FrameServer? FrameServer => Frames;
    public long PresentedFrames => Surface?.Presented ?? 0;
    public double ShownSeconds { get; private set; } = double.NaN;
    public double PreviewScale { get; private set; } = 1;

    private bool EnsureVideo()
    {
        if (Surface is not null)
        {
            return true;
        }

        if (VideoTried || Screen is null)
        {
            return false;
        }

        VideoTried = true;
        if (!Gpu.Start())
        {
            ViewModel.Status = $"The viewer couldn't start the video engine. {Gpu.Failure}";
            return false;
        }

        Frames = new FrameServer(EngineSettings.Current.FrameMemoryBytes, ThreadPriority.AboveNormal)
        {
            AllowHardware = EngineSettings.Current.HardwareDecoding,
            MapPath = FilePath => UsingProxies ? ProxyService.Find(FilePath) ?? FilePath : FilePath
        };
        Frames.FrameArrived += () => FrameWaiting = true;
        Frames.FrameArrived += QueueRender;
        ProxyService.Ready += () => Ui.BeginInvoke(() =>
        {
            if (UsingProxies)
            {
                Frames.Reset();
                Refresh();
            }
        });
        Compositor = new Compositor(Frames) { TextImage = TextImage, Display = true };
        Surface = new ViewerSurface();
        if (Gpu.Notice is { } Notice)
        {
            ViewModel.Status = Notice;
        }

        Surface.Copying = Gpu.IsSoftware;
        Screen.Source = Surface.Source;
        return true;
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

    public double ShuttleRate => Clock.Rate;

    public void Shuttle(int Direction)
    {
        if (!ViewModel.IsPlaying)
        {
            Clock.SetRate(Direction);
            if (Direction < 0)
            {
                ViewModel.IsPlaying = true;
                Scheduler.Playing = true;
                LastPlayhead = ViewModel.ViewerTime;
                UseFrameClock(true);
                WaitForVideo();
                return;
            }

            Play();
            return;
        }

        double Rate = Math.Sign(Clock.Rate) == Direction ? Math.Clamp(Clock.Rate * 2, -Config.ShuttleMaximum, Config.ShuttleMaximum) : Direction;
        Clock.SetRate(Rate);
        AudioSeekPending = true;
        ViewModel.Status = $"Playing {(Rate < 0 ? "backwards " : "")}at {Math.Abs(Rate):0.#}×";
    }

    public void Play()
    {
        bool Restarted = false;
        if (Clock.Rate < 0)
        {
            Clock.SetRate(1);
        }

        if (ViewModel.ViewerTime >= ViewModel.ViewerDuration - 0.01)
        {
            ViewModel.ViewerTime = 0;
            Restarted = true;
        }

        LastPlayhead = ViewModel.ViewerTime;
        AudioSeekPending |= Restarted;
        ViewModel.IsPlaying = true;
        Scheduler.Playing = true;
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
        Scheduler.Playing = false;
        UseFrameClock(false);
        Clock.SetRate(1);
        WaitingForVideo = false;
        ViewModel.ViewerTime = Math.Min(ViewModel.ViewerDuration, Clock.Pause());
        StopVoices();
        LastPlayhead = ViewModel.ViewerTime;
        LastSignature = 0;
    }

    public void ApplySettings()
    {
        if (Frames is null)
        {
            return;
        }

        Frames.Budget = EngineSettings.Current.FrameMemoryBytes;
        if (Frames.AllowHardware != EngineSettings.Current.HardwareDecoding)
        {
            Frames.AllowHardware = EngineSettings.Current.HardwareDecoding;
            Frames.Reset();
        }

        AutoDrop = 0;
        Refresh();
    }

    public void Refresh()
    {
        LastSignature = 0;
        QueueRender();
    }

    public void Dispose()
    {
        CompositionTarget.Rendering -= Render;
        IdleTimer.Stop();
        foreach (Voice Voice in Voices.Values)
        {
            Close(Voice);
        }

        Voices.Clear();
        Frames?.Dispose();
        foreach ((_, GpuFrame? Frame) in Texts.Values)
        {
            Frame?.Dispose();
        }

        Compositor?.Dispose();
        HideScopes();
        Surface?.Dispose();
    }

    private void Render(object? Sender, EventArgs Event) => Tick();

    private ProjectState? SourceCache;
    private MediaAsset? SourceCacheAsset;

    private ProjectState? FlatCache;
    private int FlatVersion = -1;

    private ProjectState AudioProject
    {
        get
        {
            ProjectState Viewer = ViewerProject;
            if (Viewer != ViewModel.Project || !Viewer.AllClips.Any(Clip => Clip.Kind == MediaKind.Sequence))
            {
                return Viewer;
            }

            if (FlatCache is null || FlatVersion != ViewModel.TimelineVersion)
            {
                FlatCache = ProjectService.Flatten(Viewer);
                FlatVersion = ViewModel.TimelineVersion;
            }

            return FlatCache;
        }
    }

    private ProjectState ViewerProject
    {
        get
        {
            if (!ViewModel.SourceMode)
            {
                return ViewModel.Project;
            }

            if (SourceCache is null || SourceCacheAsset != ViewModel.SourceAsset)
            {
                SourceCacheAsset = ViewModel.SourceAsset;
                SourceCache = ViewModel.SourceProject();
            }

            return SourceCache;
        }
    }

    private void QueueRender()
    {
        if (RenderQueued)
        {
            return;
        }

        RenderQueued = true;
        Ui.BeginInvoke(DispatcherPriority.Render, () =>
        {
            RenderQueued = false;
            if (!ViewModel.IsPlaying)
            {
                RenderVideo();
            }
        });
    }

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
        if (Math.Abs(ViewModel.ViewerTime - LastPlayhead) > 1e-6)
        {
            AudioSeekPending = true;
            Clock.Seek(ViewModel.ViewerTime);
            if (ViewModel.IsPlaying)
            {
                WaitForVideo();
            }
        }

        if (ViewModel.IsPlaying)
        {
            if (WaitingForVideo && (LastComplete || SinceWaitStarted.Elapsed.TotalSeconds > Config.PlaybackStartTimeoutSeconds))
            {
                StartClock();
            }

            double Time = Clock.Position;
            if (Clock.Rate < 0 && Time <= 0)
            {
                ViewModel.ViewerTime = 0;
                Pause();
            }
            else if (Time >= ViewModel.ViewerDuration)
            {
                ViewModel.ViewerTime = ViewModel.ViewerDuration;
                Pause();
            }
            else
            {
                ViewModel.ViewerTime = Time;
            }
        }

        LastPlayhead = ViewModel.ViewerTime;
        ViewModel.UpdateViewer();
        RenderVideo();
        if (WaitingForVideo && ViewModel.IsPlaying && LastComplete)
        {
            StartClock();
        }

        if (!WaitingForVideo)
        {
            SyncAudio();
        }

        if (ViewModel.IsPlaying && !WaitingForVideo)
        {
            AudioSeekPending = false;
        }
    }

    private void WaitForVideo()
    {
        Clock.Pause();
        Clock.Seek(ViewModel.ViewerTime);
        StopVoices();
        WaitingForVideo = true;
        LastComplete = false;
        LastSignature = 0;
        SinceWaitStarted.Restart();
    }

    private void StartClock()
    {
        WaitingForVideo = false;
        Clock.Start(ViewModel.ViewerTime);
    }

    private void RenderVideo()
    {
        ProjectState Project = ViewerProject;
        if (Surface is null && (ViewModel.IsTimelineEmpty && !ViewModel.SourceMode || !EnsureVideo()) || Frames is null || Compositor is null || Surface is null)
        {
            return;
        }

        double Time = ViewModel.ViewerTime;
        bool Playing = ViewModel.IsPlaying;
        UpdateProxies(Project);
        List<Layer> Layers = RenderPlan.At(Project, Time);
        List<Demand> Demands = Compositor.Demands(Project, Layers, Playing ? Config.PlaybackLookaheadSeconds * Clock.Rate : 0);
        if (Playing || WaitingForVideo)
        {
            Demands.AddRange(RenderPlan.Upcoming(Project, Time, Config.PlaybackWarmupLeadSeconds)
                .Select(Clip => new Demand(Clip.FilePath, Clip.InPoint, Config.PlaybackWarmupSeconds)));
        }

        Frames.Want(Demands);
        (int Width, int Height) = TargetSize(Project);
        int Current = Signature(Layers, Width, Height);
        if (Current == LastSignature && !FrameWaiting)
        {
            return;
        }

        FrameWaiting = false;
        long Started = Stopwatch.GetTimestamp();
        bool Complete = Surface.Present(Width, Height, Target => Compositor.Render(Project, Layers, Target, Width, Height, (Clip, SourceTime) => Frames.Find(Clip.FilePath, SourceTime)));
        if (Screen is not null && Screen.Source != Surface.Source)
        {
            Screen.Source = Surface.Source;
        }

        LastComplete = Complete;
        if (Playing && Complete)
        {
            RenderMilliseconds = RenderMilliseconds * 0.9 + Stopwatch.GetElapsedTime(Started).TotalMilliseconds * 0.1;
            if (RenderMilliseconds > Config.PreviewRenderBudgetMilliseconds && AutoDrop < 2)
            {
                AutoDrop++;
                RenderMilliseconds = 0;
            }
        }
        if (Complete)
        {
            LastSignature = Current;
            ShownSeconds = Compositor.ShownTime;
            DrawScopes();
            FramePresented?.Invoke();
        }
    }

    private (int Width, int Height) TargetSize(ProjectState Project)
    {
        double Scale = Project.PreviewQuality switch
        {
            "Full" => 1,
            "Half" => 0.5,
            "Quarter" => 0.25,
            _ => AutoScale(Project)
        };
        PreviewScale = Scale;
        return ((int)Math.Round(Project.CanvasWidth * Scale / 2) * 2, (int)Math.Round(Project.CanvasHeight * Scale / 2) * 2);
    }

    private double AutoScale(ProjectState Project)
    {
        if (Screen is null || PresentationSource.FromVisual(Screen) is not { } Source || !Screen.IsVisible)
        {
            return 1;
        }

        double Shown = Screen.TransformToAncestor(Source.RootVisual).TransformBounds(new Rect(Screen.RenderSize)).Width * Source.CompositionTarget.TransformToDevice.M11;
        double Needed = Shown / Math.Max(1, Project.CanvasWidth);
        double Scale = Needed > 0.5 ? 1 : Needed > 0.25 ? 0.5 : 0.25;
        return Math.Max(0.25, Scale / (1 << AutoDrop));
    }

    private void UpdateProxies(ProjectState Project)
    {
        if (Frames is null || Project.UseProxies == UsingProxies && Project == ProxyProject && (!UsingProxies || Project.Assets.Count == ProxyAssets))
        {
            return;
        }

        bool Changed = Project.UseProxies != UsingProxies || Project != ProxyProject;
        (UsingProxies, ProxyProject, ProxyAssets) = (Project.UseProxies, Project, Project.Assets.Count);
        if (UsingProxies)
        {
            ProxyService.Request(Project.Assets);
        }

        if (Changed)
        {
            AutoDrop = 0;
            Frames.Reset();
            LastSignature = 0;
        }
    }

    private int Signature(List<Layer> Layers, int Width, int Height)
    {
        HashCode Hash = new();
        Hash.Add(Width);
        Hash.Add(Height);
        foreach (Layer Layer in Layers)
        {
            Hash.Add(Layer);
            if (Layer.Clip.Kind == MediaKind.Text)
            {
                Hash.Add(ImageLoader.TextKey(Layer.Clip));
                Hash.Add(Layer.Clip.PositionX);
                Hash.Add(Layer.Clip.PositionY);
            }
        }

        return Hash.ToHashCode() | 1;
    }

    private GpuFrame? TextImage(TimelineClip Clip)
    {
        string Key = ImageLoader.TextKey(Clip);
        if (Texts.TryGetValue(Clip, out (string Key, GpuFrame? Frame) Cached) && Cached.Key == Key)
        {
            return Cached.Frame;
        }

        Cached.Frame?.Dispose();
        GpuFrame? Frame = ImageLoader.Text(Clip);
        Texts[Clip] = (Key, Frame);
        return Frame;
    }

    private void SyncAudio()
    {
        ProjectState Project = AudioProject;
        List<Track> Tracks = Project.Tracks.Where(Track => Track.Kind == TrackKind.Audio).ToList();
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

        double Time = ViewModel.ViewerTime;
        double MasterLevel = 0;
        foreach (Track Track in Tracks)
        {
            if (!Voices.TryGetValue(Track, out Voice? Voice))
            {
                Voice = new Voice();
                Voices[Track] = Voice;
            }

            TimelineClip? Clip = Project == ViewModel.Project && ViewModel.Project.Tracks.Contains(Track) ? ViewModel.ClipAt(Track, Time) : Track.Clips.FirstOrDefault(Candidate => Time >= Candidate.Start && Time < Candidate.End);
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
                double SourceTime = Clip.SourceTimeAt(Local);
                bool Silent = Clip.Reverse || Clip.IsFrozen || Clip.Animation.Any(Key => Key.Property == "Time") || Clock.Rate < 0;
                double Rate = Clip.Animation.Any(Key => Key.Property == "Speed")
                    ? (Clip.SourceTimeAt(Math.Min(Clip.Duration, Local + 0.05)) - SourceTime) / 0.05
                    : Clip.Speed;
                Rate *= Math.Abs(Clock.Rate);
                if (Math.Abs(Active.Player.SpeedRatio - Rate) > 0.01 && Rate > 0)
                {
                    Active.Player.SpeedRatio = Rate;
                }

                double Gain = (Silent ? 0 : Clip.ValueAt("Volume", Local, Clip.Volume))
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
        TimelineClip? Next = AudioProject == ViewModel.Project ? ViewModel.NextClipAfter(Track, Time) : Track.Clips.FirstOrDefault(Candidate => Candidate.Start > Time);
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
