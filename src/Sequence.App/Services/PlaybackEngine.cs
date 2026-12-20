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
    private readonly MainViewModel ViewModel;
    private readonly TimelinePlaybackClock Clock = new();
    private readonly Stopwatch SinceWaitStarted = new();
    private AudioPlayer? Sound;
    private bool SoundFailed;
    private int SoundVersion = -1;
    private ProjectState? SoundSource;
    private Dictionary<Track, Track> SoundTracks = [];
    private readonly Dictionary<TimelineClip, (string Key, Task<GpuFrame?> Pending, GpuFrame? Shown)> Texts = [];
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
        ViewModel.PropertyChanged += (_, Event) =>
        {
            if (Event.PropertyName == nameof(MainViewModel.Scrubbing))
            {
                if (Frames is not null)
                {
                    Frames.Scrubbing = ViewModel.Scrubbing;
                }

                UseFrameClock(ViewModel.IsPlaying || ViewModel.Scrubbing);
                Refresh();
            }
        };
        Vst3Bridge.Failure += Reason => Ui.BeginInvoke(() => ViewModel.Status = Reason);
    }

    public event Action? FramePresented;

    internal readonly record struct SlowTick(double Playhead, double Poll, double Plan, double Want, double Compose, double Fetch, double Audio, int Collections, double Lock, double Total);

    internal List<SlowTick> SlowTicks { get; } = [];

    internal List<(double Playhead, string Reason)> Misses { get; } = [];

    internal List<double> GpuTimes { get; } = [];

    private bool Approximate;
    private long ScrubSoundUntil;
    private int RoughSignature;
    private double PlanMilliseconds;
    private double ComposeMilliseconds;
    private double FetchMilliseconds;
    private double WantMilliseconds;
    private (int Width, int Height) Reserved;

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

    public float[]? Spectrum() => Sound?.Spectrum();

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
            Separate = true,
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
        Compositor Warming = Compositor;
        _ = Task.Run(Warming.Warm);
        Prepare();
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
            ViewModel.ViewerTime = ViewModel.Loop ? ViewModel.LoopSpan.From : 0;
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
        Sound?.Stop();
        ViewModel.ApplyDynamicTrim();
        LastPlayhead = ViewModel.ViewerTime;
        LastSignature = 0;
        _ = ViewModel.SettleCacheAsync();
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
        Sound?.Dispose();
        Frames?.Dispose();
        foreach ((_, Task<GpuFrame?> Pending, GpuFrame? Shown) in Texts.Values)
        {
            Shown?.Dispose();
            Pending.ContinueWith(Done => Done.Result?.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        }

        Compositor?.Dispose();
        HideScopes();
        Surface?.Dispose();
    }

    private void Render(object? Sender, EventArgs Event) => Tick();

    private Task<ProjectState>? SceneBuilding;
    private (int Version, ProjectState Project) SceneFor;
    private ProjectState? SourceCache;
    private MediaAsset? SourceCacheAsset;

    private ProjectState? FlatCache;
    private int FlatVersion = -1;

    private ProjectState AudioProject
    {
        get
        {
            ProjectState Viewer = ViewModel.MulticamView && !ViewModel.SourceMode ? ViewModel.Project : ViewerProject;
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

    private ProjectState? GridCache;
    private (int Version, Guid Clip) GridFor;

    private ProjectState ViewerProject
    {
        get
        {
            if (!ViewModel.SourceMode)
            {
                if (!ViewModel.MulticamView)
                {
                    return ViewModel.Project;
                }

                (int, Guid) Key = (ViewModel.TimelineVersion, ViewModel.MulticamAt(ViewModel.PlayheadSeconds)?.SequenceId ?? Guid.Empty);
                if (GridFor != Key)
                {
                    GridFor = Key;
                    GridCache = ViewModel.MulticamGrid();
                }

                return GridCache ?? ViewModel.Project;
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
        System.Runtime.GCSettings.LatencyMode = PerFrame ? System.Runtime.GCLatencyMode.SustainedLowLatency : System.Runtime.GCLatencyMode.Interactive;
        CompositionTarget.Rendering -= Render;
        IdleTimer.IsEnabled = !PerFrame;
        if (PerFrame)
        {
            CompositionTarget.Rendering += Render;
        }
    }

    private void Tick()
    {
        long TickStarted = Stopwatch.GetTimestamp();
        (PlanMilliseconds, ComposeMilliseconds, FetchMilliseconds, WantMilliseconds) = (0, 0, 0, 0);
        int CollectionsBefore = GC.CollectionCount(0);
        if (Surface is not null)
        {
            Surface.LockMilliseconds = 0;
            Surface.Poll();
        }

        ScopeSurface?.Poll();
        double Polled = Stopwatch.GetElapsedTime(TickStarted).TotalMilliseconds;
        if (Math.Abs(ViewModel.ViewerTime - LastPlayhead) > 1e-6)
        {
            AudioSeekPending = true;
            if (ViewModel.Scrubbing)
            {
                ScrubSoundUntil = Stopwatch.GetTimestamp() + Stopwatch.Frequency * Config.ScrubSoundMilliseconds / 1000;
            }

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
            (double LoopFrom, double LoopTo) = ViewModel.Loop ? ViewModel.LoopSpan : default;
            if (ViewModel.Loop && Clock.Rate > 0 && Time >= LoopTo && LoopTo - LoopFrom > Config.MinimumClipSeconds)
            {
                ViewModel.ViewerTime = LoopFrom;
            }
            else if (Clock.Rate < 0 && Time <= 0)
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

        long AudioStarted = Stopwatch.GetTimestamp();
        if (!WaitingForVideo)
        {
            SyncAudio();
        }

        if (ViewModel.IsPlaying && !WaitingForVideo)
        {
            AudioSeekPending = false;
        }

        double Total = Stopwatch.GetElapsedTime(TickStarted).TotalMilliseconds;
        if (Total > Config.SlowTickMilliseconds && SlowTicks.Count < 256)
        {
            SlowTicks.Add(new SlowTick(ViewModel.ViewerTime, Polled, PlanMilliseconds, WantMilliseconds, ComposeMilliseconds, FetchMilliseconds, Stopwatch.GetElapsedTime(AudioStarted).TotalMilliseconds, GC.CollectionCount(0) - CollectionsBefore, Surface?.LockMilliseconds ?? 0, Total));
        }
    }

    private void WaitForVideo()
    {
        Clock.Pause();
        Clock.Seek(ViewModel.ViewerTime);
        Sound?.Stop();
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
        long PlanStarted = Stopwatch.GetTimestamp();
        UpdateProxies(Project);
        List<Layer>? Cached = Playing && Project == ViewModel.Project ? ViewModel.Cache.Swap(Project, ViewModel.TimelineVersion, Time) : null;
        List<Layer> Layers = Cached ?? RenderPlan.At(Project, Time);
        List<Demand> Demands = Compositor.Demands(Project, Layers, Playing ? Config.PlaybackLookaheadSeconds * Clock.Rate : 0);
        Compositor.ImageLimit = Math.Max(Project.CanvasWidth, Project.CanvasHeight);
        if (Playing || WaitingForVideo)
        {
            foreach (TimelineClip Coming in RenderPlan.Upcoming(Project, Time, Config.PlaybackWarmupLeadSeconds))
            {
                switch (Coming.Kind)
                {
                    case MediaKind.Video:
                        Demands.Add(new Demand(Coming.FilePath, Coming.InPoint, Config.PlaybackWarmupSeconds));
                        break;
                    case MediaKind.Image:
                        Compositor.Warm(Coming.FilePath);
                        break;
                    case MediaKind.Text:
                        TextTask(Coming);
                        break;
                }
            }
        }

        long WantStarted = Stopwatch.GetTimestamp();
        Frames.Want(Demands);
        WantMilliseconds = Stopwatch.GetElapsedTime(WantStarted).TotalMilliseconds;
        if (WantMilliseconds > 5 && Misses.Count < 512)
        {
            Misses.Add((Time, $"want lock {Frames.WantLockMilliseconds:F1} of {WantMilliseconds:F1} ms, {Demands.Count} demands"));
        }
        (int Width, int Height) = TargetSize(Project);
        if (Reserved != (Width, Height))
        {
            Reserved = (Width, Height);
            Compositor Pooling = Compositor;
            _ = Task.Run(() => Pooling.Reserve(Width, Height, Config.ReservedSurfaces));
        }

        PlanMilliseconds = Stopwatch.GetElapsedTime(PlanStarted).TotalMilliseconds;
        int Current = Signature(Layers, Width, Height);
        if ((Current == LastSignature || Current == RoughSignature) && !FrameWaiting)
        {
            return;
        }

        if (Surface.Busy)
        {
            if (Playing && Misses.Count < 512)
            {
                Misses.Add((Time, "busy"));
            }

            return;
        }

        FrameWaiting = false;
        Approximate = false;
        long Started = Stopwatch.GetTimestamp();
        bool Complete = Surface.Present(Width, Height, Target => Compositor.Render(Project, Layers, Target, Width, Height, Fetch)) && !Approximate;
        ComposeMilliseconds = Stopwatch.GetElapsedTime(Started).TotalMilliseconds;
        if (Screen is not null && Screen.Source != Surface.Source)
        {
            Screen.Source = Surface.Source;
        }

        LastComplete = Complete;
        RoughSignature = Approximate ? Current : 0;
        if (!Complete && Playing && Misses.Count < 512)
        {
            Misses.Add((Time, $"incomplete {string.Join(",", Layers.Where(Layer => Layer.Clip.Kind == MediaKind.Video && Frames.Find(Layer.Clip.FilePath, Layer.SourceTime) is null).Select(Layer => $"{Path.GetFileName(Layer.Clip.FilePath)}@{Layer.SourceTime:F2}"))}"));
        }

        if (Playing && Complete)
        {
            GpuTimes.Add(Surface.GpuMilliseconds);
            if (GpuTimes.Count > 4096)
            {
                GpuTimes.RemoveRange(0, 2048);
            }

            if (Cached is null && Project.SmartCache && Math.Max(ComposeMilliseconds, Surface.GpuMilliseconds) > Config.CacheHeavyMilliseconds)
            {
                ViewModel.Cache.NoteHeavy(Time);
            }

            RenderMilliseconds = RenderMilliseconds * 0.9 + Math.Max(Stopwatch.GetElapsedTime(Started).TotalMilliseconds, Surface.GpuMilliseconds) * 0.1;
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

    private GpuFrame? Fetch(TimelineClip Clip, double SourceTime)
    {
        long Started = Stopwatch.GetTimestamp();
        GpuFrame? Frame = Frames!.Find(Clip.FilePath, SourceTime);
        if (Frame is null && ViewModel.Scrubbing && Frames.Nearest(Clip.FilePath, SourceTime, Config.ScrubPreviewSeconds) is { } Near)
        {
            (Frame, Approximate) = (Near, true);
        }

        FetchMilliseconds += Stopwatch.GetElapsedTime(Started).TotalMilliseconds;
        return Frame;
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

    public Window? FullScreen { get; set; }

    private double AutoScale(ProjectState Project)
    {
        if (FullScreen is not null || Screen is null || PresentationSource.FromVisual(Screen) is not { } Source || !Screen.IsVisible)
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
        Task<GpuFrame?> Pending = TextTask(Clip);
        (string Key, _, GpuFrame? Shown) = Texts[Clip];
        if (Pending.IsCompleted || Shown is null)
        {
            GpuFrame? Ready = Pending.GetAwaiter().GetResult();
            if (Ready != Shown)
            {
                Shown?.Dispose();
                Texts[Clip] = (Key, Pending, Ready);
            }

            return Ready;
        }

        return Shown;
    }

    private Task<GpuFrame?> TextTask(TimelineClip Clip)
    {
        string Key = ImageLoader.TextKey(Clip);
        if (Texts.TryGetValue(Clip, out (string Key, Task<GpuFrame?> Pending, GpuFrame? Shown) Cached) && Cached.Key == Key)
        {
            return Cached.Pending;
        }

        Task<GpuFrame?> Pending = ImageLoader.TextAsync(Clip);
        Pending.ContinueWith(_ => Refresh(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
        if (Cached.Pending is { } Abandoned)
        {
            GpuFrame? Kept = Cached.Shown;
            Abandoned.ContinueWith(Done =>
            {
                if (Done.Result != Kept)
                {
                    Done.Result?.Dispose();
                }
            }, TaskContinuationOptions.OnlyOnRanToCompletion);
        }

        Texts[Clip] = (Key, Pending, Cached.Shown);
        return Pending;
    }

    private void SyncAudio()
    {
        ProjectState Project = AudioProject;
        bool Scrubbing = !ViewModel.IsPlaying && EngineSettings.Current.ScrubSound && Stopwatch.GetTimestamp() < ScrubSoundUntil;
        if (!ViewModel.IsPlaying && !Scrubbing || EnsureSound() is not { } Player)
        {
            Sound?.Stop();
            foreach (Track Track in ViewModel.Project.Tracks)
            {
                Track.Meter = Math.Max(0, Track.Meter - 0.02);
            }

            foreach (AudioBus Bus in ViewModel.Project.Buses)
            {
                Bus.Meter = Math.Max(0, Bus.Meter - 0.02);
            }

            ViewModel.Project.MasterMeter = Math.Max(0, ViewModel.Project.MasterMeter - 0.02);
            ViewModel.Loudness = "";
            return;
        }

        if (SoundVersion != ViewModel.TimelineVersion || SoundSource != Project)
        {
            if (SceneBuilding is null || SceneFor != (ViewModel.TimelineVersion, Project))
            {
                string Snapshot = ProjectService.Snapshot(Project);
                SceneFor = (ViewModel.TimelineVersion, Project);
                SceneBuilding = Task.Run(() => ProjectService.Relink(ProjectService.Deserialize(Snapshot)));
            }

            if (!SceneBuilding.IsCompleted && (Scrubbing || Player.Mixer.Project.Tracks.Count > 0 && SoundSource == Project))
            {
                return;
            }

            ProjectState Scene = SceneBuilding.GetAwaiter().GetResult();
            SceneBuilding = null;
            Dictionary<Track, Track> Map = [];
            for (int Index = 0; Index < Scene.Tracks.Count; Index++)
            {
                Track Live = Project == ViewModel.Project || Project == FlatCache ? Index < ViewModel.Project.Tracks.Count ? ViewModel.Project.Tracks[Index] : Scene.Tracks[Index] : Project.Tracks[Index];
                Map[Scene.Tracks[Index]] = Live;
            }

            SoundTracks = Map;
            Player.Mixer.Live = Track => Map.GetValueOrDefault(Track, Track);
            Player.Mixer.LiveProject = () => ViewModel.Project;
            Player.Mixer.Project = Scene;
            (SoundVersion, SoundSource) = (ViewModel.TimelineVersion, Project);
        }

        double Time = ViewModel.ViewerTime;
        if (!Player.Playing || AudioSeekPending || !Scrubbing && Math.Abs(Player.Time - Time) > Config.PlaybackAudioDriftSeconds)
        {
            Player.Play(Time, Scrubbing ? 1 : Clock.Rate);
            AudioSeekPending &= !Scrubbing;
        }

        Dictionary<Track, double> Peaks = Player.Peaks;
        foreach ((Track Scene, Track Live) in SoundTracks)
        {
            Live.Meter = Math.Max(MeterScale(Peaks.GetValueOrDefault(Scene)), Live.Meter - 0.02);
        }

        Dictionary<Guid, double> BusPeaks = Player.BusPeaks;
        foreach (AudioBus Bus in ViewModel.Project.Buses)
        {
            Bus.Meter = Math.Max(MeterScale(BusPeaks.GetValueOrDefault(Bus.Id)), Bus.Meter - 0.02);
        }

        ViewModel.Project.MasterMeter = Math.Max(MeterScale(Player.MasterPeak), ViewModel.Project.MasterMeter - 0.02);
        ViewModel.Loudness = Player.Momentary > -70 ? $"{Player.Momentary:0.0} LUFS" : "";
        ViewModel.LoudnessDetail = Player.Momentary > -70 ? $"{Player.Momentary:0.0} LUFS right now, {Player.ShortTerm:0.0} over the last 3 seconds" : "Loudness of what's playing, in LUFS";
    }

    private Task<AudioPlayer>? SoundStarting;

    public void Prepare() => SoundStarting ??= Task.Run(() =>
    {
        ProjectService.Relink(ProjectService.Deserialize(ProjectService.Snapshot(new ProjectState())));
        AudioPlayer Player = new(new AudioMixer(new ProjectState()));
        Player.Play(0, 1);
        Player.Stop();
        return Player;
    });

    private AudioPlayer? EnsureSound()
    {
        if (Sound is not null || SoundFailed)
        {
            return Sound;
        }

        Prepare();
        try
        {
            Sound = SoundStarting!.GetAwaiter().GetResult();
        }
        catch (Exception Error) when (Error is SharpGen.Runtime.SharpGenException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            SoundFailed = true;
            ViewModel.Status = $"Sound can't play on this computer: {Error.Message}";
        }

        return Sound;
    }

    private static double MeterScale(double Level)
    {
        return Level <= 0 ? 0 : Math.Clamp((20 * Math.Log10(Level) - Config.SilenceDb) / (6 - Config.SilenceDb), 0, 1);
    }

}
