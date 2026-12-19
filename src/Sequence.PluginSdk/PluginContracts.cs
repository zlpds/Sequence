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
    IReadOnlyList<AssetSnapshot> Assets);

public sealed record TrackSnapshot(int Index, string Name, string Kind, bool Locked, bool Muted, IReadOnlyList<ClipSnapshot> Clips);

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
    public double Duration => OutPoint - InPoint;
    public double End => Start + Duration;
    public IReadOnlyList<PropertyKeySnapshot> Animation { get; init; } = [];
    public IReadOnlyList<EffectSnapshot> Effects { get; init; } = [];
}

public sealed record KeyframeSnapshot(double SourceTime, double X, double Y);

public sealed record PropertyKeySnapshot(string Property, double Time, double Value, string Easing);

public sealed record EffectSnapshot(string InstanceId, string EffectId, bool Enabled, IReadOnlyDictionary<string, double> Values);

public sealed record MarkerSnapshot(string Id, double Time, string Name);

public sealed record AssetSnapshot(string Id, string Name, string FilePath, string Kind, double Duration, bool HasAudio);

public sealed record ClipRequest(int TrackIndex, string AssetId, double Start, double InPoint, double OutPoint, bool WithLinkedAudio = true);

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

