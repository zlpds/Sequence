namespace Sequence.PluginSdk;

public interface ISequencePlugin
{
    string Name { get; }
    Version Version { get; }
    string Author => "";
    string Description => "";
    Version MinimumApiVersion => new(1, 0);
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
    void WriteLog(string Message);
}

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

