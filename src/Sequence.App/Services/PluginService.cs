using System.Reflection;
using System.Runtime.Loader;
using Sequence.PluginSdk;

namespace Sequence.App.Services;

public sealed class PluginService : IPluginHost
{
    private readonly List<ISequencePlugin> LoadedPluginsValue = [];
    private readonly List<IProjectExporter> ExportersValue = [];
    private readonly List<IEffectDescriptor> EffectsValue = [];
    private readonly List<IMediaImporter> ImportersValue = [];
    private readonly List<IEditorCommand> CommandsValue = [];
    private readonly List<IWorkspaceDescriptor> WorkspacesValue = [];
    private readonly List<string> LogValue = [];

    public Version ApiVersion { get; } = new(1, 2);
    public string PluginDataPath { get; }
    public IReadOnlyList<ISequencePlugin> LoadedPlugins => LoadedPluginsValue;
    public IReadOnlyList<IProjectExporter> Exporters => ExportersValue;
    public IReadOnlyList<IEffectDescriptor> Effects => EffectsValue;
    public IReadOnlyList<IMediaImporter> Importers => ImportersValue;
    public IReadOnlyList<IEditorCommand> Commands => CommandsValue;
    public IReadOnlyList<IWorkspaceDescriptor> Workspaces => WorkspacesValue;
    public IReadOnlyList<string> Log => LogValue;

    public PluginService()
    {
        PluginDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Sequence",
            "Plugins");
    }

    public void LoadFrom(string DirectoryPath)
    {
        if (!Directory.Exists(DirectoryPath))
        {
            return;
        }

        foreach (string FilePath in Directory.EnumerateFiles(DirectoryPath, "*.dll", SearchOption.AllDirectories))
        {
            TryLoad(FilePath);
        }
    }

    public void RegisterExporter(IProjectExporter Exporter)
    {
        if (Exporter.Extensions.Count == 0 || Exporter.Extensions.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidOperationException($"Plugin exporter '{Exporter.Id}' has no file extensions");
        }

        AddUnique(ExportersValue, Exporter, Item => Item.Id, "exporter");
    }

    public void RegisterEffect(IEffectDescriptor Effect)
    {
        AddUnique(EffectsValue, Effect, Item => Item.Id, "effect");
    }

    public void RegisterImporter(IMediaImporter Importer)
    {
        if (Importer.Extensions.Count == 0 || Importer.Extensions.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidOperationException($"Plugin importer '{Importer.Id}' has no file extensions");
        }

        AddUnique(ImportersValue, Importer, Item => Item.Id, "importer");
    }

    public void RegisterCommand(IEditorCommand Command)
    {
        AddUnique(CommandsValue, Command, Item => Item.Id, "command");
    }

    public void RegisterWorkspace(IWorkspaceDescriptor Workspace)
    {
        AddUnique(WorkspacesValue, Workspace, Item => Item.Id, "workspace");
    }

    public void WriteLog(string Message)
    {
        LogValue.Add(Message);
    }

    private void TryLoad(string FilePath)
    {
        try
        {
            Assembly Assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(FilePath));
            IEnumerable<Type> PluginTypes = Assembly.GetTypes()
                .Where(Type => !Type.IsAbstract && typeof(ISequencePlugin).IsAssignableFrom(Type));

            foreach (Type PluginType in PluginTypes)
            {
                if (Activator.CreateInstance(PluginType) is not ISequencePlugin Plugin)
                {
                    continue;
                }

                InitializePlugin(Plugin);
            }
        }
        catch (Exception Exception)
        {
            WriteLog($"Could not load {Path.GetFileName(FilePath)}: {Exception.Message}");
        }
    }

    private void InitializePlugin(ISequencePlugin Plugin)
    {
        int Exporters = ExportersValue.Count;
        int Effects = EffectsValue.Count;
        int Importers = ImportersValue.Count;
        int Commands = CommandsValue.Count;
        int Workspaces = WorkspacesValue.Count;
        try
        {
            if (Plugin.MinimumApiVersion > ApiVersion)
            {
                throw new NotSupportedException($"{Plugin.Name} needs plugin API {Plugin.MinimumApiVersion} or newer");
            }

            Plugin.Initialize(this);
            LoadedPluginsValue.Add(Plugin);
            WriteLog($"Loaded {Plugin.Name} {Plugin.Version}");
        }
        catch (Exception Exception)
        {
            RemoveFrom(ExportersValue, Exporters);
            RemoveFrom(EffectsValue, Effects);
            RemoveFrom(ImportersValue, Importers);
            RemoveFrom(CommandsValue, Commands);
            RemoveFrom(WorkspacesValue, Workspaces);
            WriteLog($"Could not initialize {Plugin.Name}: {Exception.Message}");
        }
    }

    private static void AddUnique<T>(List<T> Items, T Item, Func<T, string> Id, string Kind)
    {
        string Value = Id(Item);
        if (string.IsNullOrWhiteSpace(Value))
        {
            throw new InvalidOperationException($"A plugin {Kind} has an empty id");
        }

        if (Items.Any(Existing => string.Equals(Id(Existing), Value, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Plugin {Kind} id '{Value}' is already registered");
        }

        Items.Add(Item);
    }

    private static void RemoveFrom<T>(List<T> Items, int Start)
    {
        if (Items.Count > Start)
        {
            Items.RemoveRange(Start, Items.Count - Start);
        }
    }
}

