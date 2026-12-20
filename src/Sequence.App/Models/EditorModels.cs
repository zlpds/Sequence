using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using System.Windows;

namespace Sequence.App.Models;

public sealed class ProjectState : ObservableObject
{
    private string Name = "Untitled";
    private int Width = 1920;
    private int Height = 1080;
    private double FrameRate = 60;
    private int VideoBitrate = 12_000;
    private int AudioBitrate = 384;
    private int SampleRate = 48_000;
    private string ChannelLayoutValue = "Stereo";
    private string ColorSpaceValue = "Rec. 709";
    private string EncoderPreferenceValue = "Auto";
    private string PreviewQualityValue = Engine.EngineSettings.Current.PreviewQuality;
    private bool UseProxiesValue = Engine.EngineSettings.Current.UseProxies;
    private int RenderThreadsValue;
    private bool ShowSafeAreasValue;
    private double MasterVolumeDbValue;
    private double MasterMeterValue;
    private double? RangeInValue;
    private double? RangeOutValue;
    private string? CoverImageValue;
    private string CaptionExportValue = "Burn in";
    private double LoudnessTargetValue;
    private string VideoCodecValue = "H.264";
    private string CodecProfileValue = "Auto";
    private string RateControlValue = "Variable bitrate";
    private int QualityValue = 20;
    private int BitDepthValue = 8;
    private double ExportFrameRateValue;
    private string AudioCodecValue = "Auto";
    private bool ExportAlphaValue;

    [JsonPropertyOrder(-1)]
    public int FormatVersion
    {
        get => Sequences.Count > 0 || OpenSequenceId != Guid.Empty ? 2 : 1;
        set => FormatVersionRead = value;
    }

    [JsonIgnore]
    public int FormatVersionRead { get; private set; } = 1;

    private ObservableCollection<Track> TracksValue =
    [
        new() { Name = "V1", Kind = TrackKind.Video },
        new() { Name = "A1", Kind = TrackKind.Audio }
    ];

    private string OpenSequenceNameValue = "Main timeline";

    public string ProjectName
    {
        get => Name;
        set => SetField(ref Name, value);
    }

    public string VideoCodec
    {
        get => VideoCodecValue;
        set => SetField(ref VideoCodecValue, value);
    }

    public string CodecProfile
    {
        get => CodecProfileValue;
        set => SetField(ref CodecProfileValue, value);
    }

    public string RateControl
    {
        get => RateControlValue;
        set => SetField(ref RateControlValue, value);
    }

    public int Quality
    {
        get => QualityValue;
        set => SetField(ref QualityValue, Math.Clamp(value, 0, 51));
    }

    public int BitDepth
    {
        get => BitDepthValue;
        set => SetField(ref BitDepthValue, value >= 10 ? 10 : 8);
    }

    public double ExportFrameRate
    {
        get => ExportFrameRateValue;
        set => SetField(ref ExportFrameRateValue, Math.Max(0, value));
    }

    public string AudioCodec
    {
        get => AudioCodecValue;
        set => SetField(ref AudioCodecValue, value);
    }

    public bool ExportAlpha
    {
        get => ExportAlphaValue;
        set => SetField(ref ExportAlphaValue, value);
    }

    [JsonIgnore]
    public bool IsHdr => ColorSpace is "Rec. 2020 PQ" or "Rec. 2020 HLG";

    public string CaptionExport
    {
        get => CaptionExportValue;
        set => SetField(ref CaptionExportValue, value);
    }

    public string? CoverImagePath
    {
        get => CoverImageValue;
        set => SetField(ref CoverImageValue, value);
    }

    public void CopySettingsTo(ProjectState Target)
    {
        Target.ProjectName = ProjectName;
        Target.CoverImagePath = CoverImagePath;
        Target.CanvasWidth = CanvasWidth;
        Target.CanvasHeight = CanvasHeight;
        Target.FramesPerSecond = FramesPerSecond;
        Target.ColorSpace = ColorSpace;
        Target.ShowSafeAreas = ShowSafeAreas;
        Target.AudioSampleRate = AudioSampleRate;
        Target.ChannelLayout = ChannelLayout;
        Target.VideoBitrateKbps = VideoBitrateKbps;
        Target.AudioBitrateKbps = AudioBitrateKbps;
        Target.EncoderPreference = EncoderPreference;
        Target.RenderThreads = RenderThreads;
        Target.PreviewQuality = PreviewQuality;
        Target.UseProxies = UseProxies;
        Target.CaptionExport = CaptionExport;
        Target.VideoCodec = VideoCodec;
        Target.CodecProfile = CodecProfile;
        Target.RateControl = RateControl;
        Target.Quality = Quality;
        Target.BitDepth = BitDepth;
        Target.ExportFrameRate = ExportFrameRate;
        Target.AudioCodec = AudioCodec;
        Target.ExportAlpha = ExportAlpha;
        Target.LoudnessTarget = LoudnessTarget;
    }

    public int CanvasWidth
    {
        get => Width;
        set
        {
            if (SetField(ref Width, Math.Max(16, value)))
            {
                OnFormatChanged();
            }
        }
    }

    public int CanvasHeight
    {
        get => Height;
        set
        {
            if (SetField(ref Height, Math.Max(16, value)))
            {
                OnFormatChanged();
            }
        }
    }

    public double FramesPerSecond
    {
        get => FrameRate;
        set
        {
            if (SetField(ref FrameRate, value))
            {
                OnPropertyChanged(nameof(FormatLabel));
            }
        }
    }

    public int VideoBitrateKbps
    {
        get => VideoBitrate;
        set => SetField(ref VideoBitrate, value);
    }

    public int AudioBitrateKbps
    {
        get => AudioBitrate;
        set => SetField(ref AudioBitrate, value);
    }

    public int AudioSampleRate
    {
        get => SampleRate;
        set => SetField(ref SampleRate, value);
    }

    public string ChannelLayout
    {
        get => ChannelLayoutValue;
        set => SetField(ref ChannelLayoutValue, value);
    }

    public string ColorSpace
    {
        get => ColorSpaceValue;
        set => SetField(ref ColorSpaceValue, value);
    }

    public string EncoderPreference
    {
        get => EncoderPreferenceValue;
        set => SetField(ref EncoderPreferenceValue, value);
    }

    public int RenderThreads
    {
        get => RenderThreadsValue;
        set => SetField(ref RenderThreadsValue, value);
    }

    public string PreviewQuality
    {
        get => PreviewQualityValue;
        set => SetField(ref PreviewQualityValue, value);
    }

    public bool UseProxies
    {
        get => UseProxiesValue;
        set => SetField(ref UseProxiesValue, value);
    }

    public FitMode DefaultFit { get; set; }

    public bool ShowSafeAreas
    {
        get => ShowSafeAreasValue;
        set => SetField(ref ShowSafeAreasValue, value);
    }

    public double MasterVolumeDb
    {
        get => MasterVolumeDbValue;
        set
        {
            if (SetField(ref MasterVolumeDbValue, value))
            {
                OnPropertyChanged(nameof(MasterVolumeLabel));
            }
        }
    }

    [JsonIgnore]
    public double MasterMeter
    {
        get => MasterMeterValue;
        set => SetField(ref MasterMeterValue, value);
    }

    [JsonIgnore]
    public double MasterGain => Track.DecibelsToGain(MasterVolumeDb);

    [JsonIgnore]
    public string MasterVolumeLabel => Track.FormatDecibels(MasterVolumeDb);

    [JsonIgnore]
    public bool IsPortrait => CanvasHeight > CanvasWidth;

    [JsonIgnore]
    public string AspectRatio
    {
        get
        {
            int Divisor = GreatestCommonDivisor(CanvasWidth, CanvasHeight);
            return $"{CanvasWidth / Divisor}:{CanvasHeight / Divisor}";
        }
    }

    [JsonIgnore]
    public string ResolutionLabel => $"{CanvasWidth} × {CanvasHeight}";

    [JsonIgnore]
    public string FormatLabel => $"{CanvasWidth}×{CanvasHeight}  ·  {AspectRatio}  ·  {FramesPerSecond.ToString("0.###", CultureInfo.InvariantCulture)} fps";

    public ObservableCollection<MediaAsset> Assets { get; set; } = [];

    public List<string> Bins { get; set; } = [];

    public List<Guid> Multicams { get; set; } = [];

    public bool SmartCache { get; set; }

    public List<GradeStill> Stills { get; set; } = [];

    public ObservableCollection<TimelineMarker> Markers { get; set; } = [];

    public ObservableCollection<Track> Tracks
    {
        get => TracksValue;
        set => SetField(ref TracksValue, value);
    }

    public ObservableCollection<SequenceState> Sequences { get; set; } = [];

    public ObservableCollection<AudioBus> Buses { get; set; } = [];

    public ObservableCollection<ClipEffect> MasterEffects { get; set; } = [];

    public double LoudnessTarget
    {
        get => LoudnessTargetValue;
        set => SetField(ref LoudnessTargetValue, value);
    }

    public Guid OpenSequenceId { get; set; }

    public string OpenSequenceName
    {
        get => OpenSequenceNameValue;
        set => SetField(ref OpenSequenceNameValue, value);
    }

    [JsonIgnore]
    public IEnumerable<TimelineClip> EveryClip => AllClips.Concat(Sequences.SelectMany(Sequence => Sequence.Tracks).SelectMany(Track => Track.Clips));

    public ObservableCollection<Track>? TracksOf(Guid Id) => Id == OpenSequenceId ? Tracks : Sequences.FirstOrDefault(Sequence => Sequence.Id == Id)?.Tracks;

    public double LengthOf(Guid Id) => TracksOf(Id)?.SelectMany(Track => Track.Clips).Select(Clip => Clip.End).DefaultIfEmpty(0).Max() ?? 0;

    public string NameOf(Guid Id) => Id == OpenSequenceId ? OpenSequenceName : Sequences.FirstOrDefault(Sequence => Sequence.Id == Id)?.Name ?? "";

    public double? RangeIn
    {
        get => RangeInValue;
        set => SetField(ref RangeInValue, value is null ? null : Math.Max(0, value.Value));
    }

    public double? RangeOut
    {
        get => RangeOutValue;
        set => SetField(ref RangeOutValue, value is null ? null : Math.Max(0, value.Value));
    }

    [JsonIgnore]
    public IEnumerable<TimelineClip> AllClips => Tracks.SelectMany(Track => Track.Clips);

    [JsonIgnore]
    public double Duration => AllClips.Select(Clip => Clip.End).DefaultIfEmpty(0).Max();

    private void OnFormatChanged()
    {
        OnPropertyChanged(nameof(AspectRatio));
        OnPropertyChanged(nameof(ResolutionLabel));
        OnPropertyChanged(nameof(FormatLabel));
        OnPropertyChanged(nameof(IsPortrait));
    }

    private static int GreatestCommonDivisor(int Left, int Right)
    {
        while (Right != 0)
        {
            (Left, Right) = (Right, Left % Right);
        }

        return Math.Max(1, Left);
    }
}

public sealed class MediaAsset : ObservableObject
{
    private string FilePathValue = "";
    private string NameValue = "";
    private double DurationValue = Config.DefaultClipSeconds;
    private float[]? PeaksValue;
    private string? ThumbnailPathValue;
    private string BinValue = "";
    private string LabelValue = "";
    private bool FavoriteValue;
    private string NotesValue = "";

    public Guid Id { get; set; } = Guid.NewGuid();
    public string FilePath
    {
        get => FilePathValue;
        set
        {
            if (SetField(ref FilePathValue, value))
            {
                OnPropertyChanged(nameof(IsMissing));
                OnPropertyChanged(nameof(Hint));
                PcmPath = null;
            }
        }
    }
    public MediaKind Kind { get; set; }
    public double? MarkIn { get; set; }
    public double? MarkOut { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double FramesPerSecond { get; set; }
    public string VideoCodec { get; set; } = "";
    public bool HasAudio { get; set; }

    public string Name
    {
        get => NameValue;
        set => SetField(ref NameValue, value);
    }

    public string Bin
    {
        get => BinValue;
        set => SetField(ref BinValue, value);
    }

    public string Label
    {
        get => LabelValue;
        set => SetField(ref LabelValue, value);
    }

    public bool Favorite
    {
        get => FavoriteValue;
        set => SetField(ref FavoriteValue, value);
    }

    public string Notes
    {
        get => NotesValue;
        set
        {
            if (SetField(ref NotesValue, value))
            {
                OnPropertyChanged(nameof(Hint));
            }
        }
    }

    [JsonIgnore]
    public string Hint => Notes.Length > 0 ? $"{Notes}\n\n{FilePath}" : FilePath;

    [JsonIgnore]
    public string Resolution => Width > 0 && Height > 0 ? $"{Width}×{Height}" : "";

    public double Duration
    {
        get => DurationValue;
        set
        {
            if (SetField(ref DurationValue, value))
            {
                OnPropertyChanged(nameof(DurationLabel));
            }
        }
    }

    [JsonIgnore]
    public float[]? Peaks
    {
        get => PeaksValue;
        set => SetField(ref PeaksValue, value);
    }

    [JsonIgnore]
    public string? PcmPath { get; set; }

    [JsonIgnore]
    public string? ThumbnailPath
    {
        get => ThumbnailPathValue;
        set
        {
            if (SetField(ref ThumbnailPathValue, value))
            {
                ThumbnailImage = null;
                OnPropertyChanged(nameof(Thumbnail));
            }
        }
    }

    private System.Windows.Media.ImageSource? ThumbnailImage;

    [JsonIgnore]
    public System.Windows.Media.ImageSource? Thumbnail
    {
        get
        {
            if (ThumbnailImage is null && ThumbnailPath is { } FilePath && File.Exists(FilePath))
            {
                try
                {
                    System.Windows.Media.Imaging.BitmapImage Image = new();
                    Image.BeginInit();
                    Image.UriSource = new Uri(FilePath, UriKind.Absolute);
                    Image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    Image.DecodePixelWidth = 240;
                    Image.EndInit();
                    Image.Freeze();
                    ThumbnailImage = Image;
                }
                catch (Exception Error) when (Error is IOException or NotSupportedException or UnauthorizedAccessException)
                {
                }
            }

            return ThumbnailImage;
        }
    }

    [JsonIgnore]
    public bool IsSubclip { get; set; }

    public string DurationLabel => Kind == MediaKind.Image ? "Still" : Timecode.Short(IsSubclip ? (MarkOut ?? Duration) - (MarkIn ?? 0) : Duration);

    [JsonIgnore]
    public bool IsMissing => !string.IsNullOrWhiteSpace(FilePath) && !File.Exists(FilePath);
}

public sealed class SequenceState
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Timeline";
    public ObservableCollection<Track> Tracks { get; set; } =
    [
        new() { Name = "V1", Kind = TrackKind.Video },
        new() { Name = "A1", Kind = TrackKind.Audio }
    ];
}

public sealed class Track : ObservableObject
{
    private string GroupValue = "";

    public string Group
    {
        get => GroupValue;
        set => SetField(ref GroupValue, value);
    }

    private string NameValue = "";
    private bool IsCaptionsValue;
    private Guid OutputBusValue;
    private double VolumeDbValue;
    private double PanValue;
    private bool MuteValue;
    private bool SoloValue;
    private bool LockedValue;
    private bool TargetValue;
    private bool DuckValue;
    private double DuckDbValue = Config.DuckDb;
    private double MeterValue;

    public TrackKind Kind { get; set; }

    public ObservableCollection<TimelineClip> Clips
    {
        get => ClipsValue;
        set
        {
            if (OrderHooked)
            {
                ClipsValue.CollectionChanged -= ClipsChanged;
                OrderHooked = false;
            }

            ClipsValue = value;
            Reshuffled = true;
            TimelineEpoch.Bump();
        }
    }

    private ObservableCollection<TimelineClip> ClipsValue = [];
    private bool OrderHooked;
    private TrackOrder? OrderValue;

    private bool Reshuffled = true;

    private void ClipsChanged(object? Sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs Event)
    {
        Reshuffled = true;
        TimelineEpoch.Bump();
    }

    public TrackOrder Order()
    {
        if (!OrderHooked)
        {
            ClipsValue.CollectionChanged += ClipsChanged;
            OrderHooked = true;
        }

        int Now = TimelineEpoch.Value;
        if (OrderValue is { } Cached && Cached.Epoch == Now)
        {
            return Cached;
        }

        TimelineClip[] Sorted;
        if (OrderValue is { } Previous && !Reshuffled && Previous.Clips.Length == ClipsValue.Count)
        {
            Sorted = [.. Previous.Clips];
            for (int Index = 1; Index < Sorted.Length; Index++)
            {
                TimelineClip Moving = Sorted[Index];
                int Place = Index - 1;
                while (Place >= 0 && Sorted[Place].Start > Moving.Start)
                {
                    Sorted[Place + 1] = Sorted[Place];
                    Place--;
                }

                Sorted[Place + 1] = Moving;
            }
        }
        else
        {
            Sorted = [.. ClipsValue.OrderBy(Clip => Clip.Start)];
            Reshuffled = false;
        }

        double[] Reach = new double[Sorted.Length];
        double Furthest = double.NegativeInfinity;
        double Longest = 0;
        for (int Index = 0; Index < Sorted.Length; Index++)
        {
            Furthest = Math.Max(Furthest, Sorted[Index].End);
            Reach[Index] = Furthest;
            Longest = Math.Max(Longest, Math.Max(Sorted[Index].TransitionSeconds, Sorted[Index].CrossfadeSeconds));
        }

        return OrderValue = new TrackOrder(Now, Sorted, Reach, Longest);
    }

    public ObservableCollection<TrackSend> Sends { get; set; } = [];

    public Guid OutputBus
    {
        get => OutputBusValue;
        set => SetField(ref OutputBusValue, value);
    }

    public bool IsCaptions
    {
        get => IsCaptionsValue;
        set
        {
            if (SetField(ref IsCaptionsValue, value))
            {
                OnPropertyChanged(nameof(LongName));
            }
        }
    }


    public string Name
    {
        get => NameValue;
        set
        {
            if (SetField(ref NameValue, value))
            {
                OnPropertyChanged(nameof(LongName));
            }
        }
    }

    public double VolumeDb
    {
        get => VolumeDbValue;
        set
        {
            if (SetField(ref VolumeDbValue, value))
            {
                OnPropertyChanged(nameof(VolumeLabel));
            }
        }
    }

    public double Pan
    {
        get => PanValue;
        set => SetField(ref PanValue, Math.Clamp(value, -1, 1));
    }

    public bool Mute
    {
        get => MuteValue;
        set => SetField(ref MuteValue, value);
    }

    public bool Solo
    {
        get => SoloValue;
        set => SetField(ref SoloValue, value);
    }

    public bool Locked
    {
        get => LockedValue;
        set => SetField(ref LockedValue, value);
    }

    public bool Target
    {
        get => TargetValue;
        set => SetField(ref TargetValue, value);
    }

    public bool Duck
    {
        get => DuckValue;
        set => SetField(ref DuckValue, value);
    }

    public double DuckDb
    {
        get => DuckDbValue;
        set => SetField(ref DuckDbValue, Math.Clamp(value, Config.DuckDeepestDb, 0));
    }

    [JsonIgnore]
    public double Meter
    {
        get => MeterValue;
        set => SetField(ref MeterValue, value);
    }

    [JsonIgnore]
    public string VolumeLabel => FormatDecibels(VolumeDb);

    [JsonIgnore]
    public string LongName => IsCaptions ? $"Captions {Name[1..]}" : Kind == TrackKind.Video ? $"Video {Name[1..]}" : $"Audio {Name[1..]}";

    [JsonIgnore]
    public double Height => Kind == TrackKind.Video ? Config.VideoTrackHeight : Config.AudioTrackHeight;

    public double GainWith(bool AnySolo) => Mute || (AnySolo && !Solo) ? 0 : DecibelsToGain(VolumeDb);

    public TimelineClip? ClipAt(double Seconds) => Clips.FirstOrDefault(Clip => Seconds >= Clip.Start && Seconds < Clip.End);

    public static double DecibelsToGain(double Decibels) => Decibels <= Config.SilenceDb ? 0 : Math.Pow(10, Decibels / 20);

    public static string FormatDecibels(double Decibels) => Decibels <= Config.SilenceDb ? "-∞" : Decibels.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);
}

public sealed class TimelineMarker : ObservableObject
{
    private double TimeValue;
    private string NameValue = "Marker";
    private string ColorValue = Config.MarkerColors[0];

    public Guid Id { get; set; } = Guid.NewGuid();

    public double Time
    {
        get => TimeValue;
        set => SetField(ref TimeValue, Math.Max(0, value));
    }

    public string Name
    {
        get => NameValue;
        set => SetField(ref NameValue, value);
    }

    public string Color
    {
        get => ColorValue;
        set => SetField(ref ColorValue, value);
    }
}

public sealed class TimelineClip : ObservableObject
{
    [System.Text.Json.Serialization.JsonIgnore]
    public int Revision { get; private set; }

    protected override void OnPropertyChanged(string? PropertyName = null)
    {
        Revision++;
        if (PropertyName is nameof(Start) or nameof(InPoint) or nameof(OutPoint) or nameof(Speed) or nameof(HoldSeconds) or nameof(Transition) or nameof(TransitionSeconds) or nameof(CrossfadeSeconds))
        {
            TimelineEpoch.Bump();
        }

        base.OnPropertyChanged(PropertyName);
    }

    private string NameValue = "Clip";
    private double StartValue;
    private double InPointValue;
    private double OutPointValue = Config.DefaultClipSeconds;
    private Guid LinkIdValue;
    private TransitionKind TransitionValue;
    private double TransitionSecondsValue = Config.DissolveSeconds;
    private double VolumeValue = 1;
    private double FadeInValue;
    private double FadeOutValue;
    private double CrossfadeValue;
    private double LowEqValue;
    private double MidEqValue;
    private double HighEqValue;
    private CrossfadeCurve CrossfadeCurveValue = CrossfadeCurve.EqualPower;
    private double HighPassHzValue;
    private double LowPassHzValue;
    private bool NoiseGateValue;
    private double NoiseGateThresholdDbValue = -45;
    private bool CompressorValue;
    private double CompressorThresholdDbValue = -18;
    private double CompressorRatioValue = 4;
    private double CompressorAttackMsValue = 20;
    private double CompressorReleaseMsValue = 250;
    private double CompressorMakeupDbValue;
    private bool LimiterValue;
    private double LimiterCeilingDbValue = -1;
    private double RoomValue;
    private double SpeedValue = 1;
    private bool ReverseValue;
    private double HoldSecondsValue;
    private bool FrameBlendValue;
    private bool OpticalFlowValue;
    private int AngleValue;
    private int AudioAngleValue = -1;
    private double VoiceIsolationValue;
    private string VoiceModelValue = "";
    private bool DialogueLevelerValue;
    private bool PreservePitchValue = true;
    private double OpacityValue = 1;
    private double RotationValue;
    private double OffsetXValue;
    private double OffsetYValue;
    private FitMode FitValue;
    private double ZoomValue = 1;
    private double FocalXValue = 0.5;
    private double FocalYValue = 0.5;
    private string TextValue = "Your text";
    private string FontFamilyValue = "Segoe UI";
    private double FontSizeValue = Config.DefaultTextSize;
    private string TextColorValue = "#FFFFFF";
    private bool TextBoldValue = true;
    private bool TextItalicValue;
    private TextAlignmentMode TextAlignmentValue = TextAlignmentMode.Center;
    private double TextOpacityValue = 1;
    private bool TextBackgroundValue;
    private string TextBackgroundColorValue = "#111111";
    private double TextBackgroundOpacityValue = 0.75;
    private double TextPaddingValue = 16;
    private double TextOutlineValue = 6;
    private double PositionXValue = 0.5;
    private double PositionYValue = 0.5;
    private bool OutlineValue = true;
    private bool IsSelectedValue;
    private BlendMode BlendValue;
    private MatteMode MatteValue;
    private double TextTrackingValue;
    private double TextLineSpacingValue = 1;
    private bool TextKerningValue = true;
    private bool TextGradientValue;
    private string TextColor2Value = "#FFE14D";
    private double TextGradientAngleValue = 90;
    private string TextOutlineColorValue = "#000000";
    private double TextStroke2Value;
    private string TextStroke2ColorValue = "#FFFFFF";
    private bool TextShadowValue;
    private string TextShadowColorValue = "#000000";
    private double TextShadowOpacityValue = 0.6;
    private double TextShadowBlurValue = 10;
    private double TextShadowDistanceValue = 6;
    private double TextShadowAngleValue = 315;
    private TextReveal TextRevealValue;
    private TextReveal TextExitValue;
    private TextUnit TextRevealUnitValue = TextUnit.Word;
    private double TextRevealSecondsValue = 1;

    private double PanValue;
    private FadeCurve FadeInCurveValue;
    private FadeCurve FadeOutCurveValue;
    private double AnchorXValue = 0.5;
    private double AnchorYValue = 0.5;
    private Guid ParentIdValue;
    private bool CurvedPathValue;
    private bool MotionBlurValue;
    private double ShutterValue = 180;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AssetId { get; set; }
    public string FilePath { get; set; } = "";
    public MediaKind Kind { get; set; }
    public ObservableCollection<FocalKeyframe> Keyframes { get; set; } = [];

    public string Name
    {
        get => NameValue;
        set => SetField(ref NameValue, value);
    }

    public double Start
    {
        get => StartValue;
        set
        {
            if (SetField(ref StartValue, Math.Max(0, value)))
            {
                OnPropertyChanged(nameof(End));
            }
        }
    }

    public double InPoint
    {
        get => InPointValue;
        set
        {
            if (SetField(ref InPointValue, Math.Max(0, value)))
            {
                OnTimingChanged();
            }
        }
    }

    public double OutPoint
    {
        get => OutPointValue;
        set
        {
            if (SetField(ref OutPointValue, value))
            {
                OnTimingChanged();
            }
        }
    }

    public Guid LinkId
    {
        get => LinkIdValue;
        set
        {
            if (SetField(ref LinkIdValue, value))
            {
                OnPropertyChanged(nameof(IsLinked));
            }
        }
    }

    public TransitionKind Transition
    {
        get => TransitionValue;
        set => SetField(ref TransitionValue, value);
    }

    public double TransitionSeconds
    {
        get => TransitionSecondsValue;
        set => SetField(ref TransitionSecondsValue, Math.Clamp(value, Config.MinimumTransitionSeconds, Math.Min(Config.MaximumTransitionSeconds, Math.Max(Config.MinimumTransitionSeconds, Duration))));
    }

    public double Volume
    {
        get => VolumeValue;
        set => SetField(ref VolumeValue, value);
    }

    public double FadeInSeconds
    {
        get => FadeInValue;
        set => SetField(ref FadeInValue, Math.Clamp(value, 0, Math.Max(0, Duration)));
    }

    public double FadeOutSeconds
    {
        get => FadeOutValue;
        set => SetField(ref FadeOutValue, Math.Clamp(value, 0, Math.Max(0, Duration)));
    }

    public double CrossfadeSeconds
    {
        get => CrossfadeValue;
        set => SetField(ref CrossfadeValue, Math.Clamp(value, 0, Math.Min(Config.MaximumCrossfadeSeconds, Math.Max(0, Duration))));
    }

    public double LowEq
    {
        get => LowEqValue;
        set => SetField(ref LowEqValue, value);
    }

    public double MidEq
    {
        get => MidEqValue;
        set => SetField(ref MidEqValue, value);
    }

    public double HighEq
    {
        get => HighEqValue;
        set => SetField(ref HighEqValue, value);
    }

    public CrossfadeCurve CrossfadeCurve
    {
        get => CrossfadeCurveValue;
        set => SetField(ref CrossfadeCurveValue, value);
    }

    public double HighPassHz
    {
        get => HighPassHzValue;
        set => SetField(ref HighPassHzValue, value <= 0 ? 0 : Math.Clamp(value, Config.MinimumFilterHz, Config.MaximumFilterHz));
    }

    public double LowPassHz
    {
        get => LowPassHzValue;
        set => SetField(ref LowPassHzValue, value <= 0 ? 0 : Math.Clamp(value, Config.MinimumFilterHz, Config.MaximumFilterHz));
    }

    public bool NoiseGate
    {
        get => NoiseGateValue;
        set => SetField(ref NoiseGateValue, value);
    }

    public double NoiseGateThresholdDb
    {
        get => NoiseGateThresholdDbValue;
        set => SetField(ref NoiseGateThresholdDbValue, Math.Clamp(value, -80, -1));
    }

    public bool Compressor
    {
        get => CompressorValue;
        set => SetField(ref CompressorValue, value);
    }

    public double CompressorThresholdDb
    {
        get => CompressorThresholdDbValue;
        set => SetField(ref CompressorThresholdDbValue, Math.Clamp(value, -60, 0));
    }

    public double CompressorRatio
    {
        get => CompressorRatioValue;
        set => SetField(ref CompressorRatioValue, Math.Clamp(value, 1, 20));
    }

    public double CompressorAttackMs
    {
        get => CompressorAttackMsValue;
        set => SetField(ref CompressorAttackMsValue, Math.Clamp(value, 0.01, 2_000));
    }

    public double CompressorReleaseMs
    {
        get => CompressorReleaseMsValue;
        set => SetField(ref CompressorReleaseMsValue, Math.Clamp(value, 1, 9_000));
    }

    public double CompressorMakeupDb
    {
        get => CompressorMakeupDbValue;
        set => SetField(ref CompressorMakeupDbValue, Math.Clamp(value, 0, 24));
    }

    public bool Limiter
    {
        get => LimiterValue;
        set => SetField(ref LimiterValue, value);
    }

    public double LimiterCeilingDb
    {
        get => LimiterCeilingDbValue;
        set => SetField(ref LimiterCeilingDbValue, Math.Clamp(value, -20, 0));
    }

    public double Room
    {
        get => RoomValue;
        set => SetField(ref RoomValue, Math.Clamp(value, 0, 1));
    }

    public FitMode Fit
    {
        get => FitValue;
        set => SetField(ref FitValue, value);
    }

    public double Zoom
    {
        get => ZoomValue;
        set => SetField(ref ZoomValue, Math.Clamp(value, Config.MinimumZoom, Config.MaximumZoom));
    }

    public ObservableCollection<PropertyKeyframe> Animation
    {
        get => AnimationValue;
        set
        {
            if (KeysHooked)
            {
                AnimationValue.CollectionChanged -= ForgetKeys;
                KeysHooked = false;
            }

            AnimationValue = value;
            KeyCache = null;
        }
    }

    private ObservableCollection<PropertyKeyframe> AnimationValue = [];
    private Dictionary<string, PropertyKeyframe[]>? KeyCache;
    private bool KeysHooked;

    private void ForgetKeys(object? Sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs Event) => KeyCache = null;

    public PropertyKeyframe[] KeysFor(string Property)
    {
        if (!KeysHooked)
        {
            AnimationValue.CollectionChanged += ForgetKeys;
            KeysHooked = true;
        }

        Dictionary<string, PropertyKeyframe[]> Cache = KeyCache ??= AnimationValue
            .GroupBy(Key => Key.Property)
            .ToDictionary(Group => Group.Key, Group => Group.OrderBy(Key => Key.Time).ToArray());
        return Cache.TryGetValue(Property, out PropertyKeyframe[]? Keys) ? Keys : [];
    }

    public ObservableCollection<ClipEffect> Effects { get; set; } = [];

    public ObservableCollection<ClipMask> Masks { get; set; } = [];

    public ShapeStyle? Shape { get; set; }

    public BlendMode Blend
    {
        get => BlendValue;
        set => SetField(ref BlendValue, value);
    }

    public MatteMode Matte
    {
        get => MatteValue;
        set => SetField(ref MatteValue, value);
    }

    public double Pan
    {
        get => PanValue;
        set => SetField(ref PanValue, Math.Clamp(value, -1, 1));
    }

    public FadeCurve FadeInCurve
    {
        get => FadeInCurveValue;
        set => SetField(ref FadeInCurveValue, value);
    }

    public FadeCurve FadeOutCurve
    {
        get => FadeOutCurveValue;
        set => SetField(ref FadeOutCurveValue, value);
    }

    public double AnchorX
    {
        get => AnchorXValue;
        set => SetField(ref AnchorXValue, value);
    }

    public double AnchorY
    {
        get => AnchorYValue;
        set => SetField(ref AnchorYValue, value);
    }

    public Guid ParentId
    {
        get => ParentIdValue;
        set => SetField(ref ParentIdValue, value);
    }

    public bool CurvedPath
    {
        get => CurvedPathValue;
        set => SetField(ref CurvedPathValue, value);
    }

    public bool MotionBlur
    {
        get => MotionBlurValue;
        set => SetField(ref MotionBlurValue, value);
    }

    public double Shutter
    {
        get => ShutterValue;
        set => SetField(ref ShutterValue, Math.Clamp(value, 1, 720));
    }

    public Dictionary<string, string> Expressions { get; set; } = [];

    [JsonIgnore]
    public bool HasAnchor => AnchorX != 0.5 || AnchorY != 0.5;

    [JsonIgnore]
    public bool HasLook => Effects.Count > 0 || Masks.Count > 0 || Blend != BlendMode.Normal || Matte != MatteMode.None;

    public double Get(string Property)
    {
        if (Scoped(Property) is (string Scope, Guid Id, string Name))
        {
            return Scope == "fx"
                ? Effects.FirstOrDefault(Effect => Effect.Id == Id)?.Value(Name) ?? 0
                : Masks.FirstOrDefault(Mask => Mask.Id == Id) is { } Mask ? MaskValue(Mask, Name) : 0;
        }

        return typeof(TimelineClip).GetProperty(Property)?.GetValue(this) is double Value ? Value : 0;
    }

    public void Set(string Property, double Value)
    {
        if (Scoped(Property) is (string Scope, Guid Id, string Name))
        {
            if (Scope == "fx" && Effects.FirstOrDefault(Effect => Effect.Id == Id) is { } Effect)
            {
                EffectParameter? Parameter = Effect.Definition?.Parameter(Name);
                Effect.Values[Name] = Parameter is null ? Value : Math.Clamp(Value, Parameter.Minimum, Parameter.Maximum);
            }
            else if (Scope == "mask" && Masks.FirstOrDefault(Mask => Mask.Id == Id) is { } Mask)
            {
                switch (Name)
                {
                    case "Feather": Mask.Feather = Math.Clamp(Value, 0, 500); break;
                    case "Expansion": Mask.Expansion = Math.Clamp(Value, -500, 500); break;
                    case "Opacity": Mask.Opacity = Math.Clamp(Value, 0, 1); break;
                }
            }

            OnPropertyChanged(Scope == "fx" ? nameof(Effects) : nameof(Masks));
            return;
        }

        typeof(TimelineClip).GetProperty(Property)?.SetValue(this, Value);
    }

    public static bool IsScoped(string Property) => Property.StartsWith("fx:", StringComparison.Ordinal) || Property.StartsWith("mask:", StringComparison.Ordinal);

    private static (string Scope, Guid Id, string Name)? Scoped(string Property)
    {
        if (!IsScoped(Property))
        {
            return null;
        }

        string[] Parts = Property.Split(':');
        return Parts.Length == 3 && Guid.TryParseExact(Parts[1], "N", out Guid Id) ? (Parts[0], Id, Parts[2]) : null;
    }

    private static double MaskValue(ClipMask Mask, string Name) => Name switch
    {
        "Feather" => Mask.Feather,
        "Expansion" => Mask.Expansion,
        "Opacity" => Mask.Opacity,
        _ => 0
    };

    public void NotifyLook()
    {
        OnPropertyChanged(nameof(Effects));
        OnPropertyChanged(nameof(Masks));
    }

    public double Speed
    {
        get => SpeedValue;
        set
        {
            if (SetField(ref SpeedValue, Math.Clamp(value, Config.MinimumSpeed, Config.MaximumSpeed)))
            {
                OnTimingChanged();
                OnPropertyChanged(nameof(Badge));
            }
        }
    }

    public bool Reverse
    {
        get => ReverseValue;
        set
        {
            if (SetField(ref ReverseValue, value))
            {
                OnPropertyChanged(nameof(Badge));
            }
        }
    }

    public double HoldSeconds
    {
        get => HoldSecondsValue;
        set
        {
            if (SetField(ref HoldSecondsValue, Math.Max(0, value)))
            {
                OnTimingChanged();
                OnPropertyChanged(nameof(Badge));
            }
        }
    }

    public bool FrameBlend
    {
        get => FrameBlendValue;
        set => SetField(ref FrameBlendValue, value);
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OpticalFlow
    {
        get => OpticalFlowValue;
        set => SetField(ref OpticalFlowValue, value);
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Angle
    {
        get => AngleValue;
        set => SetField(ref AngleValue, Math.Max(0, value));
    }

    public int AudioAngle
    {
        get => AudioAngleValue;
        set => SetField(ref AudioAngleValue, Math.Max(-1, value));
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double VoiceIsolation
    {
        get => VoiceIsolationValue;
        set => SetField(ref VoiceIsolationValue, Math.Clamp(value, 0, 1));
    }

    public string VoiceModel
    {
        get => VoiceModelValue;
        set => SetField(ref VoiceModelValue, value);
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DialogueLeveler
    {
        get => DialogueLevelerValue;
        set => SetField(ref DialogueLevelerValue, value);
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Original { get; set; }

    public bool PreservePitch
    {
        get => PreservePitchValue;
        set => SetField(ref PreservePitchValue, value);
    }

    public double Opacity
    {
        get => OpacityValue;
        set => SetField(ref OpacityValue, Math.Clamp(value, 0, 1));
    }

    public double Rotation
    {
        get => RotationValue;
        set => SetField(ref RotationValue, value);
    }

    public double OffsetX
    {
        get => OffsetXValue;
        set => SetField(ref OffsetXValue, value);
    }

    public double OffsetY
    {
        get => OffsetYValue;
        set => SetField(ref OffsetYValue, value);
    }

    [JsonIgnore]
    public bool IsFrozen => HoldSeconds > 0;

    [JsonIgnore]
    public string Badge => IsFrozen ? "freeze"
        : string.Join(" ", new[] { Speed != 1 ? $"{Speed * 100:0.#}%" : "", Reverse ? "reversed" : "", Animation.Any(Key => Key.Property == "Speed") ? "ramp" : "", Effects.Count > 0 ? "fx" : "", Masks.Count > 0 ? "mask" : "" }.Where(Part => Part.Length > 0));

    [JsonIgnore]
    public bool IsRetimed => Speed != 1 || Reverse || IsFrozen || KeysFor("Speed").Length > 0 || KeysFor("Time").Length > 0;

    public double SourceTimeAt(double Local)
    {
        if (IsFrozen)
        {
            return InPoint;
        }

        PropertyKeyframe[] Remap = KeysFor("Time");
        if (Remap.Length > 0)
        {
            return Math.Clamp(Curves.Interpolate(Remap, Local), InPoint, OutPoint);
        }

        double Progress = KeysFor("Speed").Length > 0 ? SpeedProfile(Local) : Local * Speed;
        return Reverse ? OutPoint - Progress : InPoint + Progress;
    }

    public void TrimHead(double TimelineSeconds)
    {
        if (SourceLimit == double.MaxValue || IsFrozen)
        {
            if (IsFrozen)
            {
                HoldSeconds -= TimelineSeconds;
            }
            else
            {
                OutPoint -= TimelineSeconds;
            }

            return;
        }

        double Source = TimelineSeconds * Speed;
        if (Reverse)
        {
            OutPoint -= Source;
        }
        else
        {
            InPoint += Source;
        }

        ShiftAnimation(-TimelineSeconds);
    }

    public void TrimTail(double TimelineSeconds)
    {
        if (IsFrozen)
        {
            HoldSeconds -= TimelineSeconds;
        }
        else if (SourceLimit == double.MaxValue)
        {
            OutPoint -= TimelineSeconds;
        }
        else if (Reverse)
        {
            InPoint += TimelineSeconds * Speed;
        }
        else
        {
            OutPoint -= TimelineSeconds * Speed;
        }
    }

    public void ShiftAnimation(double TimelineSeconds)
    {
        if (Animation.Count == 0 || TimelineSeconds == 0)
        {
            return;
        }

        List<PropertyKeyframe> Moved = Animation.Select(Key => Key with { Time = Key.Time + TimelineSeconds }).Where(Key => Key.Time >= -0.0001).ToList();
        foreach (string Property in Animation.Where(Key => Key.Time + TimelineSeconds < -0.0001).Select(Key => Key.Property).Distinct())
        {
            if (!Moved.Any(Key => Key.Property == Property && Math.Abs(Key.Time) < 0.0001))
            {
                Moved.Add(new PropertyKeyframe(Property, 0, ValueAt(Property, -TimelineSeconds, 0)));
            }
        }

        Animation = new ObservableCollection<PropertyKeyframe>(Moved);
        OnPropertyChanged(nameof(Animation));
    }

    public double ClampShift(IReadOnlyDictionary<PropertyKeyframe, PropertyKeyframe> Moving, double Seconds, double Gap, double Latest = double.PositiveInfinity)
    {
        double Earliest = double.NegativeInfinity;
        double Highest = double.PositiveInfinity;
        HashSet<PropertyKeyframe> Current = [.. Moving.Values];
        foreach ((PropertyKeyframe Original, PropertyKeyframe Now) in Moving)
        {
            PropertyKeyframe[] Ordered = KeysFor(Original.Property);
            int Index = Array.IndexOf(Ordered, Now);
            if (Index < 0)
            {
                continue;
            }

            PropertyKeyframe? Before = Ordered.Take(Index).LastOrDefault(Key => !Current.Contains(Key));
            PropertyKeyframe? After = Ordered.Skip(Index + 1).FirstOrDefault(Key => !Current.Contains(Key));
            Earliest = Math.Max(Earliest, (Before is null ? 0 : Before.Time + Gap) - Original.Time);
            Highest = Math.Min(Highest, (After is null ? Latest : After.Time - Gap) - Original.Time);
        }

        return Earliest > Highest ? 0 : Math.Clamp(Seconds, Earliest, Highest);
    }

    public double ValueAt(string Property, double Local, double Fallback)
    {
        double Value = Fallback;
        if (AnimationValue.Count > 0 && KeysFor(Property) is { Length: > 0 } Keys)
        {
            Value = Curves.Interpolate(Keys, Local);
        }

        return Expressions.Count > 0 && Expressions.TryGetValue(Property, out string? Code) ? Formula.Evaluate(Code, this, Property, Local, Value) : Value;
    }

    public (double X, double Y) OffsetAt(double Local)
    {
        if (!CurvedPath)
        {
            return (ValueAt("OffsetX", Local, OffsetX), ValueAt("OffsetY", Local, OffsetY));
        }

        List<PropertyKeyframe> Keys = Animation.Where(Key => Key.Property is "OffsetX" or "OffsetY").OrderBy(Key => Key.Time).ToList();
        List<double> Times = Keys.Select(Key => Key.Time).Distinct().ToList();
        if (Times.Count < 3)
        {
            return (ValueAt("OffsetX", Local, OffsetX), ValueAt("OffsetY", Local, OffsetY));
        }

        List<(double X, double Y)> Points = Times.Select(Time => (ValueAt("OffsetX", Time, OffsetX), ValueAt("OffsetY", Time, OffsetY))).ToList();
        if (Local <= Times[0])
        {
            return Points[0];
        }

        if (Local >= Times[^1])
        {
            return Points[^1];
        }

        int Segment = Times.FindLastIndex(Time => Time <= Local);
        PropertyKeyframe? Shaping = Keys.FirstOrDefault(Key => Math.Abs(Key.Time - Times[Segment]) < 1e-9);
        double Progress = Curves.Shape(Shaping?.Easing ?? KeyEasing.Smooth, (Local - Times[Segment]) / Math.Max(1e-9, Times[Segment + 1] - Times[Segment]));
        if (Shaping?.Easing == KeyEasing.Bezier)
        {
            Progress = (Local - Times[Segment]) / Math.Max(1e-9, Times[Segment + 1] - Times[Segment]);
        }

        (double X, double Y) Before = Points[Math.Max(0, Segment - 1)];
        (double X, double Y) From = Points[Segment];
        (double X, double Y) To = Points[Segment + 1];
        (double X, double Y) After = Points[Math.Min(Points.Count - 1, Segment + 2)];
        return (CatmullRom(Before.X, From.X, To.X, After.X, Progress), CatmullRom(Before.Y, From.Y, To.Y, After.Y, Progress));
    }

    private static double CatmullRom(double A, double B, double C, double D, double T) =>
        0.5 * (2 * B + (C - A) * T + (2 * A - 5 * B + 4 * C - D) * T * T + (3 * B - A - 3 * C + D) * T * T * T);

    private double SpeedProfile(double Local)
    {
        PropertyKeyframe[] Keys = KeysFor("Speed");
        double Total = Curves.Integral(Keys, Duration);
        double Span = OutPoint - InPoint;
        return Total <= 0 ? 0 : Curves.Integral(Keys, Math.Clamp(Local, 0, Duration)) * Span / Total;
    }

    public double FocalX
    {
        get => FocalXValue;
        set => SetField(ref FocalXValue, Math.Clamp(value, 0, 1));
    }

    public double FocalY
    {
        get => FocalYValue;
        set => SetField(ref FocalYValue, Math.Clamp(value, 0, 1));
    }

    public string Text
    {
        get => TextValue;
        set
        {
            if (SetField(ref TextValue, value) && Kind == MediaKind.Text)
            {
                Name = value.ReplaceLineEndings(" ");
            }
        }
    }

    public string FontFamily
    {
        get => FontFamilyValue;
        set
        {
            if (value == "Segoe UI Bold")
            {
                value = "Segoe UI";
                TextBold = true;
            }

            SetField(ref FontFamilyValue, value);
        }
    }

    public double FontSize
    {
        get => FontSizeValue;
        set => SetField(ref FontSizeValue, Math.Clamp(value, Config.MinimumTextSize, Config.MaximumTextSize));
    }

    public string TextColor
    {
        get => TextColorValue;
        set => SetField(ref TextColorValue, value);
    }

    public bool TextBold
    {
        get => TextBoldValue;
        set => SetField(ref TextBoldValue, value);
    }

    public bool TextItalic
    {
        get => TextItalicValue;
        set => SetField(ref TextItalicValue, value);
    }

    public TextAlignmentMode TextAlignment
    {
        get => TextAlignmentValue;
        set => SetField(ref TextAlignmentValue, value);
    }

    public double TextOpacity
    {
        get => TextOpacityValue;
        set => SetField(ref TextOpacityValue, Math.Clamp(value, 0, 1));
    }

    public bool TextBackground
    {
        get => TextBackgroundValue;
        set => SetField(ref TextBackgroundValue, value);
    }

    public string TextBackgroundColor
    {
        get => TextBackgroundColorValue;
        set => SetField(ref TextBackgroundColorValue, value);
    }

    public double TextBackgroundOpacity
    {
        get => TextBackgroundOpacityValue;
        set => SetField(ref TextBackgroundOpacityValue, Math.Clamp(value, 0, 1));
    }

    public double TextPadding
    {
        get => TextPaddingValue;
        set => SetField(ref TextPaddingValue, Math.Clamp(value, 0, Config.MaximumTextPadding));
    }

    public double TextOutline
    {
        get => TextOutlineValue;
        set => SetField(ref TextOutlineValue, Math.Clamp(value, 0, Config.MaximumTextOutline));
    }

    public double PositionX
    {
        get => PositionXValue;
        set => SetField(ref PositionXValue, Math.Clamp(value, 0, 1));
    }

    public double PositionY
    {
        get => PositionYValue;
        set => SetField(ref PositionYValue, Math.Clamp(value, 0, 1));
    }

    public bool Outline
    {
        get => OutlineValue;
        set => SetField(ref OutlineValue, value);
    }

    public double TextTracking
    {
        get => TextTrackingValue;
        set => SetField(ref TextTrackingValue, Math.Clamp(value, -40, 200));
    }

    public double TextLineSpacing
    {
        get => TextLineSpacingValue;
        set => SetField(ref TextLineSpacingValue, Math.Clamp(value, 0.5, 3));
    }

    public bool TextKerning
    {
        get => TextKerningValue;
        set => SetField(ref TextKerningValue, value);
    }

    public bool TextGradient
    {
        get => TextGradientValue;
        set => SetField(ref TextGradientValue, value);
    }

    public string TextColor2
    {
        get => TextColor2Value;
        set => SetField(ref TextColor2Value, value);
    }

    public double TextGradientAngle
    {
        get => TextGradientAngleValue;
        set => SetField(ref TextGradientAngleValue, value);
    }

    public string TextOutlineColor
    {
        get => TextOutlineColorValue;
        set => SetField(ref TextOutlineColorValue, value);
    }

    public double TextStroke2
    {
        get => TextStroke2Value;
        set => SetField(ref TextStroke2Value, Math.Clamp(value, 0, Config.MaximumTextOutline));
    }

    public string TextStroke2Color
    {
        get => TextStroke2ColorValue;
        set => SetField(ref TextStroke2ColorValue, value);
    }

    public bool TextShadow
    {
        get => TextShadowValue;
        set => SetField(ref TextShadowValue, value);
    }

    public string TextShadowColor
    {
        get => TextShadowColorValue;
        set => SetField(ref TextShadowColorValue, value);
    }

    public double TextShadowOpacity
    {
        get => TextShadowOpacityValue;
        set => SetField(ref TextShadowOpacityValue, Math.Clamp(value, 0, 1));
    }

    public double TextShadowBlur
    {
        get => TextShadowBlurValue;
        set => SetField(ref TextShadowBlurValue, Math.Clamp(value, 0, 60));
    }

    public double TextShadowDistance
    {
        get => TextShadowDistanceValue;
        set => SetField(ref TextShadowDistanceValue, Math.Clamp(value, 0, 60));
    }

    public double TextShadowAngle
    {
        get => TextShadowAngleValue;
        set => SetField(ref TextShadowAngleValue, value);
    }

    public TextReveal TextReveal
    {
        get => TextRevealValue;
        set => SetField(ref TextRevealValue, value);
    }

    public TextReveal TextExit
    {
        get => TextExitValue;
        set => SetField(ref TextExitValue, value);
    }

    [JsonIgnore]
    public bool HasTextMotion => TextReveal != TextReveal.None || TextExit != TextReveal.None;

    public TextUnit TextRevealUnit
    {
        get => TextRevealUnitValue;
        set => SetField(ref TextRevealUnitValue, value);
    }

    public double TextRevealSeconds
    {
        get => TextRevealSecondsValue;
        set => SetField(ref TextRevealSecondsValue, Math.Clamp(value, 0.05, 30));
    }

    [JsonIgnore]
    public MediaAsset? Asset { get; set; }

    [JsonIgnore]
    public bool IsSelected
    {
        get => IsSelectedValue;
        set => SetField(ref IsSelectedValue, value);
    }

    [JsonIgnore]
    public double Duration => IsFrozen ? HoldSeconds : (OutPoint - InPoint) / Speed;

    [JsonIgnore]
    public double End => Start + Duration;

    [JsonIgnore]
    public bool IsLinked => LinkId != Guid.Empty;

    [JsonIgnore]
    public bool IsVisual => Kind is MediaKind.Video or MediaKind.Image or MediaKind.Sequence or MediaKind.Adjustment or MediaKind.Shape or MediaKind.Null;

    public Guid SequenceId { get; set; }

    [JsonIgnore]
    public double SourceLimit => Kind is MediaKind.Image or MediaKind.Text or MediaKind.Shape or MediaKind.Null ? double.MaxValue : Asset?.Duration ?? OutPoint;

    public double FadeLevelAt(double LocalSeconds, double MinimumFadeInSeconds = 0)
    {
        double FadeIn = Math.Max(FadeInSeconds, MinimumFadeInSeconds);
        double InLevel = FadeIn > 0 ? LocalSeconds / FadeIn : 1;
        double OutLevel = FadeOutSeconds > 0 ? (Duration - LocalSeconds) / FadeOutSeconds : 1;
        return Math.Clamp(Math.Min(InLevel, OutLevel), 0, 1);
    }

    public TimelineClip Clone()
    {
        TimelineClip Copy = (TimelineClip)MemberwiseClone();
        Copy.Id = Guid.NewGuid();
        Copy.Keyframes = new ObservableCollection<FocalKeyframe>(Keyframes);
        Copy.Animation = new ObservableCollection<PropertyKeyframe>(Animation);
        Copy.Effects = new ObservableCollection<ClipEffect>(Effects.Select(Effect => Effect.Copy()));
        Copy.Masks = new ObservableCollection<ClipMask>(Masks.Select(Mask => Mask.Copy()));
        Copy.Shape = Shape?.Copy();
        Copy.Expressions = new Dictionary<string, string>(Expressions);
        Copy.ClearHandlers();
        return Copy;
    }

    private void OnTimingChanged()
    {
        double MaximumFade = Math.Max(0, Duration);
        FadeInSeconds = Math.Min(FadeInSeconds, MaximumFade);
        FadeOutSeconds = Math.Min(FadeOutSeconds, MaximumFade);
        CrossfadeSeconds = Math.Min(CrossfadeSeconds, MaximumFade);
        TransitionSeconds = Math.Min(TransitionSeconds, Math.Max(Config.MinimumTransitionSeconds, MaximumFade));
        OnPropertyChanged(nameof(Duration));
        OnPropertyChanged(nameof(End));
    }
}

public readonly record struct CrossfadeSpan(double Start, double Duration, CrossfadeCurve Curve);

public static class AudioCrossfade
{
    public static double LevelAt(ProjectState Project, Track Owner, TimelineClip Clip, double Time, bool AnySolo)
    {
        double Level = 1;
        double FadeIn = FadeInDuration(Project, Owner, Clip, AnySolo);
        if (FadeIn > 0 && Time < Clip.Start + FadeIn)
        {
            double Progress = Math.Clamp((Time - Clip.Start) / FadeIn, 0, 1);
            Level *= FadeInLevel(Clip.CrossfadeCurve, Progress);
        }

        if (FadeOut(Project, Owner, Clip, AnySolo) is { } Out && Time >= Out.Start)
        {
            double Progress = Math.Clamp((Time - Out.Start) / Out.Duration, 0, 1);
            Level *= FadeOutLevel(Out.Curve, Progress);
        }

        return Level;
    }

    public static double FadeInDuration(ProjectState Project, Track Owner, TimelineClip Clip, bool AnySolo)
    {
        if (Clip.CrossfadeSeconds <= 0)
        {
            return 0;
        }

        double Duration = 0;
        foreach (Track Track in Project.Tracks)
        {
            if (Track == Owner || Track.Kind != TrackKind.Audio || Track.GainWith(AnySolo) <= 0)
            {
                continue;
            }

            foreach (TimelineClip Other in Track.Clips)
            {
                if (Other.Start >= Clip.Start || Other.End <= Clip.Start)
                {
                    continue;
                }

                double Overlap = Math.Min(Clip.End, Other.End) - Clip.Start;
                Duration = Math.Max(Duration, Math.Min(Clip.CrossfadeSeconds, Overlap));
            }
        }

        return Math.Max(0, Duration);
    }

    public static CrossfadeSpan? FadeOut(ProjectState Project, Track Owner, TimelineClip Clip, bool AnySolo)
    {
        CrossfadeSpan? Result = null;
        foreach (Track Track in Project.Tracks)
        {
            if (Track == Owner || Track.Kind != TrackKind.Audio || Track.GainWith(AnySolo) <= 0)
            {
                continue;
            }

            foreach (TimelineClip Incoming in Track.Clips)
            {
                if (Incoming.CrossfadeSeconds <= 0 || Incoming.Start <= Clip.Start || Incoming.Start >= Clip.End)
                {
                    continue;
                }

                double Duration = Math.Min(Incoming.CrossfadeSeconds, Math.Min(Clip.End, Incoming.End) - Incoming.Start);
                if (Duration > 0 && (Result is null || Incoming.Start < Result.Value.Start))
                {
                    Result = new CrossfadeSpan(Incoming.Start, Duration, Incoming.CrossfadeCurve);
                }
            }
        }

        return Result;
    }

    private static double FadeInLevel(CrossfadeCurve Curve, double Progress) => Curve switch
    {
        CrossfadeCurve.Linear => Progress,
        CrossfadeCurve.Exponential => Math.Pow(10, -5 * (1 - Progress)),
        _ => Math.Sin(Progress * Math.PI / 2)
    };

    private static double FadeOutLevel(CrossfadeCurve Curve, double Progress) => Curve switch
    {
        CrossfadeCurve.Linear => 1 - Progress,
        CrossfadeCurve.Exponential => Math.Pow(10, -5 * Progress),
        _ => Math.Cos(Progress * Math.PI / 2)
    };
}

public sealed record FocalKeyframe(double Time, double X, double Y);

public enum KeyEasing
{
    Smooth,
    Linear,
    Hold,
    Bezier,
    EaseIn,
    EaseOut,
    Overshoot,
    Elastic,
    Bounce
}

public sealed record PropertyKeyframe(string Property, double Time, double Value, KeyEasing Easing = KeyEasing.Smooth, double OutTime = 0, double OutValue = 0, double InTime = 0, double InValue = 0);

public static class Curves
{
    public static double Interpolate(IReadOnlyList<PropertyKeyframe> Keys, double Time)
    {
        if (Time <= Keys[0].Time)
        {
            return Keys[0].Value;
        }

        for (int Index = 1; Index < Keys.Count; Index++)
        {
            if (Time < Keys[Index].Time)
            {
                PropertyKeyframe From = Keys[Index - 1];
                if (From.Easing == KeyEasing.Bezier)
                {
                    return Bezier(From, Keys[Index], Time);
                }

                double Progress = (Time - From.Time) / Math.Max(1e-9, Keys[Index].Time - From.Time);
                return From.Value + (Keys[Index].Value - From.Value) * Shape(From.Easing, Progress);
            }
        }

        return Keys[^1].Value;
    }

    public static (double Time, double Value) OutHandle(PropertyKeyframe From, PropertyKeyframe To)
    {
        double Span = Math.Max(1e-9, To.Time - From.Time);
        return (Math.Clamp(From.OutTime > 0 ? From.OutTime : Span / 3, 0, Span), From.OutValue);
    }

    public static (double Time, double Value) InHandle(PropertyKeyframe From, PropertyKeyframe To)
    {
        double Span = Math.Max(1e-9, To.Time - From.Time);
        return (Math.Clamp(To.InTime > 0 ? To.InTime : Span / 3, 0, Span), To.InValue);
    }

    public static double Bezier(PropertyKeyframe From, PropertyKeyframe To, double Time)
    {
        double Span = Math.Max(1e-9, To.Time - From.Time);
        (double OutTime, double OutValue) = OutHandle(From, To);
        (double InTime, double InValue) = InHandle(From, To);
        double X1 = OutTime / Span;
        double X2 = 1 - InTime / Span;
        double Y0 = From.Value;
        double Y1 = From.Value + OutValue;
        double Y2 = To.Value + InValue;
        double Y3 = To.Value;
        double Target = Math.Clamp((Time - From.Time) / Span, 0, 1);
        double Low = 0;
        double High = 1;
        double Step = Target;
        for (int Round = 0; Round < 32; Round++)
        {
            double X = Cubic(0, X1, X2, 1, Step);
            if (Math.Abs(X - Target) < 1e-7)
            {
                break;
            }

            if (X < Target)
            {
                Low = Step;
            }
            else
            {
                High = Step;
            }

            Step = (Low + High) / 2;
        }

        return Cubic(Y0, Y1, Y2, Y3, Step);
    }

    private static double Cubic(double A, double B, double C, double D, double T)
    {
        double U = 1 - T;
        return U * U * U * A + 3 * U * U * T * B + 3 * U * T * T * C + T * T * T * D;
    }

    public static double Integral(IReadOnlyList<PropertyKeyframe> Keys, double Time)
    {
        if (Keys.Count == 0 || Time <= 0)
        {
            return 0;
        }

        if (Keys.Any(Key => Key.Easing is not (KeyEasing.Smooth or KeyEasing.Linear or KeyEasing.Hold)))
        {
            int Steps = Math.Max(64, (int)(Time * 240));
            double Width = Time / Steps;
            double Area = 0;
            for (int Step = 0; Step < Steps; Step++)
            {
                double Left = Step * Width;
                Area += Width / 6 * (Interpolate(Keys, Left) + 4 * Interpolate(Keys, Left + Width / 2) + Interpolate(Keys, Left + Width));
            }

            return Area;
        }

        double Total = 0;
        double Cursor = 0;
        double Lead = Math.Min(Time, Keys[0].Time);
        if (Lead > 0)
        {
            Total += Keys[0].Value * Lead;
            Cursor = Lead;
        }

        for (int Index = 1; Index < Keys.Count && Cursor < Time; Index++)
        {
            PropertyKeyframe From = Keys[Index - 1];
            PropertyKeyframe To = Keys[Index];
            double Length = To.Time - From.Time;
            if (Length <= 0 || To.Time <= Cursor)
            {
                continue;
            }

            double Reach = Math.Clamp((Math.Min(Time, To.Time) - From.Time) / Length, 0, 1);
            double Area = From.Easing switch
            {
                KeyEasing.Hold => 0,
                KeyEasing.Linear => Reach * Reach / 2,
                _ => Reach * Reach * Reach - Reach * Reach * Reach * Reach / 2
            };
            Total += Length * (From.Value * Reach + (To.Value - From.Value) * Area);
            Cursor = From.Time + Reach * Length;
        }

        if (Cursor < Time)
        {
            Total += Keys[^1].Value * (Time - Cursor);
        }

        return Total;
    }

    public static double Shape(KeyEasing Easing, double Progress) => Easing switch
    {
        KeyEasing.Hold => 0,
        KeyEasing.Linear => Progress,
        KeyEasing.EaseIn => Progress * Progress * Progress,
        KeyEasing.EaseOut => 1 - Math.Pow(1 - Progress, 3),
        KeyEasing.Overshoot => 1 + 2.70158 * Math.Pow(Progress - 1, 3) + 1.70158 * Math.Pow(Progress - 1, 2),
        KeyEasing.Elastic => Progress <= 0 ? 0 : Progress >= 1 ? 1 : Math.Pow(2, -10 * Progress) * Math.Sin((Progress * 10 - 0.75) * (2 * Math.PI / 3)) + 1,
        KeyEasing.Bounce => Bounced(Progress),
        _ => Progress * Progress * (3 - 2 * Progress)
    };

    private static double Bounced(double Progress)
    {
        const double Spring = 7.5625;
        if (Progress < 1 / 2.75)
        {
            return Spring * Progress * Progress;
        }

        if (Progress < 2 / 2.75)
        {
            Progress -= 1.5 / 2.75;
            return Spring * Progress * Progress + 0.75;
        }

        if (Progress < 2.5 / 2.75)
        {
            Progress -= 2.25 / 2.75;
            return Spring * Progress * Progress + 0.9375;
        }

        Progress -= 2.625 / 2.75;
        return Spring * Progress * Progress + 0.984375;
    }
}

public static class Reframe
{
    public static Rect Layout(double SourceWidth, double SourceHeight, double CanvasWidth, double CanvasHeight, FitMode Mode, double Zoom, double FocalX, double FocalY)
    {
        if (SourceWidth <= 0 || SourceHeight <= 0)
        {
            (SourceWidth, SourceHeight) = (CanvasWidth, CanvasHeight);
        }

        double WidthRatio = CanvasWidth / SourceWidth;
        double HeightRatio = CanvasHeight / SourceHeight;
        double Scale = (Mode == FitMode.Fill ? Math.Max(WidthRatio, HeightRatio) : Math.Min(WidthRatio, HeightRatio)) * Zoom;
        double Width = Math.Round(SourceWidth * Scale / 2) * 2;
        double Height = Math.Round(SourceHeight * Scale / 2) * 2;
        return new Rect(Place(CanvasWidth, Width, FocalX), Place(CanvasHeight, Height, FocalY), Width, Height);
    }

    public static Rect Layout(TimelineClip Clip, double CanvasWidth, double CanvasHeight, double SourceTime)
    {
        (double X, double Y) = FocalAt(Clip, SourceTime);
        return Layout(Clip.Asset?.Width ?? 0, Clip.Asset?.Height ?? 0, CanvasWidth, CanvasHeight, Clip.Fit, Clip.Zoom, X, Y);
    }

    public static Rect Backdrop(TimelineClip Clip, double CanvasWidth, double CanvasHeight)
    {
        return Layout(Clip.Asset?.Width ?? 0, Clip.Asset?.Height ?? 0, CanvasWidth, CanvasHeight, FitMode.Fill, 1, 0.5, 0.5);
    }

    public static double Place(double Canvas, double Size, double Focal)
    {
        return Size <= Canvas ? Math.Round((Canvas - Size) / 2) : Math.Round(Math.Clamp(Canvas / 2 - Focal * Size, Canvas - Size, 0));
    }

    public static (double X, double Y) FocalAt(TimelineClip Clip, double SourceTime)
    {
        IReadOnlyList<FocalKeyframe> Keys = Clip.Keyframes;
        if (Keys.Count == 0)
        {
            return (Clip.FocalX, Clip.FocalY);
        }

        if (SourceTime <= Keys[0].Time)
        {
            return (Keys[0].X, Keys[0].Y);
        }

        for (int Index = 1; Index < Keys.Count; Index++)
        {
            if (SourceTime < Keys[Index].Time)
            {
                FocalKeyframe From = Keys[Index - 1];
                FocalKeyframe To = Keys[Index];
                double Progress = Ease((SourceTime - From.Time) / (To.Time - From.Time));
                return (From.X + (To.X - From.X) * Progress, From.Y + (To.Y - From.Y) * Progress);
            }
        }

        return (Keys[^1].X, Keys[^1].Y);
    }

    public static double Ease(double Progress) => Progress * Progress * (3 - 2 * Progress);
}

public static class Timecode
{
    public static string Format(double Seconds, double FramesPerSecond)
    {
        Seconds = Math.Max(0, Seconds);
        int Fps = Math.Max(1, (int)Math.Round(FramesPerSecond));
        long TotalFrames = (long)Math.Floor(Seconds * Fps + 1e-6);
        long Frames = TotalFrames % Fps;
        long Whole = TotalFrames / Fps;
        return $"{Whole / 3600:00}:{Whole / 60 % 60:00}:{Whole % 60:00}:{Frames:00}";
    }

    public static string Short(double Seconds)
    {
        TimeSpan Span = TimeSpan.FromSeconds(Math.Max(0, Seconds));
        return Span.TotalHours >= 1 ? Span.ToString(@"h\:mm\:ss") : Span.ToString(@"m\:ss");
    }
}

public static class TimelineEpoch
{
    private static int ValueField;

    public static int Value => Volatile.Read(ref ValueField);

    public static void Bump() => Interlocked.Increment(ref ValueField);
}

public sealed record TrackOrder(int Epoch, TimelineClip[] Clips, double[] Reach, double Tail)
{
    public int FirstActive(double Time)
    {
        int Low = 0;
        int High = Clips.Length;
        while (Low < High)
        {
            int Middle = (Low + High) / 2;
            if (Reach[Middle] + Tail < Time)
            {
                Low = Middle + 1;
            }
            else
            {
                High = Middle;
            }
        }

        return Math.Max(0, Low - 1);
    }
}

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetField<T>(ref T Field, T Value, [CallerMemberName] string? PropertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(Field, Value))
        {
            return false;
        }

        Field = Value;
        OnPropertyChanged(PropertyName);
        return true;
    }

    protected virtual void OnPropertyChanged([CallerMemberName] string? PropertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(PropertyName));
    }

    protected void ClearHandlers()
    {
        PropertyChanged = null;
    }
}

public enum MediaKind
{
    Video,
    Audio,
    Image,
    Text,
    Sequence,
    Adjustment,
    Shape,
    Null
}

public enum TrackKind
{
    Video,
    Audio
}

public enum TransitionKind
{
    None,
    Fade,
    Dissolve,
    SlideLeft,
    SlideRight,
    WipeLeft,
    WipeRight,
    WipeUp,
    WipeDown,
    Iris,
    ClockWipe,
    PushLeft,
    PushRight,
    PushUp,
    PushDown,
    ZoomIn,
    WhipLeft,
    WhipRight,
    BlurDissolve,
    Glitch,
    DipToBlack,
    DipToWhite
}

public enum CrossfadeCurve
{
    EqualPower,
    Linear,
    Exponential
}

public enum FadeCurve
{
    Linear,
    EqualPower,
    Exponential,
    SCurve
}

public static class Fades
{
    public static double Rise(FadeCurve Curve, double Progress)
    {
        Progress = Math.Clamp(Progress, 0, 1);
        return Curve switch
        {
            FadeCurve.EqualPower => Math.Sin(Progress * Math.PI / 2),
            FadeCurve.Exponential => Progress <= 0 ? 0 : Math.Pow(10, -3 * (1 - Progress)) * Progress,
            FadeCurve.SCurve => Progress * Progress * (3 - 2 * Progress),
            _ => Progress
        };
    }

    public static double Rise(CrossfadeCurve Curve, double Progress) => Curve switch
    {
        CrossfadeCurve.Linear => Math.Clamp(Progress, 0, 1),
        CrossfadeCurve.Exponential => Math.Pow(10, -5 * (1 - Math.Clamp(Progress, 0, 1))),
        _ => Math.Sin(Math.Clamp(Progress, 0, 1) * Math.PI / 2)
    };

    public static double Fall(CrossfadeCurve Curve, double Progress) => Curve switch
    {
        CrossfadeCurve.Linear => 1 - Math.Clamp(Progress, 0, 1),
        CrossfadeCurve.Exponential => Math.Pow(10, -5 * Math.Clamp(Progress, 0, 1)),
        _ => Math.Cos(Math.Clamp(Progress, 0, 1) * Math.PI / 2)
    };
}

public sealed class AudioBus : ObservableObject
{
    private string NameValue = "Bus";
    private double VolumeDbValue;
    private bool MuteValue;
    private double MeterValue;

    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name
    {
        get => NameValue;
        set => SetField(ref NameValue, value);
    }

    public double VolumeDb
    {
        get => VolumeDbValue;
        set
        {
            if (SetField(ref VolumeDbValue, value))
            {
                OnPropertyChanged(nameof(VolumeLabel));
            }
        }
    }

    public bool Mute
    {
        get => MuteValue;
        set => SetField(ref MuteValue, value);
    }

    public ObservableCollection<ClipEffect> Effects { get; set; } = [];

    [JsonIgnore]
    public double Meter
    {
        get => MeterValue;
        set => SetField(ref MeterValue, value);
    }

    [JsonIgnore]
    public string VolumeLabel => Track.FormatDecibels(VolumeDb);
}

public sealed class TrackSend : ObservableObject
{
    private double LevelDbValue = -6;
    private bool PreFaderValue;

    public Guid BusId { get; set; }

    public double LevelDb
    {
        get => LevelDbValue;
        set => SetField(ref LevelDbValue, value);
    }

    public bool PreFader
    {
        get => PreFaderValue;
        set => SetField(ref PreFaderValue, value);
    }
}

public enum FitMode
{
    Fit,
    Fill,
    Blur
}

public enum TextReveal
{
    None,
    Typewriter,
    Pop,
    Rise,
    Fade,
    Drop,
    Slide,
    Bounce,
    Stamp,
    Flicker,
    Wave
}

public enum TextUnit
{
    Character,
    Word,
    Line
}

public static class TextMotion
{
    public static readonly (double Scale, double Rise, double Shift, double Alpha) Still = (1, 0, 0, 1);

    public static (double Scale, double Rise, double Shift, double Alpha) Piece(TimelineClip Clip, int Index, int Count, double Local)
    {
        (double Scale, double Rise, double Shift, double Alpha) In = One(Clip.TextReveal, Index, Count, Local, Clip.TextRevealSeconds);
        if (Clip.TextExit == TextReveal.None || Count == 0)
        {
            return In;
        }

        double Stagger = Clip.TextRevealSeconds / Count;
        (double Scale, double Rise, double Shift, double Alpha) Out = One(Clip.TextExit, Count - 1 - Index, Count, Clip.Duration - Local - Stagger, Clip.TextRevealSeconds);
        return (In.Scale * Out.Scale, In.Rise + Out.Rise, In.Shift + Out.Shift, In.Alpha * Out.Alpha);
    }

    public static (double Scale, double Rise, double Shift, double Alpha) One(TextReveal Reveal, int Index, int Count, double Local, double Seconds)
    {
        if (Reveal == TextReveal.None || Count == 0)
        {
            return Still;
        }

        if (Reveal == TextReveal.Wave)
        {
            return (1, Math.Sin(Local * Math.Tau / Math.Max(0.2, Seconds) - Index * 0.6) * 0.12, 0, 1);
        }

        double Stagger = Seconds / Count;
        double Span = Reveal switch
        {
            TextReveal.Typewriter => 1e-6,
            TextReveal.Flicker => Math.Max(0.3, Stagger * 4),
            _ => Math.Max(0.12, Stagger * 3)
        };
        double Progress = Math.Clamp((Local - Index * Stagger) / Span, 0, 1);
        double Smooth = Progress * Progress * (3 - 2 * Progress);
        return Reveal switch
        {
            TextReveal.Typewriter => (1, 0, 0, Local >= Index * Stagger ? 1 : 0),
            TextReveal.Pop => (Overshoot(Progress), 0, 0, Math.Min(1, Progress * 3)),
            TextReveal.Rise => (1, (1 - Smooth) * 0.6, 0, Smooth),
            TextReveal.Drop => (1, -(1 - Smooth) * 0.8, 0, Smooth),
            TextReveal.Slide => (1, 0, -(1 - Smooth) * 1.5, Smooth),
            TextReveal.Bounce => (1, -(1 - Bounced(Progress)) * 1.2, 0, Math.Min(1, Progress * 4)),
            TextReveal.Stamp => (1 + (1 - Smooth) * 1.5, 0, 0, Smooth),
            TextReveal.Flicker => (1, 0, 0, Progress >= 1 || Noise(Index, Local) < Progress ? 1 : 0),
            _ => (1, 0, 0, Smooth)
        };
    }

    private static double Bounced(double Progress) => Progress switch
    {
        < 1 / 2.75 => 7.5625 * Progress * Progress,
        < 2 / 2.75 => 7.5625 * (Progress - 1.5 / 2.75) * (Progress - 1.5 / 2.75) + 0.75,
        < 2.5 / 2.75 => 7.5625 * (Progress - 2.25 / 2.75) * (Progress - 2.25 / 2.75) + 0.9375,
        _ => 7.5625 * (Progress - 2.625 / 2.75) * (Progress - 2.625 / 2.75) + 0.984375
    };

    private static double Noise(int Index, double Local)
    {
        double Seed = Math.Sin(Index * 12.9898 + Math.Floor(Local * 24) * 78.233) * 43758.5453;
        return Seed - Math.Floor(Seed);
    }

    private static double Overshoot(double Progress)
    {
        const double Pull = 1.70158;
        double Shifted = Progress - 1;
        return 1 + (Pull + 1) * Shifted * Shifted * Shifted + Pull * Shifted * Shifted;
    }
}

public enum TextAlignmentMode
{
    Left,
    Center,
    Right
}

public sealed record PlatformPreset(
    string Name,
    string Category,
    int Width,
    int Height,
    double FramesPerSecond,
    int VideoBitrateKbps,
    int AudioBitrateKbps)
{
    public string? FilePath { get; init; }

    public string SizeLabel => $"{Width} × {Height}";
}
