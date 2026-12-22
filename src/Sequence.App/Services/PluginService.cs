using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Sequence.PluginSdk;

namespace Sequence.App.Services;

public enum PluginState
{
    Loaded,
    Disabled,
    Failed
}

public sealed class PluginRecord
{
    public required string FilePath { get; init; }
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public PluginState State { get; set; }
    public string Message { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string FileName => Path.GetFileName(FilePath);
    internal Assembly? Assembly { get; set; }
    internal AssemblyLoadContext? Context { get; set; }
}

public sealed class PluginService : IPluginHost
{
    private sealed class PluginContext(string FilePath) : AssemblyLoadContext(Path.GetFileNameWithoutExtension(FilePath), true)
    {
        private readonly AssemblyDependencyResolver Resolver = new(FilePath);

        protected override Assembly? Load(AssemblyName Name)
        {
            if (Name.Name == typeof(ISequencePlugin).Assembly.GetName().Name)
            {
                return null;
            }

            return Resolver.ResolveAssemblyToPath(Name) is { } Path ? LoadFromAssemblyPath(Path) : null;
        }
    }

    private readonly List<ISequencePlugin> LoadedPluginsValue = [];
    private readonly List<PluginRecord> RecordsValue = [];
    private readonly List<IProjectExporter> ExportersValue = [];
    private readonly List<IEffectDescriptor> EffectsValue = [];
    private readonly List<IMediaImporter> ImportersValue = [];
    private readonly List<IEditorCommand> CommandsValue = [];
    private readonly List<IWorkspaceDescriptor> WorkspacesValue = [];
    private static readonly List<IAudioModel> AudioModelsValue = [];
    private static readonly List<IMaskModel> MaskModelsValue = [];
    private readonly List<string> LogValue = [];
    private readonly string SettingsPath;
    private readonly HashSet<string> Disabled;
    private IProjectAccess? ProjectValue;

    public Version ApiVersion { get; } = new(1, 7);
    public string PluginDataPath { get; }
    public IReadOnlyList<ISequencePlugin> LoadedPlugins => LoadedPluginsValue;
    public IReadOnlyList<PluginRecord> Records => RecordsValue;
    public IReadOnlyList<IProjectExporter> Exporters => ExportersValue;
    public IReadOnlyList<IEffectDescriptor> Effects => EffectsValue;
    public IReadOnlyList<IMediaImporter> Importers => ImportersValue;
    public IReadOnlyList<IEditorCommand> Commands => CommandsValue;
    public IReadOnlyList<IWorkspaceDescriptor> Workspaces => WorkspacesValue;

    public static IReadOnlyList<IAudioModel> AudioModels
    {
        get
        {
            lock (AudioModelsValue)
            {
                return [.. AudioModelsValue];
            }
        }
    }

    public static IReadOnlyList<IMaskModel> MaskModels
    {
        get
        {
            lock (MaskModelsValue)
            {
                return [.. MaskModelsValue];
            }
        }
    }
    public IReadOnlyList<string> Log
    {
        get
        {
            lock (LogValue)
            {
                return [.. LogValue];
            }
        }
    }

    public IProjectAccess Project
    {
        get => ProjectValue ?? throw new InvalidOperationException("The editor isn't open yet, so there's no project to read.");
        set => ProjectValue = value;
    }

    public PluginService(string? DataFolder = null)
    {
        PluginDataPath = Path.Combine(DataFolder ?? Config.DataFolder, "Plugins");
        SettingsPath = Path.Combine(DataFolder ?? Config.DataFolder, "plugins.json");
        Disabled = LoadDisabled();
    }

    public void LoadFrom(string DirectoryPath)
    {
        if (!Directory.Exists(DirectoryPath))
        {
            return;
        }

        foreach (string FilePath in Directory.EnumerateFiles(DirectoryPath, "*.dll", SearchOption.AllDirectories)
            .Where(FilePath => !Path.GetFileName(FilePath).Equals(Path.GetFileName(typeof(ISequencePlugin).Assembly.Location), StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (File.Exists($"{FilePath}.remove"))
            {
                Delete(FilePath);
                continue;
            }

            TryLoad(FilePath);
        }
    }

    public PluginRecord? Add(string FilePath)
    {
        File.Delete($"{FilePath}.remove");
        if (RecordsValue.FirstOrDefault(Record => string.Equals(Record.FilePath, FilePath, StringComparison.OrdinalIgnoreCase)) is { } Known)
        {
            Unload(Known);
            RecordsValue.Remove(Known);
        }

        TryLoad(FilePath);
        return RecordsValue.FirstOrDefault(Record => string.Equals(Record.FilePath, FilePath, StringComparison.OrdinalIgnoreCase));
    }

    public void Remove(string FilePath)
    {
        if (RecordsValue.FirstOrDefault(Record => string.Equals(Record.FilePath, FilePath, StringComparison.OrdinalIgnoreCase)) is { } Record)
        {
            Unload(Record);
            RecordsValue.Remove(Record);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        if (!Delete(FilePath) && File.Exists(FilePath))
        {
            File.WriteAllText($"{FilePath}.remove", "");
        }
    }

    private static bool Delete(string FilePath)
    {
        try
        {
            string Folder = Path.GetDirectoryName(FilePath)!;
            File.Delete(FilePath);
            File.Delete($"{FilePath}.remove");
            if (!Directory.EnumerateFiles(Folder, "*.dll").Any() && !Path.GetFileName(Folder).Equals(Config.PluginFolderName, StringComparison.OrdinalIgnoreCase))
            {
                Directory.Delete(Folder, true);
            }

            return true;
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void SetEnabled(PluginRecord Record, bool Enabled)
    {
        Record.Enabled = Enabled;
        if (Enabled)
        {
            Disabled.Remove(Record.FileName);
            if (Record.Assembly is null)
            {
                Load(Record);
            }
        }
        else
        {
            Disabled.Add(Record.FileName);
            Unload(Record);
        }

        SaveDisabled();
    }

    public PluginRecord? Owner(object Component) => RecordsValue.FirstOrDefault(Record => Record.Assembly == Component.GetType().Assembly);

    public void TurnOff(PluginRecord Record, string Reason)
    {
        SetEnabled(Record, false);
        Record.State = PluginState.Failed;
        Record.Message = Reason;
        WriteLog($"Turned off {Record.Name}: {Reason}");
    }

    private void Unload(PluginRecord Record)
    {
        if (Record.Assembly is not { } Owned)
        {
            return;
        }

        CommandsValue.RemoveAll(Command => Command.GetType().Assembly == Owned);
        ExportersValue.RemoveAll(Exporter => Exporter.GetType().Assembly == Owned);
        ImportersValue.RemoveAll(Importer => Importer.GetType().Assembly == Owned);
        WorkspacesValue.RemoveAll(Workspace => Workspace.GetType().Assembly == Owned);
        lock (AudioModelsValue)
        {
            AudioModelsValue.RemoveAll(Model => Model.GetType().Assembly == Owned);
        }

        lock (MaskModelsValue)
        {
            MaskModelsValue.RemoveAll(Model => Model.GetType().Assembly == Owned);
        }

        foreach (IEffectDescriptor Effect in EffectsValue.Where(Effect => Effect.GetType().Assembly == Owned))
        {
            Models.EffectCatalog.Unregister($"plugin:{Effect.Id}");
        }

        EffectsValue.RemoveAll(Effect => Effect.GetType().Assembly == Owned);
        foreach (ISequencePlugin Plugin in LoadedPluginsValue.Where(Plugin => Plugin.GetType().Assembly == Owned).ToList())
        {
            (Plugin as IDisposable)?.Dispose();
            LoadedPluginsValue.Remove(Plugin);
        }

        Record.Assembly = null;
        Record.Context?.Unload();
        Record.Context = null;
        Record.State = PluginState.Disabled;
        Record.Message = "Turned off";
        WriteLog($"Unloaded {Record.Name}");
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
        if (Effect is IShaderEffect { Shader.Length: > 0 } Shaded && Effect.Target != EffectTarget.Audio)
        {
            Models.EffectCatalog.Register(new Models.EffectDefinition($"plugin:{Effect.Id}", Effect.DisplayName, $"{Effect.Category} effect from a plugin",
                Effect.Parameters.Select(Item => new Models.EffectParameter(Item.Id, Item.DisplayName, Item.Minimum, Item.Maximum, Item.DefaultValue)).Take(32).ToList(), Shaded.Shader, Group: Effect.Category));
        }

        if (Effect is IAudioEffect Sounded && Effect.Target != EffectTarget.Video)
        {
            Models.EffectCatalog.Register(new Models.EffectDefinition($"plugin:{Effect.Id}", Effect.DisplayName, $"{Effect.Category} sound effect from a plugin",
                Effect.Parameters.Select(Item => new Models.EffectParameter(Item.Id, Item.DisplayName, Item.Minimum, Item.Maximum, Item.DefaultValue)).ToList(), Sound: 12, Processor: Sounded));
        }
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

    public void RegisterAudioModel(IAudioModel Model)
    {
        lock (AudioModelsValue)
        {
            AddUnique(AudioModelsValue, Model, Item => Item.Id, "audio model");
        }
    }

    public void RegisterMaskModel(IMaskModel Model)
    {
        lock (MaskModelsValue)
        {
            AddUnique(MaskModelsValue, Model, Item => Item.Id, "mask model");
        }
    }

    public void WriteLog(string Message)
    {
        lock (LogValue)
        {
            LogValue.Add($"{DateTime.Now:HH:mm:ss}  {Message}");
            if (LogValue.Count > Config.PluginLogLines)
            {
                LogValue.RemoveRange(0, LogValue.Count - Config.PluginLogLines);
            }
        }
    }

    private void TryLoad(string FilePath)
    {
        PluginRecord Record = new() { FilePath = FilePath, Name = Path.GetFileNameWithoutExtension(FilePath) };
        RecordsValue.Add(Record);
        if (Disabled.Contains(Record.FileName))
        {
            Record.Enabled = false;
            Record.State = PluginState.Disabled;
            Record.Message = "Turned off";
            return;
        }

        Load(Record);
    }

    private void Load(PluginRecord Record)
    {
        try
        {
            Record.Context = new PluginContext(Path.GetFullPath(Record.FilePath));
            Record.Assembly = Record.Context.LoadFromAssemblyPath(Path.GetFullPath(Record.FilePath));
            List<Type> PluginTypes = Record.Assembly.GetTypes()
                .Where(Type => !Type.IsAbstract && typeof(ISequencePlugin).IsAssignableFrom(Type))
                .ToList();
            if (PluginTypes.Count == 0)
            {
                RecordsValue.Remove(Record);
                Record.Assembly = null;
                Record.Context.Unload();
                return;
            }

            foreach (Type PluginType in PluginTypes)
            {
                if (Activator.CreateInstance(PluginType) is ISequencePlugin Plugin)
                {
                    InitializePlugin(Plugin, Record);
                }
            }
        }
        catch (Exception Exception)
        {
            Fail(Record, $"Couldn't load: {Exception.Message}");
        }
    }

    private void InitializePlugin(ISequencePlugin Plugin, PluginRecord Record)
    {
        Record.Name = Plugin.Name;
        Record.Version = Plugin.Version.ToString();
        Record.Author = Plugin.Author;
        Record.Description = Plugin.Description;
        int Exporters = ExportersValue.Count;
        int Effects = EffectsValue.Count;
        int Importers = ImportersValue.Count;
        int Commands = CommandsValue.Count;
        int Workspaces = WorkspacesValue.Count;
        try
        {
            if (Plugin.MinimumApiVersion > ApiVersion)
            {
                throw new NotSupportedException($"needs plugin API {Plugin.MinimumApiVersion} or newer, and this Sequence has {ApiVersion}");
            }

            if (Plugin.MaximumApiVersion is { } Maximum && ApiVersion > Maximum)
            {
                throw new NotSupportedException($"supports plugin API up to {Maximum}, and this Sequence has {ApiVersion}");
            }

            Plugin.Initialize(this);
            LoadedPluginsValue.Add(Plugin);
            Record.State = PluginState.Loaded;
            Record.Message = "Loaded";
            WriteLog($"Loaded {Plugin.Name} {Plugin.Version}");
        }
        catch (Exception Exception)
        {
            RemoveFrom(ExportersValue, Exporters);
            foreach (IEffectDescriptor Rolled in EffectsValue.Skip(Effects))
            {
                Models.EffectCatalog.Unregister($"plugin:{Rolled.Id}");
            }

            RemoveFrom(EffectsValue, Effects);
            RemoveFrom(ImportersValue, Importers);
            RemoveFrom(CommandsValue, Commands);
            RemoveFrom(WorkspacesValue, Workspaces);
            lock (AudioModelsValue)
            {
                AudioModelsValue.RemoveAll(Model => Model.GetType().Assembly == Plugin.GetType().Assembly);
            }

            lock (MaskModelsValue)
            {
                MaskModelsValue.RemoveAll(Model => Model.GetType().Assembly == Plugin.GetType().Assembly);
            }

            Fail(Record, $"Couldn't start: {Exception.Message}");
        }
    }

    private void Fail(PluginRecord Record, string Message)
    {
        Record.State = PluginState.Failed;
        Record.Message = Message;
        WriteLog($"{Record.Name}: {Message}");
    }

    private HashSet<string> LoadDisabled()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(SettingsPath)) is { } Names ? new(Names, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase)
                : new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveDisabled()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Disabled.Order()));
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
