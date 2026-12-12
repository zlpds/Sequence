using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using Sequence.App.Engine;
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

    public async Task ExportAsync(ProjectState Project, string OutputPath, ExportPreset Preset, IProgress<double> Progress, CancellationToken CancellationToken, string? AudioCopyPath = null, ExportControl? Control = null)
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

        if (Project.Tracks.Any(Track => Track.IsCaptions) && Project.CaptionExport != "Burn in")
        {
            if (Project.CaptionExport == "Sidecar file" && !AudioExtensions.Contains(Path.GetExtension(OutputPath)))
            {
                Captions.Write(Captions.From(Project), Path.ChangeExtension(OutputPath, ".srt"));
            }

            Project = Captions.WithoutCaptions(Project);
        }

        string Extension = Path.GetExtension(OutputPath).ToLowerInvariant();
        IReadOnlyList<string> Arguments;
        bool AudioCopySeparately = false;
        bool Video = false;
        if (AudioCopyPath is not null && AudioExtensions.Contains(Extension))
        {
            throw new InvalidOperationException("An audio export already is the sound. Pick a video format to save a WAV alongside it.");
        }

        if (Preset.Speed == ExportSpeed.Fastest
            && !TryBuildSmartCopyArguments(Project, OutputPath, out _)
            && SmartRender.Candidates(Project, OutputPath) is { } Candidates
            && await SmartRender.PlanAsync(Project, Candidates, Path.Combine(Path.GetDirectoryName(FfmpegPath) ?? "", "ffprobe.exe"), CancellationToken) is { } Spans)
        {
            VideoEncoder Stitcher = await ResolveVideoEncoderAsync(Project, Extension, FfmpegPath, CancellationToken);
            await SmartRender.ExportAsync(Project, Spans, OutputPath, FfmpegPath, Stitcher, Control, async SoundPath =>
            {
                await new FfmpegExportService().ExportAsync(Project, SoundPath, Preset, new Progress<double>(), CancellationToken, null, Control);
                if (AudioCopyPath is not null)
                {
                    File.Copy(SoundPath, AudioCopyPath, true);
                }
            }, Progress, CancellationToken);
            ActiveEncoderName = "Smart render · only changed frames re-encoded";
            return;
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
            Arguments = BuildArguments(Project, OutputPath, Preset, Encoder, AudioCopyPath);
            Video = !AudioExtensions.Contains(Extension);
        }

        ProcessStartInfo StartInfo = new(FfmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardInput = Video,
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
            if (Time.Success)
            {
                if (!Video && TimeSpan.TryParse(Time.Groups[1].Value, CultureInfo.InvariantCulture, out TimeSpan Elapsed))
                {
                    Progress.Report(Math.Clamp(Elapsed.TotalSeconds / Duration, 0, 1));
                }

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
        Scheduler.Lower(Process, ProcessPriorityClass.BelowNormal);
        Control?.Attach(Process);
        Process.BeginErrorReadLine();
        try
        {
            if (Video)
            {
                await RenderFramesAsync(Project, Process, Progress, Control, CancellationToken);
            }

            await Process.WaitForExitAsync(CancellationToken);
        }
        catch (OperationCanceledException)
        {
            Process.Kill(true);
            File.Delete(OutputPath);
            throw;
        }
        finally
        {
            Control?.Detach(Process);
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
            await new FfmpegExportService().ExportAsync(Project, AudioCopyPath!, Preset, new Progress<double>(), CancellationToken, null, Control);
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
            || Video.IsRetimed
            || Video.Opacity != 1
            || Video.Rotation != 0
            || Video.OffsetX != 0
            || Video.OffsetY != 0
            || Video.Animation.Count != 0
            || Video.Keyframes.Count != 0
            || Video.HasLook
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
            || Sound.IsRetimed
            || Sound.Animation.Count != 0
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

    public static IReadOnlyList<string> BuildArguments(ProjectState Project, string OutputPath, ExportPreset Preset)
    {
        string Extension = Path.GetExtension(OutputPath).ToLowerInvariant();
        return BuildArguments(Project, OutputPath, Preset, ResolveConfiguredEncoder(Project, Extension));
    }

    private static IReadOnlyList<string> BuildArguments(ProjectState Project, string OutputPath, ExportPreset Preset, VideoEncoder Encoder, string? AudioCopyPath = null)
    {
        bool AudioOnly = AudioExtensions.Contains(Path.GetExtension(OutputPath));
        GraphBuilder Builder = new(ProjectService.Flatten(Project), AudioOnly ? 0 : 1);
        bool AudioCopy = AudioCopyPath is not null && !AudioOnly;
        string Matrix = Project.ColorSpace == "Rec. 709" ? "bt709" : "smpte170m";
        string Graph = AudioOnly ? Builder.BuildAudio() : $"[0:v]setparams=range=tv:colorspace={Matrix}:color_primaries={Matrix}:color_trc={Matrix},format=yuv420p[VideoOut];{Builder.BuildAudio()}";
        if (AudioCopy)
        {
            Graph += ";[AudioOut]asplit=2[AudioMain][AudioCopy]";
        }

        List<string> Arguments = ["-y", "-hide_banner"];
        if (!AudioOnly)
        {
            (int Width, int Height) = FrameSize(Project);
            Arguments.AddRange(["-f", "rawvideo", "-pix_fmt", "nv12", "-s", $"{Width}x{Height}", "-framerate", Rate(Project.FramesPerSecond), "-i", "pipe:0"]);
        }
        else
        {
            Arguments.Add("-nostdin");
        }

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

    public static IReadOnlyList<double> FrameTimes(ProjectState Project)
    {
        double Rate = Math.Max(1, Project.FramesPerSecond);
        int Count = Math.Max(1, (int)Math.Round(Project.Duration * Rate));
        return Enumerable.Range(0, Count).Select(Index => Index / Rate).ToList();
    }

    private static (int Width, int Height) FrameSize(ProjectState Project) => (Project.CanvasWidth + (Project.CanvasWidth & 1), Project.CanvasHeight + (Project.CanvasHeight & 1));

    private static string Rate(double FramesPerSecond)
    {
        foreach (int Whole in new[] { 24, 30, 48, 60, 120 })
        {
            if (Math.Abs(FramesPerSecond - Whole * 1000 / 1001.0) < 0.005)
            {
                return $"{Whole * 1000}/1001";
            }
        }

        return Number(FramesPerSecond);
    }

    private static async Task RenderFramesAsync(ProjectState Project, Process Encoder, IProgress<double> Progress, ExportControl? Control, CancellationToken CancellationToken)
    {
        Dictionary<TimelineClip, GpuFrame?> Texts = await TextImagesAsync(Project);
        try
        {
            await Task.Run(() =>
            {
                using OffscreenRenderer Renderer = new(Project, Texts, Nv12: true);
                IReadOnlyList<double> Times = FrameTimes(Project);
                Stream Input = Encoder.StandardInput.BaseStream;
                try
                {
                    Renderer.Render(Times, (Index, Pixels) =>
                    {
                        Input.Write(Pixels);
                        Progress.Report((Index + 1) / (double)Times.Count);
                    }, CancellationToken, Control is null ? null : () => Control.Paused);
                }
                catch (IOException)
                {
                }
                finally
                {
                    try
                    {
                        Input.Close();
                    }
                    catch (IOException)
                    {
                    }
                }
            }, CancellationToken);
        }
        finally
        {
            foreach (GpuFrame? Text in Texts.Values)
            {
                Text?.Dispose();
            }
        }
    }

    internal static Task<Dictionary<TimelineClip, GpuFrame?>> TextImagesAsync(ProjectState Project)
    {
        if (Application.Current?.Dispatcher is { } Ui)
        {
            return Ui.InvokeAsync(() => OffscreenRenderer.RasterizeTexts(Project)).Task;
        }

        TaskCompletionSource<Dictionary<TimelineClip, GpuFrame?>> Done = new();
        Thread Worker = new(() =>
        {
            try
            {
                Done.SetResult(OffscreenRenderer.RasterizeTexts(Project));
            }
            catch (Exception Error)
            {
                Done.SetException(Error);
            }
        });
        Worker.SetApartmentState(ApartmentState.STA);
        Worker.Start();
        return Done.Task;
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

    private sealed class GraphBuilder(ProjectState Project, int FirstInput)
    {
        private readonly StringBuilder Graph = new();
        private int LabelCount;
        private int InputCount = FirstInput;

        public List<string> Inputs { get; } = [];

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

                    if (Clip.IsFrozen)
                    {
                        continue;
                    }

                    (double Tail, double FadeIn) = RenderPlan.TransitionTiming(Clips, Index);
                    double CrossfadeIn = AudioCrossfade.FadeInDuration(Project, Track, Clip, AnySolo);
                    FadeIn = Math.Max(FadeIn, CrossfadeIn);
                    CrossfadeSpan? CrossfadeOut = AudioCrossfade.FadeOut(Project, Track, Clip, AnySolo);
                    double Length = Clip.Duration + Tail;
                    double FadeOut = Tail > 0 ? Tail : Clip.FadeOutSeconds;
                    string Output = Label();
                    string Timed = Retime(Clip, Length, Format);
                    string Name = $"c{InputCount}";
                    Graph.Append($"[{Timed}]{Commands(Clip, Length, Name)}volume={Gain(Clip, TrackGain)}:eval=frame");
                    AppendEq(Clip, "LowEq", 120, Clip.LowEq, Name);
                    AppendEq(Clip, "MidEq", 1000, Clip.MidEq, Name);
                    AppendEq(Clip, "HighEq", 8000, Clip.HighEq, Name);
                    AppendAudioEffects(Clip, Name);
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

        private void AppendEq(TimelineClip Clip, string Property, int Frequency, double Gain, string Name)
        {
            if (Gain != 0 || Animated(Clip, Property))
            {
                Graph.Append($",equalizer@{Name}{Property}=f={Frequency}:t=q:w=1:g={Number(Start(Clip, Property, Gain))}");
            }
        }

        private void AppendAudioEffects(TimelineClip Clip, string Name)
        {
            if (Clip.HighPassHz > 0 || Animated(Clip, "HighPassHz"))
            {
                Graph.Append($",highpass@{Name}HighPassHz=f={Number(Math.Max(Config.MinimumFilterHz, Start(Clip, "HighPassHz", Clip.HighPassHz)))}");
            }

            if (Clip.LowPassHz > 0 || Animated(Clip, "LowPassHz"))
            {
                Graph.Append($",lowpass@{Name}LowPassHz=f={Number(Math.Max(Config.MinimumFilterHz, Start(Clip, "LowPassHz", Clip.LowPassHz)))}");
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

        private static readonly (string Property, string Filter, string Option)[] Steered =
        [
            ("LowEq", "equalizer", "g"), ("MidEq", "equalizer", "g"), ("HighEq", "equalizer", "g"), ("HighPassHz", "highpass", "f"), ("LowPassHz", "lowpass", "f")
        ];

        private static bool Animated(TimelineClip Clip, string Property) => Clip.Animation.Any(Key => Key.Property == Property);

        private static double Start(TimelineClip Clip, string Property, double Static) => Clip.ValueAt(Property, 0, Static);

        private static string Commands(TimelineClip Clip, double Length, string Name)
        {
            List<string> Lines = [];
            foreach ((string Property, string Filter, string Option) in Steered.Where(Item => Animated(Clip, Item.Property)))
            {
                double Static = (double)typeof(TimelineClip).GetProperty(Property)!.GetValue(Clip)!;
                for (double Time = 0; Time < Length; Time += Config.AutomationStepSeconds)
                {
                    double Value = Clip.ValueAt(Property, Time, Static);
                    Value = Filter == "equalizer" ? Value : Math.Max(Config.MinimumFilterHz, Value);
                    Lines.Add($"{Number(Time)} {Filter}@{Name}{Property} {Option} {Number(Value)}");
                }
            }

            return Lines.Count == 0 ? "" : $"asendcmd=c='{string.Join(';', Lines)}',";
        }

        private static string Gain(TimelineClip Clip, double TrackGain)
        {
            List<PropertyKeyframe> Keys = Clip.Animation.Where(Key => Key.Property == "Volume").OrderBy(Key => Key.Time).ToList();
            if (Keys.Count == 0)
            {
                return Number(Clip.Volume * TrackGain);
            }

            string Expression = Number(Keys[^1].Value * TrackGain);
            for (int Index = Keys.Count - 1; Index > 0; Index--)
            {
                PropertyKeyframe From = Keys[Index - 1];
                PropertyKeyframe To = Keys[Index];
                string Progress = $"((t-{Number(From.Time)})/{Number(Math.Max(0.001, To.Time - From.Time))})";
                string Shaped = From.Easing switch
                {
                    KeyEasing.Hold => "0",
                    KeyEasing.Linear => Progress,
                    _ => $"({Progress}*{Progress}*(3-2*{Progress}))"
                };
                Expression = $"if(lt(t,{Number(To.Time)}),({Number(From.Value)}+({Number(To.Value - From.Value)})*{Shaped})*{Number(TrackGain)},{Expression})";
            }

            return $"'if(lt(t,{Number(Keys[0].Time)}),{Number(Keys[0].Value * TrackGain)},{Expression})'";
        }

        private string Retime(TimelineClip Clip, double Length, string Format)
        {
            bool Shaped = Clip.Animation.Any(Key => Key.Property is "Speed" or "Time");
            double SourceStart = Shaped ? Clip.InPoint : Clip.Reverse ? Math.Max(0, Clip.OutPoint - Length * Clip.Speed) : Clip.InPoint;
            double SourceSpan = Shaped ? Clip.OutPoint - Clip.InPoint + Length : Length * Clip.Speed;
            int Input = AddInput(Clip, SourceStart, SourceSpan);
            string Timed = Label();
            if (!Shaped)
            {
                string Reverse = Clip.Reverse ? ",areverse" : "";
                Graph.Append($"[{Input}:a]{Format}{Reverse}{Tempo(Clip.Speed, Clip.PreservePitch)}[{Timed}];");
                return Timed;
            }

            int Count = Math.Max(1, (int)Math.Ceiling(Length / Config.RetimeSegmentSeconds));
            List<string> Parts = Enumerable.Range(0, Count).Select(_ => Label()).ToList();
            Graph.Append($"[{Input}:a]{Format},asplit={Count}{string.Concat(Parts.Select(Part => $"[{Part}]"))};");
            List<string> Done = [];
            for (int Index = 0; Index < Count; Index++)
            {
                double From = Index * Config.RetimeSegmentSeconds;
                double To = Math.Min(Length, From + Config.RetimeSegmentSeconds);
                double A = Clip.SourceTimeAt(From) - SourceStart;
                double B = Clip.SourceTimeAt(To) - SourceStart;
                double Speed = Math.Abs(B - A) / Math.Max(1e-6, To - From);
                string Piece = Label();
                if (Speed < Config.MinimumSpeed)
                {
                    Graph.Append($"[{Parts[Index]}]atrim=start=0:end={Number(To - From)},asetpts=PTS-STARTPTS,volume=0[{Piece}];");
                }
                else
                {
                    string Reverse = B < A ? ",areverse" : "";
                    Graph.Append($"[{Parts[Index]}]atrim=start={Number(Math.Min(A, B))}:end={Number(Math.Max(A, B))},asetpts=PTS-STARTPTS{Reverse}{Tempo(Speed, Clip.PreservePitch)}[{Piece}];");
                }

                Done.Add(Piece);
            }

            Graph.Append($"{string.Concat(Done.Select(Piece => $"[{Piece}]"))}concat=n={Count}:v=0:a=1[{Timed}];");
            return Timed;
        }

        private string Tempo(double Speed, bool PreservePitch)
        {
            if (Math.Abs(Speed - 1) < 0.001)
            {
                return "";
            }

            if (!PreservePitch)
            {
                return $",asetrate={Number(Project.AudioSampleRate * Speed)},aresample={Project.AudioSampleRate}";
            }

            StringBuilder Chain = new();
            while (Speed < 0.5)
            {
                Chain.Append(",atempo=0.5");
                Speed /= 0.5;
            }

            while (Speed > 100)
            {
                Chain.Append(",atempo=100");
                Speed /= 100;
            }

            return Chain.Append($",atempo={Number(Speed)}").ToString();
        }

        private int AddInput(TimelineClip Clip, double From, double Length)
        {
            Inputs.AddRange(["-ss", Number(From), "-t", Number(Length), "-i", Clip.FilePath]);
            return InputCount++;
        }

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

    }
}

public sealed class ExportControl
{
    private readonly List<Process> Processes = [];
    private volatile bool PausedValue;

    public bool Paused
    {
        get => PausedValue;
        set
        {
            lock (Processes)
            {
                PausedValue = value;
                foreach (Process Process in Processes)
                {
                    Hold(Process, value);
                }
            }
        }
    }

    internal void Attach(Process Process)
    {
        lock (Processes)
        {
            Processes.Add(Process);
            Hold(Process, PausedValue);
        }
    }

    internal void Detach(Process Process)
    {
        lock (Processes)
        {
            Processes.Remove(Process);
        }
    }

    private static void Hold(Process Process, bool Suspend)
    {
        try
        {
            if (!Process.HasExited)
            {
                _ = Suspend ? NtSuspendProcess(Process.Handle) : NtResumeProcess(Process.Handle);
            }
        }
        catch (Exception Error) when (Error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(nint Handle);

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(nint Handle);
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
