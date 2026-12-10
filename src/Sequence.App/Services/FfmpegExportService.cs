using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using Sequence.App.Models;

namespace Sequence.App.Services;

public sealed partial class FfmpegExportService
{
    private static readonly ConcurrentDictionary<string, Task<IReadOnlyList<VideoEncoder>>> EncoderCache = new(StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlyList<ExportPreset> Presets =
    [
        new("High quality", "slow", ExportSpeed.Quality, 1.25),
        new("Balanced", "medium", ExportSpeed.Balanced, 1),
        new("Smaller file", "medium", ExportSpeed.Balanced, 0.65),
        new("Fast export", "veryfast", ExportSpeed.Fast, 0.8),
        new("Fastest", "ultrafast", ExportSpeed.Fastest, 1)
    ];

    public static readonly IReadOnlySet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp3", ".wav", ".flac", ".ogg" };
    public string ActiveEncoderName { get; private set; } = "CPU";

    public static string? FindFfmpeg()
    {
        string LocalPath = Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe");
        if (File.Exists(LocalPath))
        {
            return LocalPath;
        }

        return Environment.GetEnvironmentVariable("PATH")?
            .Split(Path.PathSeparator)
            .Select(DirectoryPath => Path.Combine(DirectoryPath, "ffmpeg.exe"))
            .FirstOrDefault(File.Exists);
    }

    public async Task ExportAsync(ProjectState Project, string OutputPath, ExportPreset Preset, IProgress<double> Progress, CancellationToken CancellationToken, string? AudioCopyPath = null)
    {
        string FfmpegPath = FindFfmpeg()
            ?? throw new FileNotFoundException("FFmpeg wasn't found. Install it or put ffmpeg.exe in the tools folder next to Sequence.");

        foreach (MediaAsset Asset in Project.Assets.Where(Asset => Asset.Kind == MediaKind.Video && (Asset.Width == 0 || Asset.FramesPerSecond == 0 || Asset.VideoCodec.Length == 0)))
        {
            await MediaImportService.ProbeAsync(Asset);
        }

        double Duration = Project.Duration;
        if (Duration <= 0)
        {
            throw new InvalidOperationException("The timeline is empty. Add a clip before exporting.");
        }

        string WorkPath = Path.Combine(Path.GetTempPath(), $"SequenceExport-{Guid.NewGuid():N}");
        Directory.CreateDirectory(WorkPath);
        try
        {
            string Extension = Path.GetExtension(OutputPath).ToLowerInvariant();
            IReadOnlyList<string> Arguments;
            bool AudioCopySeparately = false;
            if (AudioCopyPath is not null && AudioExtensions.Contains(Extension))
            {
                throw new InvalidOperationException("An audio export already is the sound. Pick a video format to save a WAV alongside it.");
            }

            if (Preset.Speed == ExportSpeed.Fastest && TryBuildSmartCopyArguments(Project, OutputPath, out IReadOnlyList<string>? SmartArguments))
            {
                ActiveEncoderName = "Smart copy · no video re-encode";
                Arguments = SmartArguments;
                AudioCopySeparately = AudioCopyPath is not null;
            }
            else
            {
                VideoEncoder Encoder = AudioExtensions.Contains(Extension)
                    ? VideoEncoder.Cpu
                    : await ResolveVideoEncoderAsync(Project, Extension, FfmpegPath, CancellationToken);
                ActiveEncoderName = Encoder.DisplayName;
                Arguments = BuildArguments(Project, OutputPath, Preset, WorkPath, Encoder, AudioCopyPath);
            }

            ProcessStartInfo StartInfo = new(FfmpegPath)
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (string Argument in Arguments)
            {
                StartInfo.ArgumentList.Add(Argument);
            }

            Queue<string> RecentErrors = new();
            using Process Process = new() { StartInfo = StartInfo };
            Process.ErrorDataReceived += (_, Event) =>
            {
                if (string.IsNullOrWhiteSpace(Event.Data))
                {
                    return;
                }

                Match Time = ProgressPattern().Match(Event.Data);
                if (Time.Success && TimeSpan.TryParse(Time.Groups[1].Value, CultureInfo.InvariantCulture, out TimeSpan Elapsed))
                {
                    Progress.Report(Math.Clamp(Elapsed.TotalSeconds / Duration, 0, 1));
                    return;
                }

                lock (RecentErrors)
                {
                    RecentErrors.Enqueue(Event.Data.Trim());
                    if (RecentErrors.Count > 6)
                    {
                        RecentErrors.Dequeue();
                    }
                }
            };

            Process.Start();
            Process.BeginErrorReadLine();
            try
            {
                await Process.WaitForExitAsync(CancellationToken);
            }
            catch (OperationCanceledException)
            {
                Process.Kill(true);
                File.Delete(OutputPath);
                throw;
            }

            if (Process.ExitCode != 0)
            {
                string Detail;
                lock (RecentErrors)
                {
                    Detail = string.Join(Environment.NewLine, RecentErrors);
                }

                throw new InvalidOperationException($"FFmpeg stopped with exit code {Process.ExitCode}.{Environment.NewLine}{Detail}");
            }

            if (AudioCopySeparately)
            {
                await ExportAsync(Project, AudioCopyPath!, Preset, new Progress<double>(), CancellationToken);
            }
        }
        finally
        {
            Directory.Delete(WorkPath, true);
        }
    }

    public static bool CanSmartCopy(ProjectState Project, string OutputPath)
    {
        return TryBuildSmartCopyArguments(Project, OutputPath, out _);
    }

    private static bool TryBuildSmartCopyArguments(ProjectState Project, string OutputPath, out IReadOnlyList<string> Arguments)
    {
        Arguments = [];
        string Extension = Path.GetExtension(OutputPath).ToLowerInvariant();
        if (Extension is not ".mp4" and not ".mov")
        {
            return false;
        }

        List<TimelineClip> Visuals = Project.Tracks
            .Where(Track => Track.Kind == TrackKind.Video && !Track.Mute)
            .SelectMany(Track => Track.Clips)
            .ToList();
        if (Visuals is not [{ Kind: MediaKind.Video, Asset: { } Asset } Video]
            || !File.Exists(Video.FilePath)
            || Path.GetFullPath(Video.FilePath).Equals(Path.GetFullPath(OutputPath), StringComparison.OrdinalIgnoreCase)
            || Asset.VideoCodec is not ("h264" or "hevc")
            || Project.ColorSpace != "Rec. 709"
            || Asset.Width != Project.CanvasWidth
            || Asset.Height != Project.CanvasHeight
            || Math.Abs(Asset.FramesPerSecond - Project.FramesPerSecond) > 0.02
            || Math.Abs(Video.Start) > 0.001
            || Math.Abs(Video.InPoint) > 0.001
            || Math.Abs(Video.Duration - Asset.Duration) > Math.Max(0.05, 1 / Math.Max(1, Project.FramesPerSecond))
            || Video.Zoom != 1
            || Video.Keyframes.Count != 0
            || Video.Transition != TransitionKind.None
            || Video.FadeInSeconds != 0
            || Video.FadeOutSeconds != 0)
        {
            return false;
        }

        bool AnySolo = Project.Tracks.Any(Track => Track.Kind == TrackKind.Audio && Track.Solo);
        List<(Track Track, TimelineClip Clip)> Audio = Project.Tracks
            .Where(Track => Track.Kind == TrackKind.Audio && Track.GainWith(AnySolo) > 0)
            .SelectMany(Track => Track.Clips.Select(Clip => (Track, Clip)))
            .ToList();
        if (Audio is not [{ Track: { } AudioTrack, Clip: { } Sound }]
            || !Asset.HasAudio
            || Sound.FilePath != Video.FilePath
            || Sound.LinkId == Guid.Empty
            || Sound.LinkId != Video.LinkId
            || Math.Abs(Sound.Start) > 0.001
            || Math.Abs(Sound.InPoint) > 0.001
            || Math.Abs(Sound.Duration - Asset.Duration) > 0.05
            || Sound.Volume != 1
            || Sound.LowEq != 0
            || Sound.MidEq != 0
            || Sound.HighEq != 0
            || Sound.HighPassHz != 0
            || Sound.LowPassHz != 0
            || Sound.NoiseGate
            || Sound.Compressor
            || Sound.Limiter
            || Sound.Room != 0
            || Sound.FadeInSeconds != 0
            || Sound.FadeOutSeconds != 0
            || Sound.CrossfadeSeconds != 0
            || Sound.Transition != TransitionKind.None
            || AudioTrack.VolumeDb != 0
            || AudioTrack.Pan != 0
            || Project.MasterVolumeDb != 0)
        {
            return false;
        }

        List<string> Result = ["-y", "-hide_banner", "-nostdin", "-i", Video.FilePath, "-map", "0:v:0", "-map", "0:a:0", "-c:v", "copy"];
        if (Asset.VideoCodec == "hevc")
        {
            Result.AddRange(["-tag:v", "hvc1"]);
        }

        Result.AddRange(["-c:a", "aac", "-b:a", $"{Project.AudioBitrateKbps}k", "-ar", Number(Project.AudioSampleRate), "-ac", Number(AudioChannels(Project)), "-movflags", "+faststart", OutputPath]);
        Arguments = Result;
        return true;
    }

    public static IReadOnlyList<string> BuildArguments(ProjectState Project, string OutputPath, ExportPreset Preset, string WorkPath)
    {
        string Extension = Path.GetExtension(OutputPath).ToLowerInvariant();
        return BuildArguments(Project, OutputPath, Preset, WorkPath, ResolveConfiguredEncoder(Project, Extension));
    }

    private static IReadOnlyList<string> BuildArguments(ProjectState Project, string OutputPath, ExportPreset Preset, string WorkPath, VideoEncoder Encoder, string? AudioCopyPath = null)
    {
        GraphBuilder Builder = new(Project, WorkPath);
        bool AudioOnly = AudioExtensions.Contains(Path.GetExtension(OutputPath));
        bool AudioCopy = AudioCopyPath is not null && !AudioOnly;
        string Graph = AudioOnly ? Builder.BuildAudio() : $"{Builder.BuildVideo()};{Builder.BuildAudio()}";
        if (AudioCopy)
        {
            Graph += ";[AudioOut]asplit=2[AudioMain][AudioCopy]";
        }

        List<string> Arguments = ["-y", "-hide_banner", "-nostdin"];
        Arguments.AddRange(Builder.Inputs);
        if (Project.RenderThreads > 0)
        {
            Arguments.AddRange(["-filter_complex_threads", Number(Project.RenderThreads)]);
        }

        Arguments.AddRange(["-filter_complex", Graph]);
        if (!AudioOnly)
        {
            Arguments.AddRange(["-map", "[VideoOut]"]);
        }

        Arguments.AddRange(["-map", AudioCopy ? "[AudioMain]" : "[AudioOut]"]);
        string Extension = Path.GetExtension(OutputPath).ToLowerInvariant();
        if (AudioOnly)
        {
            string Codec = Extension switch
            {
                ".wav" => "pcm_s16le",
                ".flac" => "flac",
                ".ogg" => "libvorbis",
                _ => "libmp3lame"
            };
            Arguments.AddRange(["-c:a", Codec]);
        }
        else
        {
            int VideoBitrate = Math.Max(500, (int)Math.Round(Project.VideoBitrateKbps * Preset.BitrateScale));
            Arguments.AddRange(["-c:v", Encoder.Codec]);
            AddEncoderArguments(Arguments, Encoder.Codec, Preset);

            Arguments.AddRange(["-b:v", $"{VideoBitrate}k", "-pix_fmt", "yuv420p"]);
            if (Extension is ".mp4" or ".mov")
            {
                Arguments.AddRange(["-movflags", "+faststart"]);
            }

            Arguments.AddRange(["-c:a", Extension == ".webm" ? "libopus" : "aac"]);
            if (Project.ColorSpace == "Rec. 709")
            {
                Arguments.AddRange(["-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709"]);
            }
        }

        if (Extension is not ".wav" and not ".flac")
        {
            Arguments.AddRange(["-b:a", $"{Project.AudioBitrateKbps}k"]);
        }

        Arguments.AddRange(["-ar", Number(Project.AudioSampleRate), "-ac", Number(AudioChannels(Project)), "-threads", Number(Project.RenderThreads)]);
        Arguments.AddRange(["-t", Number(Project.Duration), OutputPath]);
        if (AudioCopy)
        {
            Arguments.AddRange(["-map", "[AudioCopy]", "-c:a", "pcm_s16le", "-ar", Number(Project.AudioSampleRate), "-ac", Number(AudioChannels(Project)), "-t", Number(Project.Duration), AudioCopyPath!]);
        }

        return Arguments;
    }

    private static VideoEncoder ResolveConfiguredEncoder(ProjectState Project, string Extension)
    {
        if (Extension == ".webm")
        {
            return VideoEncoder.Vp9;
        }

        return Project.EncoderPreference switch
        {
            "NVIDIA NVENC" => VideoEncoder.Nvidia,
            "Intel Quick Sync" => VideoEncoder.Intel,
            "AMD AMF" => VideoEncoder.Amd,
            _ => VideoEncoder.Cpu
        };
    }

    private static void AddEncoderArguments(List<string> Arguments, string Encoder, ExportPreset Preset)
    {
        if (Encoder == "libx264")
        {
            Arguments.AddRange(["-preset", Preset.CpuPreset]);
        }
        else if (Encoder == "h264_nvenc")
        {
            string Speed = Preset.Speed switch
            {
                ExportSpeed.Quality => "p6",
                ExportSpeed.Balanced => "p4",
                ExportSpeed.Fast => "p2",
                _ => "p1"
            };
            Arguments.AddRange(["-preset", Speed, "-tune", "hq", "-multipass", "disabled"]);
        }
        else if (Encoder == "h264_qsv")
        {
            string Speed = Preset.Speed switch
            {
                ExportSpeed.Quality => "slow",
                ExportSpeed.Balanced => "medium",
                ExportSpeed.Fast => "faster",
                _ => "veryfast"
            };
            Arguments.AddRange(["-preset", Speed]);
        }
        else if (Encoder == "h264_amf")
        {
            string Speed = Preset.Speed == ExportSpeed.Quality ? "quality" : Preset.Speed == ExportSpeed.Balanced ? "balanced" : "speed";
            Arguments.AddRange(["-quality", Speed, "-usage", "transcoding"]);
        }
        else if (Encoder == "libvpx-vp9")
        {
            string Deadline = Preset.Speed == ExportSpeed.Fastest ? "realtime" : "good";
            string CpuUsed = Preset.Speed switch
            {
                ExportSpeed.Quality => "1",
                ExportSpeed.Balanced => "3",
                ExportSpeed.Fast => "6",
                _ => "8"
            };
            Arguments.AddRange(["-deadline", Deadline, "-cpu-used", CpuUsed, "-row-mt", "1"]);
        }
    }

    private static async Task<VideoEncoder> ResolveVideoEncoderAsync(ProjectState Project, string Extension, string FfmpegPath, CancellationToken CancellationToken)
    {
        if (Extension == ".webm")
        {
            return VideoEncoder.Vp9;
        }

        if (Project.EncoderPreference == "CPU (libx264)")
        {
            return VideoEncoder.Cpu;
        }

        if (Project.EncoderPreference == "Auto" && Project.CanvasWidth * Project.CanvasHeight <= Config.AutoCpuMaxPixels)
        {
            return VideoEncoder.Cpu;
        }

        IReadOnlyList<VideoEncoder> Available = await EncoderCache
            .GetOrAdd(FfmpegPath, DetectHardwareEncodersAsync)
            .WaitAsync(CancellationToken);
        if (Project.EncoderPreference == "Auto")
        {
            return Available.FirstOrDefault() ?? VideoEncoder.Cpu;
        }

        VideoEncoder Requested = ResolveConfiguredEncoder(Project, Extension);
        return Available.FirstOrDefault(Encoder => Encoder.Codec == Requested.Codec)
            ?? throw new InvalidOperationException($"{Requested.DisplayName} is not available on this computer. Choose Auto or CPU in Project Settings.");
    }

    private static async Task<IReadOnlyList<VideoEncoder>> DetectHardwareEncodersAsync(string FfmpegPath)
    {
        VideoEncoder[] Candidates = [VideoEncoder.Nvidia, VideoEncoder.Intel, VideoEncoder.Amd];
        bool[] Results = await Task.WhenAll(Candidates.Select(Encoder => ProbeEncoderAsync(FfmpegPath, Encoder.Codec)));
        return Candidates.Where((_, Index) => Results[Index]).ToList();
    }

    private static async Task<bool> ProbeEncoderAsync(string FfmpegPath, string Encoder)
    {
        ProcessStartInfo StartInfo = new(FfmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        string[] Arguments = ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=black:s=256x144:r=30:d=0.05", "-frames:v", "1", "-c:v", Encoder, "-f", "null", "-"];
        foreach (string Argument in Arguments)
        {
            StartInfo.ArgumentList.Add(Argument);
        }

        try
        {
            using Process Process = Process.Start(StartInfo)!;
            Task Output = Process.StandardOutput.ReadToEndAsync();
            Task Error = Process.StandardError.ReadToEndAsync();
            using CancellationTokenSource Timeout = new(TimeSpan.FromSeconds(5));
            try
            {
                await Process.WaitForExitAsync(Timeout.Token);
            }
            catch (OperationCanceledException)
            {
                Process.Kill(true);
                return false;
            }

            await Task.WhenAll(Output, Error);
            return Process.ExitCode == 0;
        }
        catch (Exception Exception) when (Exception is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }

    private static int AudioChannels(ProjectState Project) => Project.ChannelLayout switch
    {
        "Mono" => 1,
        "5.1" => 6,
        _ => 2
    };

    private static string Number(double Value) => Value.ToString("0.####", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"time=(\d+:\d+:\d+(?:\.\d+)?)")]
    private static partial Regex ProgressPattern();

    private sealed class GraphBuilder(ProjectState Project, string WorkPath)
    {
        private readonly StringBuilder Graph = new();
        private int LabelCount;
        private int InputCount;

        public List<string> Inputs { get; } = [];

        public string BuildVideo()
        {
            if (TryBuildFlatVideo(out string? FlatGraph))
            {
                return FlatGraph;
            }

            double Width = Project.CanvasWidth;
            double Height = Project.CanvasHeight;
            string Fps = Number(Project.FramesPerSecond);
            string Current = Label();
            Graph.Append($"color=c=black:s={Project.CanvasWidth}x{Project.CanvasHeight}:r={Fps}:d={Number(Project.Duration)},format=yuv420p[{Current}];");

            foreach (Track Track in Project.Tracks.Where(Track => Track.Kind == TrackKind.Video && !Track.Mute).Reverse())
            {
                List<TimelineClip> Clips = Track.Clips.OrderBy(Clip => Clip.Start).ToList();
                for (int Index = 0; Index < Clips.Count; Index++)
                {
                    TimelineClip Clip = Clips[Index];
                    string Next = Label();
                    if (Clip.Kind == MediaKind.Text)
                    {
                        Graph.Append($"[{Current}]{DrawText(Clip)}[{Next}];");
                        Current = Next;
                        continue;
                    }

                    (double Tail, double FadeIn) = TransitionTiming(Clips, Index);
                    double Length = Clip.Duration + Tail;
                    int Input = AddInput(Clip, Length);
                    string Enable = $"enable='between(t,{Number(Clip.Start)},{Number(Clip.Start + Length)})'";
                    double AlphaFadeIn = Clip.Transition is TransitionKind.SlideLeft or TransitionKind.SlideRight ? Clip.FadeInSeconds : FadeIn;
                    string Fades = AlphaFades(AlphaFadeIn, Tail > 0 ? 0 : Clip.FadeOutSeconds, Length);
                    string Format = Fades.Length == 0 ? "format=yuv420p" : $"format=yuva420p{Fades}";
                    string Shift = $"setpts=PTS-STARTPTS+{Number(Clip.Start)}/TB";
                    string Source = $"{Input}:v";

                    if (Clip.Fit == FitMode.Blur)
                    {
                        Rect Backdrop = Reframe.Backdrop(Clip, Width, Height);
                        double BlurWidth = Math.Max(2, Math.Ceiling(Backdrop.Width / 8) * 2);
                        double BlurHeight = Math.Max(2, Math.Ceiling(Backdrop.Height / 8) * 2);
                        string Foreground = Label();
                        string Blurred = Label();
                        string Behind = Label();
                        Graph.Append($"[{Source}]split[{Foreground}][{Blurred}];");
                        Graph.Append($"[{Blurred}]fps={Fps},scale={Number(BlurWidth)}:{Number(BlurHeight)},boxblur=5:3,scale={Number(Backdrop.Width)}:{Number(Backdrop.Height)},setsar=1,eq=brightness=-0.06,{Format},{Shift}[{Blurred}x];");
                        Graph.Append($"[{Current}][{Blurred}x]overlay=x={Number(Backdrop.X)}:y={Number(Backdrop.Y)}:eof_action=pass:{Enable}[{Behind}];");
                        Current = Behind;
                        Source = Foreground;
                    }

                    Rect Layout = Reframe.Layout(Clip, Width, Height, Clip.InPoint);
                    string X = PositionExpression(Clip, Width, Layout.Width, Keyframe => Keyframe.X, Layout.X);
                    string Y = PositionExpression(Clip, Height, Layout.Height, Keyframe => Keyframe.Y, Layout.Y);
                    X = TransitionX(Clip, X, Width, Layout.Width, FadeIn);
                    string Scaled = Label();
                    Graph.Append($"[{Source}]fps={Fps},scale={Number(Layout.Width)}:{Number(Layout.Height)},setsar=1,{Format},{Shift}[{Scaled}];");
                    Graph.Append($"[{Current}][{Scaled}]overlay=x='{X}':y='{Y}':eof_action=pass:{Enable}[{Next}];");
                    Current = Next;
                }
            }

            Graph.Append($"[{Current}]format=yuv420p[VideoOut]");
            return Graph.ToString();
        }

        private bool TryBuildFlatVideo(out string GraphText)
        {
            GraphText = "";
            List<Track> ActiveTracks = Project.Tracks
                .Where(Track => Track.Kind == TrackKind.Video && !Track.Mute && Track.Clips.Count > 0)
                .ToList();
            if (ActiveTracks is not [Track Track])
            {
                return false;
            }

            List<TimelineClip> Clips = Track.Clips.OrderBy(Clip => Clip.Start).ToList();
            if (Clips.Any(Clip => Clip.Kind is not (MediaKind.Video or MediaKind.Image)
                    || Clip.Fit == FitMode.Blur
                    || Clip.Keyframes.Count != 0
                    || Clip.Transition != TransitionKind.None
                    || Clip.FadeInSeconds != 0
                    || Clip.FadeOutSeconds != 0)
                || Clips.Zip(Clips.Skip(1)).Any(Pair => Pair.First.End > Pair.Second.Start + 0.001))
            {
                return false;
            }

            if (Clips.Any(Clip =>
            {
                Rect Layout = Reframe.Layout(Clip, Project.CanvasWidth, Project.CanvasHeight, Clip.InPoint);
                return !((Layout.Width <= Project.CanvasWidth && Layout.Height <= Project.CanvasHeight)
                    || (Layout.Width >= Project.CanvasWidth && Layout.Height >= Project.CanvasHeight));
            }))
            {
                return false;
            }

            double Cursor = 0;
            string Fps = Number(Project.FramesPerSecond);
            List<string> Segments = [];
            foreach (TimelineClip Clip in Clips)
            {
                if (Clip.Start > Cursor + 0.001)
                {
                    Segments.Add(AddBlackSegment(Clip.Start - Cursor, Fps));
                }

                Rect Layout = Reframe.Layout(Clip, Project.CanvasWidth, Project.CanvasHeight, Clip.InPoint);
                bool Pads = Layout.Width <= Project.CanvasWidth && Layout.Height <= Project.CanvasHeight;
                int Input = AddInput(Clip, Clip.Duration);
                string Output = Label();
                Graph.Append($"[{Input}:v]fps={Fps},scale={Number(Layout.Width)}:{Number(Layout.Height)},setsar=1,format=yuv420p,trim=duration={Number(Clip.Duration)},setpts=PTS-STARTPTS");
                if (Pads)
                {
                    Graph.Append($",pad={Project.CanvasWidth}:{Project.CanvasHeight}:{Number(Layout.X)}:{Number(Layout.Y)}:color=black");
                }
                else
                {
                    Graph.Append($",crop={Project.CanvasWidth}:{Project.CanvasHeight}:{Number(-Layout.X)}:{Number(-Layout.Y)}");
                }

                Graph.Append($"[{Output}];");
                Segments.Add(Output);
                Cursor = Clip.End;
            }

            if (Project.Duration > Cursor + 0.001)
            {
                Segments.Add(AddBlackSegment(Project.Duration - Cursor, Fps));
            }

            if (Segments.Count == 1)
            {
                Graph.Append($"[{Segments[0]}]null[VideoOut]");
            }
            else
            {
                Graph.Append(string.Concat(Segments.Select(Segment => $"[{Segment}]")));
                Graph.Append($"concat=n={Segments.Count}:v=1:a=0[VideoOut]");
            }

            GraphText = Graph.ToString();
            return true;
        }

        private string AddBlackSegment(double Duration, string Fps)
        {
            string Output = Label();
            Graph.Append($"color=c=black:s={Project.CanvasWidth}x{Project.CanvasHeight}:r={Fps}:d={Number(Duration)},format=yuv420p[{Output}];");
            return Output;
        }

        public string BuildAudio()
        {
            Graph.Clear();
            string Layout = Project.ChannelLayout switch
            {
                "Mono" => "mono",
                "5.1" => "5.1",
                _ => "stereo"
            };
            string Format = $"aresample={Project.AudioSampleRate},aformat=sample_fmts=fltp:channel_layouts={Layout}";
            bool AnySolo = Project.Tracks.Any(Track => Track.Kind == TrackKind.Audio && Track.Solo);
            List<string> Mixed = [];

            foreach (Track Track in Project.Tracks.Where(Track => Track.Kind == TrackKind.Audio))
            {
                double TrackGain = Track.GainWith(AnySolo);
                if (TrackGain <= 0)
                {
                    continue;
                }

                List<TimelineClip> Clips = Track.Clips.OrderBy(Clip => Clip.Start).ToList();
                for (int Index = 0; Index < Clips.Count; Index++)
                {
                    TimelineClip Clip = Clips[Index];
                    if (Clip.Asset is { HasAudio: false })
                    {
                        continue;
                    }

                    (double Tail, double FadeIn) = TransitionTiming(Clips, Index);
                    double CrossfadeIn = AudioCrossfade.FadeInDuration(Project, Track, Clip, AnySolo);
                    FadeIn = Math.Max(FadeIn, CrossfadeIn);
                    CrossfadeSpan? CrossfadeOut = AudioCrossfade.FadeOut(Project, Track, Clip, AnySolo);
                    double Length = Clip.Duration + Tail;
                    double FadeOut = Tail > 0 ? Tail : Clip.FadeOutSeconds;
                    string Output = Label();
                    int Input = AddInput(Clip, Length);
                    Graph.Append($"[{Input}:a]{Format},volume={Number(Clip.Volume * TrackGain)}");
                    AppendEq(120, Clip.LowEq);
                    AppendEq(1000, Clip.MidEq);
                    AppendEq(8000, Clip.HighEq);
                    AppendAudioEffects(Clip);
                    if (FadeIn > 0)
                    {
                        string Curve = CrossfadeIn > 0 ? $":curve={FadeCurve(Clip.CrossfadeCurve)}" : "";
                        Graph.Append($",afade=t=in:st=0:d={Number(FadeIn)}{Curve}");
                    }

                    if (CrossfadeOut is { } Out)
                    {
                        Graph.Append($",afade=t=out:st={Number(Out.Start - Clip.Start)}:d={Number(Out.Duration)}:curve={FadeCurve(Out.Curve)}");
                    }
                    else if (FadeOut > 0)
                    {
                        Graph.Append($",afade=t=out:st={Number(Math.Max(0, Length - FadeOut))}:d={Number(FadeOut)}");
                    }

                    if (Track.Pan != 0 && Layout == "stereo")
                    {
                        Graph.Append($",pan=stereo|c0={Number(Math.Min(1, 1 - Track.Pan))}*c0|c1={Number(Math.Min(1, 1 + Track.Pan))}*c1");
                    }

                    Graph.Append($",adelay=delays={Number(Math.Round(Clip.Start * 1000))}:all=1[{Output}];");
                    Mixed.Add(Output);
                }
            }

            string Duration = Number(Project.Duration);
            if (Mixed.Count == 0)
            {
                Graph.Append($"anullsrc=r={Project.AudioSampleRate}:cl={Layout},atrim=0:{Duration}[AudioOut]");
            }
            else
            {
                Graph.Append(string.Concat(Mixed.Select(Name => $"[{Name}]")));
                Graph.Append($"amix=inputs={Mixed.Count}:normalize=0:duration=longest,volume={Number(Project.MasterGain)},apad=whole_dur={Duration},atrim=0:{Duration}[AudioOut]");
            }

            return Graph.ToString();
        }

        private static (double Tail, double FadeIn) TransitionTiming(IReadOnlyList<TimelineClip> Clips, int Index)
        {
            TimelineClip Clip = Clips[Index];
            TimelineClip? Previous = Index > 0 ? Clips[Index - 1] : null;
            TimelineClip? Following = Index + 1 < Clips.Count ? Clips[Index + 1] : null;
            double Tail = Following is not null && IsOverlapTransition(Following.Transition) && Math.Abs(Following.Start - Clip.End) < 0.001
                ? TransitionLength(Clip, Following)
                : 0;
            double FadeIn = Clip.Transition switch
            {
                TransitionKind.Fade => Clip.TransitionSeconds,
                TransitionKind.Dissolve when Previous is not null && Math.Abs(Clip.Start - Previous.End) < 0.001 => TransitionLength(Previous, Clip),
                TransitionKind.SlideLeft or TransitionKind.SlideRight when Previous is not null && Math.Abs(Clip.Start - Previous.End) < 0.001 => TransitionLength(Previous, Clip),
                _ => 0
            };
            return (Tail, Math.Max(FadeIn, Clip.FadeInSeconds));
        }

        private static bool IsOverlapTransition(TransitionKind Transition)
        {
            return Transition is TransitionKind.Dissolve or TransitionKind.SlideLeft or TransitionKind.SlideRight;
        }

        private static double TransitionLength(TimelineClip Outgoing, TimelineClip Incoming)
        {
            return Math.Min(Incoming.TransitionSeconds, Math.Min(Outgoing.Duration, Incoming.Duration) / 2);
        }

        private static string AlphaFades(double FadeIn, double FadeOut, double Length)
        {
            string Result = FadeIn > 0 ? $",fade=t=in:st=0:d={Number(FadeIn)}:alpha=1" : "";
            return FadeOut > 0 ? $"{Result},fade=t=out:st={Number(Math.Max(0, Length - FadeOut))}:d={Number(FadeOut)}:alpha=1" : Result;
        }

        private static string PositionExpression(TimelineClip Clip, double Canvas, double Size, Func<FocalKeyframe, double> Axis, double Fixed)
        {
            if (Clip.Keyframes.Count == 0 || Size <= Canvas)
            {
                return Number(Fixed);
            }

            string SourceTime = $"(t-{Number(Clip.Start)}+{Number(Clip.InPoint)})";
            IReadOnlyList<FocalKeyframe> Keys = Clip.Keyframes;
            string Focal = Number(Axis(Keys[^1]));
            for (int Index = Keys.Count - 1; Index > 0; Index--)
            {
                FocalKeyframe From = Keys[Index - 1];
                FocalKeyframe To = Keys[Index];
                string Progress = $"(({SourceTime}-{Number(From.Time)})/{Number(Math.Max(0.001, To.Time - From.Time))})";
                string Eased = $"({Progress}*{Progress}*(3-2*{Progress}))";
                Focal = $"if(lt({SourceTime},{Number(To.Time)}),{Number(Axis(From))}+({Number(Axis(To) - Axis(From))})*{Eased},{Focal})";
            }

            Focal = $"if(lt({SourceTime},{Number(Keys[0].Time)}),{Number(Axis(Keys[0]))},{Focal})";
            return $"round(clip({Number(Canvas / 2)}-({Focal})*{Number(Size)},{Number(Canvas - Size)},0))";
        }

        private static string TransitionX(TimelineClip Clip, string X, double CanvasWidth, double ClipWidth, double FadeIn)
        {
            if (FadeIn <= 0 || Clip.Transition is not (TransitionKind.SlideLeft or TransitionKind.SlideRight))
            {
                return X;
            }

            string Progress = $"clip((t-{Number(Clip.Start)})/{Number(FadeIn)},0,1)";
            return Clip.Transition == TransitionKind.SlideLeft
                ? $"({X})+(1-{Progress})*{Number(CanvasWidth)}"
                : $"({X})-(1-{Progress})*(({X})+{Number(ClipWidth)})";
        }

        private string DrawText(TimelineClip Clip)
        {
            string TextPath = Path.Combine(WorkPath, $"{Clip.Id:N}.txt");
            File.WriteAllText(TextPath, Clip.Text.ReplaceLineEndings("\n"), new UTF8Encoding(false));
            IReadOnlyDictionary<string, string> Fonts = Clip switch
            {
                { TextBold: true, TextItalic: true } => Config.BoldItalicFonts,
                { TextBold: true } => Config.BoldFonts,
                { TextItalic: true } => Config.ItalicFonts,
                _ => Config.Fonts
            };
            string FontName = Fonts.GetValueOrDefault(Clip.FontFamily)
                ?? Config.Fonts.GetValueOrDefault(Clip.FontFamily, "segoeui.ttf");
            string FontFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), FontName);
            string Color = Clip.TextColor.TrimStart('#');
            string Outline = Clip.Outline && Clip.TextOutline > 0 ? $":borderw={Number(Clip.TextOutline)}:bordercolor=black" : "";
            string Box = Clip.TextBackground
                ? $":box=1:boxcolor=0x{Clip.TextBackgroundColor.TrimStart('#')}@{Number(Clip.TextBackgroundOpacity * Clip.TextOpacity)}:boxborderw={Number(Clip.TextPadding)}"
                : "";
            string Alignment = Clip.TextAlignment switch
            {
                TextAlignmentMode.Left => "L",
                TextAlignmentMode.Right => "R",
                _ => "C"
            };
            return $"drawtext=textfile='{FilterPath(TextPath)}':expansion=none:fontfile='{FilterPath(FontFile)}':fontsize={Number(Clip.FontSize)}:fontcolor=0x{Color}@{Number(Clip.TextOpacity)}{Outline}{Box}"
                + $":text_align={Alignment}:x=w*{Number(Clip.PositionX)}-text_w/2:y=h*{Number(Clip.PositionY)}-text_h/2:enable='between(t,{Number(Clip.Start)},{Number(Clip.End)})'";
        }

        private void AppendEq(int Frequency, double Gain)
        {
            if (Gain != 0)
            {
                Graph.Append($",equalizer=f={Frequency}:t=q:w=1:g={Number(Gain)}");
            }
        }

        private void AppendAudioEffects(TimelineClip Clip)
        {
            if (Clip.HighPassHz > 0)
            {
                Graph.Append($",highpass=f={Number(Clip.HighPassHz)}");
            }

            if (Clip.LowPassHz > 0)
            {
                Graph.Append($",lowpass=f={Number(Clip.LowPassHz)}");
            }

            if (Clip.NoiseGate)
            {
                Graph.Append($",agate=threshold={Number(Math.Pow(10, Clip.NoiseGateThresholdDb / 20))}:ratio=8:attack=10:release=120");
            }

            if (Clip.Compressor)
            {
                Graph.Append($",acompressor=threshold={Number(Math.Pow(10, Clip.CompressorThresholdDb / 20))}:ratio={Number(Clip.CompressorRatio)}:attack={Number(Clip.CompressorAttackMs)}:release={Number(Clip.CompressorReleaseMs)}:makeup={Number(Track.DecibelsToGain(Clip.CompressorMakeupDb))}");
            }

            if (Clip.Room > 0)
            {
                double Delay = 35 + Clip.Room * 45;
                double Decay = 0.1 + Clip.Room * 0.45;
                Graph.Append($",aecho=in_gain=0.9:out_gain=0.85:delays={Number(Delay)}:decays={Number(Decay)}");
            }

            if (Clip.Limiter)
            {
                Graph.Append($",alimiter=limit={Number(Track.DecibelsToGain(Clip.LimiterCeilingDb))}:attack=5:release=50");
            }
        }

        private static string FadeCurve(CrossfadeCurve Curve) => Curve switch
        {
            CrossfadeCurve.Linear => "tri",
            CrossfadeCurve.Exponential => "exp",
            _ => "qsin"
        };

        private int AddInput(TimelineClip Clip, double Length)
        {
            if (Clip.Kind == MediaKind.Image)
            {
                Inputs.AddRange(["-loop", "1", "-framerate", Number(Project.FramesPerSecond), "-t", Number(Length), "-i", Clip.FilePath]);
            }
            else
            {
                Inputs.AddRange(["-ss", Number(Clip.InPoint), "-t", Number(Length), "-i", Clip.FilePath]);
            }

            return InputCount++;
        }

        private string Label() => $"L{LabelCount++}";

        private static string FilterPath(string FilePath) => FilePath.Replace('\\', '/').Replace(":", "\\:", StringComparison.Ordinal);

    }
}

public enum ExportSpeed
{
    Fastest,
    Fast,
    Balanced,
    Quality
}

public sealed record ExportPreset(string Name, string CpuPreset, ExportSpeed Speed, double BitrateScale)
{
    public override string ToString() => Name;
}

public sealed record VideoEncoder(string Codec, string DisplayName)
{
    public static readonly VideoEncoder Cpu = new("libx264", "CPU · x264");
    public static readonly VideoEncoder Nvidia = new("h264_nvenc", "GPU · NVIDIA NVENC");
    public static readonly VideoEncoder Intel = new("h264_qsv", "GPU · Intel Quick Sync");
    public static readonly VideoEncoder Amd = new("h264_amf", "GPU · AMD AMF");
    public static readonly VideoEncoder Vp9 = new("libvpx-vp9", "CPU · VP9");
}
