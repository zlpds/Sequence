namespace Sequence.PluginSdk;

public interface ISequencePlugin
{
    string Name { get; }
    Version Version { get; }
    string Author => "";
    string Description => "";
    Version MinimumApiVersion => new(1, 0);
    Version? MaximumApiVersion => null;
    void Initialize(IPluginHost Host);
}

public interface IPluginHost
{
    Version ApiVersion { get; }
    string PluginDataPath { get; }
    void RegisterExporter(IProjectExporter Exporter);
    void RegisterEffect(IEffectDescriptor Effect);
    void RegisterImporter(IMediaImporter Importer);
    void RegisterCommand(IEditorCommand Command);
    void RegisterWorkspace(IWorkspaceDescriptor Workspace);
    void RegisterAudioModel(IAudioModel Model) => throw new NotSupportedException();
    void RegisterMaskModel(IMaskModel Model) => throw new NotSupportedException();
    void WriteLog(string Message);
    IProjectAccess Project { get; }
}

public interface IProjectAccess
{
    ProjectSnapshot Read();
    void Edit(string Description, Action<IProjectEditor> Changes);
    IReadOnlyList<EffectInfo> Effects => [];
    IReadOnlyList<CommandInfo> Commands => [];
    IReadOnlyList<string> RecentProjects => [];
    string RunCommand(string CommandId) => throw new NotSupportedException();
    void Select(IReadOnlyList<string> ClipIds) => throw new NotSupportedException();
    Task<byte[]> PictureAsync(string? AssetId, IReadOnlyList<double> Times, CancellationToken Cancellation) => throw new NotSupportedException();
    Task<IReadOnlyList<Moment>> MomentsAsync(string AssetId, double From, double To, int Count, CancellationToken Cancellation) => throw new NotSupportedException();
    Task<IReadOnlyList<double>> BeatsAsync(string AssetId, double From, double To, CancellationToken Cancellation) => throw new NotSupportedException();
    Task<SoundReport> ListenAsync(double From, double To, int Steps, CancellationToken Cancellation) => throw new NotSupportedException();
    Task<WorkState> WaitAsync(double Seconds, CancellationToken Cancellation) => throw new NotSupportedException();
    Task<IReadOnlyList<SpokenLine>> TranscribeAsync(IReadOnlyList<string> ClipIds, bool AddCaptions, CancellationToken Cancellation) => throw new NotSupportedException();
    Task<IReadOnlyList<AssetSnapshot>> ImportAsync(IReadOnlyList<string> FilePaths) => throw new NotSupportedException();
    Task<string> SaveAsync() => throw new NotSupportedException();
    Task OpenAsync(string FilePath) => throw new NotSupportedException();
    Task<string> CreateAsync(string Name, int Width, int Height, double FramesPerSecond) => throw new NotSupportedException();
    string Export(string? FilePath, string? Preset, bool RangeOnly) => throw new NotSupportedException();
}

public interface IProjectEditor
{
    ProjectSnapshot Current { get; }
    int AddTrack(string Kind);
    string AddClip(ClipRequest Request);
    string AddText(int TrackIndex, double Start, double Duration, string Text);
    void RemoveClip(string ClipId);
    void MoveClip(string ClipId, double Start);
    void TrimClip(string ClipId, double InPoint, double OutPoint);
    void SetClipProperty(string ClipId, string Property, double Value);
    void SetClipText(string ClipId, string Text);
    void AddFocusKeyframe(string ClipId, double SourceTime, double X, double Y);
    string AddMarker(double Time, string Name);
    void RemoveMarker(string MarkerId);
    void SetRange(double? In, double? Out);
    void SetPlayhead(double Seconds);
    void AddKeyframe(string ClipId, string Property, double Time, double Value, string Easing = "Smooth") => throw new NotSupportedException();
    void ClearKeyframes(string ClipId, string Property) => throw new NotSupportedException();
    string AddEffect(string ClipId, string EffectId) => throw new NotSupportedException();
    void SetEffectValue(string ClipId, string EffectInstanceId, string Parameter, double Value) => throw new NotSupportedException();
    void RemoveEffect(string ClipId, string EffectInstanceId) => throw new NotSupportedException();
    void RemoveTrack(int TrackIndex) => throw new NotSupportedException();
    string SplitClip(string ClipId, double Time) => throw new NotSupportedException();
    void SetClipSetting(string ClipId, string Name, string Value) => throw new NotSupportedException();
    void SetTrackSetting(int TrackIndex, string Name, string Value) => throw new NotSupportedException();
    void SetProjectSetting(string Name, string Value) => throw new NotSupportedException();
}

public sealed record ProjectSnapshot(
    string Name,
    int Width,
    int Height,
    double FramesPerSecond,
    double Duration,
    double Playhead,
    double? RangeIn,
    double? RangeOut,
    IReadOnlyList<TrackSnapshot> Tracks,
    IReadOnlyList<MarkerSnapshot> Markers,
    IReadOnlyList<AssetSnapshot> Assets)
{
    public string Status { get; init; } = "";
    public IReadOnlyList<string> SelectedClipIds { get; init; } = [];
}

public sealed record TrackSnapshot(int Index, string Name, string Kind, bool Locked, bool Muted, IReadOnlyList<ClipSnapshot> Clips)
{
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();
}

public sealed record ClipSnapshot(
    string Id,
    string Name,
    string Kind,
    string AssetId,
    string FilePath,
    double Start,
    double InPoint,
    double OutPoint,
    string Text,
    string LinkId,
    IReadOnlyDictionary<string, double> Properties,
    IReadOnlyList<KeyframeSnapshot> FocusKeyframes)
{
    public double Duration { get; init; } = OutPoint - InPoint;
    public double End => Start + Duration;
    public IReadOnlyList<PropertyKeySnapshot> Animation { get; init; } = [];
    public IReadOnlyList<EffectSnapshot> Effects { get; init; } = [];
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();
}

public sealed record KeyframeSnapshot(double SourceTime, double X, double Y);

public sealed record PropertyKeySnapshot(string Property, double Time, double Value, string Easing);

public sealed record EffectSnapshot(string InstanceId, string EffectId, bool Enabled, IReadOnlyDictionary<string, double> Values);

public sealed record MarkerSnapshot(string Id, double Time, string Name);

public sealed record AssetSnapshot(string Id, string Name, string FilePath, string Kind, double Duration, bool HasAudio);

public sealed record ClipRequest(int TrackIndex, string AssetId, double Start, double InPoint, double OutPoint, bool WithLinkedAudio = true);

public sealed record EffectInfo(string Id, string Name, string Description, bool IsAudio, IReadOnlyList<EffectParameter> Parameters);

public sealed record CommandInfo(string Id, string Name, string Category);

public sealed record Moment(double Time, string Kind, double Strength);

public sealed record SpokenLine(double Start, double End, string Text);

public sealed record SoundReport(double Loudness, double Peak, IReadOnlyList<double> Times, IReadOnlyList<double> Mix, IReadOnlyList<TrackSound> Tracks);

public sealed record TrackSound(int? Index, string Name, IReadOnlyList<double> Levels);

public sealed record WorkState(bool CommandsDone, string Status, IReadOnlyList<ExportState> Exports)
{
    public bool Done => CommandsDone && Exports.All(Export => Export.Finished);
}

public sealed record ExportState(string FilePath, string State, double Progress, string Message, bool Finished);

public interface IMediaImporter
{
    string Id { get; }
    string DisplayName { get; }
    IReadOnlyList<string> Extensions { get; }
    int Priority => 0;
    Task<ImportedMedia> ImportAsync(string FilePath, CancellationToken CancellationToken);
}

public interface IEditorCommand
{
    string Id { get; }
    string DisplayName { get; }
    string Category { get; }
    string Description => "";
    bool CanExecute(IReadOnlyDictionary<string, string> Context) => true;
    Task ExecuteAsync(IReadOnlyDictionary<string, string> Context, CancellationToken CancellationToken);
}

public interface IWorkspaceDescriptor
{
    string Id { get; }
    string DisplayName { get; }
    string PreferredRegion { get; }
    string SchemaJson { get; }
    string Description => "";
}

public interface IProjectExporter
{
    string Id { get; }
    string DisplayName { get; }
    IReadOnlyList<string> Extensions { get; }
    string Description => "";
    Task ExportAsync(ExportRequest Request, IProgress<double> Progress, CancellationToken CancellationToken);
}

public interface IEffectDescriptor
{
    string Id { get; }
    string DisplayName { get; }
    EffectTarget Target { get; }
    string Category => "General";
    IReadOnlyList<EffectParameter> Parameters { get; }
}

public interface IShaderEffect : IEffectDescriptor
{
    string Shader { get; }
}

public interface IAudioEffect : IEffectDescriptor
{
    IAudioProcessor CreateProcessor(int SampleRate, int Channels);
}

public interface IAudioProcessor : IDisposable
{
    void Process(Span<float> Samples, int Frames, IReadOnlyDictionary<string, double> Values);
}

public interface IAudioModel
{
    string Id { get; }
    string DisplayName { get; }
    string Description => "";
    Task<float[]> ProcessAsync(float[] Samples, int SampleRate, int Channels, IProgress<double> Progress, CancellationToken CancellationToken);
}

public interface IMaskModel
{
    string Id { get; }
    string DisplayName { get; }
    string Description => "";
    Task<byte[]> SegmentAsync(MaskRequest Request, CancellationToken CancellationToken);
}

public sealed record MaskRequest(byte[] Bgra, int Width, int Height, double HintX, double HintY, double Tolerance, byte[]? Previous);

public sealed record EffectParameter(
    string Id,
    string DisplayName,
    double Minimum,
    double Maximum,
    double DefaultValue);

public sealed record ExportRequest(
    string ProjectJson,
    string OutputPath,
    string PresetId);

public sealed record ImportedMedia(
    string FilePath,
    string MediaType,
    TimeSpan Duration,
    IReadOnlyDictionary<string, string> Metadata);

public enum EffectTarget
{
    Video,
    Audio,
    Both
}

