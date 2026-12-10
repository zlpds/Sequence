# Plugin API

Plugins are .NET 8 class libraries that reference `Sequence.PluginSdk`. Sequence loads every DLL in the `plugins` folder next to `Sequence.exe` when it starts. The current API is **1.3**. `samples/RoughCutPlugin` is a complete working plugin to start from.

## A minimal plugin

```csharp
using Sequence.PluginSdk;

public sealed class HelloPlugin : ISequencePlugin, IEditorCommand
{
    private IPluginHost? Host;

    public string Name => "Hello";
    public Version Version => new(1, 0);
    public Version MinimumApiVersion => new(1, 3);

    public string Id => "example.hello";
    public string DisplayName => "Count the clips";
    public string Category => "Examples";

    public void Initialize(IPluginHost Host)
    {
        this.Host = Host;
        Host.RegisterCommand(this);
    }

    public Task ExecuteAsync(IReadOnlyDictionary<string, string> Context, CancellationToken CancellationToken)
    {
        ProjectSnapshot Project = Host!.Project.Read();
        Host.WriteLog($"{Project.Tracks.Sum(Track => Track.Clips.Count)} clips");
        return Task.CompletedTask;
    }
}
```

Build it, copy the DLL (and any of its own dependencies, but not `Sequence.PluginSdk.dll`) into the `plugins` folder, and restart Sequence. Commands appear under Plugins > Commands.

In the project file, reference the SDK without copying it, so the plugin always uses the copy that ships with Sequence:

```xml
<ProjectReference Include="path\to\Sequence.PluginSdk.csproj" Private="false" ExcludeAssets="runtime" />
```

## Loading and versions

- Each plugin DLL loads into its own load context. The SDK is shared with Sequence; anything else the plugin brings is resolved from its own folder, so two plugins can use different versions of the same library.
- `MinimumApiVersion` (default 1.0) and `MaximumApiVersion` (default none) set the range of API versions a plugin accepts. Outside that range it's listed as failed with the reason, and nothing it registered stays behind.
- Component IDs must be unique across all plugins. A duplicate fails that plugin's start-up.
- Plugins > Manage plugins lists every plugin with its version, author, file and state, and turns them on or off. Changes apply at the next start.
- If a command or exporter throws anything other than `ArgumentException`, `InvalidOperationException` or an I/O error, Sequence turns that plugin off, tells the user and keeps running. Throw `ArgumentException` or `InvalidOperationException` with a clear message for problems the user can fix; those are shown without turning the plugin off.
- Plugins run in Sequence's process with the user's permissions. Only install plugins you trust.

## What a plugin can register

| Method | Interface | Appears as |
|---|---|---|
| `RegisterCommand` | `IEditorCommand` | Plugins > Commands |
| `RegisterExporter` | `IProjectExporter` | Plugins > Exporters. Receives the project JSON and an output path |
| `RegisterImporter` | `IMediaImporter` | Extra file types in Import |
| `RegisterEffect` | `IEffectDescriptor` | Effect descriptors with numeric parameters. Not rendered yet; the compositor work in Stage 2 of the roadmap will run them |
| `RegisterWorkspace` | `IWorkspaceDescriptor` | Workspace layouts, stored for future use |

`WriteLog` adds a line to the plugin log, and `PluginDataPath` is a folder where a plugin can keep its own files.

## Reading and editing the project (API 1.3)

`Host.Project.Read()` returns a `ProjectSnapshot`: name, frame size and rate, duration, playhead, range, tracks with their clips, markers and media. Snapshots are plain records; changing them changes nothing.

Changes go through an edit session:

```csharp
Host.Project.Edit("Added a title", Editor =>
{
    int Track = Editor.AddTrack("Video");
    Editor.AddText(Track, Start: 0, Duration: 3, Text: "Opening");
    Editor.AddMarker(0, "Title");
});
```

Everything inside one `Edit` call is a single undo step. If the callback throws, every change it made is rolled back and the exception reaches the caller. Calls from a background thread are moved onto the UI thread.

| Session method | What it does |
|---|---|
| `Current` | A fresh snapshot including changes made so far in this session |
| `AddTrack(kind)` | Adds a `"Video"` or `"Audio"` track and returns its index. Video tracks are added on top |
| `AddClip(ClipRequest)` | Places part of a media item on a track, overwriting what's underneath like a drop does. Video with sound gets a linked audio clip unless `WithLinkedAudio` is false. Returns the clip ID |
| `AddText(track, start, duration, text)` | Adds a text clip |
| `RemoveClip(id)`, `MoveClip(id, start)`, `TrimClip(id, in, out)` | Remove, move or retrim one clip. Linked partners aren't changed |
| `SetClipProperty(id, name, value)` | Sets a numeric property: `Volume`, `FadeInSeconds`, `FadeOutSeconds`, `CrossfadeSeconds`, `TransitionSeconds`, `Zoom`, `FocalX`, `FocalY`, `PositionX`, `PositionY`, `FontSize`, `TextOpacity`, `LowEq`, `MidEq`, `HighEq`, `Room` |
| `SetClipText(id, text)` | Changes a text clip's text |
| `AddFocusKeyframe(id, sourceTime, x, y)` | Adds a reframing keyframe |
| `AddMarker(time, name)`, `RemoveMarker(id)` | Markers |
| `SetRange(in, out)` | Sets or clears the marked range |
| `SetPlayhead(seconds)` | Moves the playhead |

Track indexes follow the snapshot's `Tracks` list: video tracks first, top layer first, then audio tracks.

## Batch export

Sequence can export without opening a window, which suits scripts and scheduled jobs:

```
Sequence.exe --export <project.sequence or folder> [--out <folder>] [--preset <name>] [--format mp4|mov|webm|mp3|wav|flac|ogg] [--range] [--wav]
```

Each project is written as `<project name>.<format>` in `--out`, or next to the project. `--range` exports only the marked range when a project has one. `--wav` also writes the mixed sound as a WAV next to a video export, from the same render. Presets are `High quality`, `Balanced` (the default), `Smaller file`, `Fast export` and `Fastest`. The exit code is 0 when every project exported, 1 when any failed and 2 for bad arguments.

## Compatibility

- Plugins built for API 1.0 to 1.2 still load: every member added since 1.0 has a default or is only used by plugins that ask for it.
- New members are added in minor versions. Removing or changing a member would raise the major version, and plugins that set `MaximumApiVersion` can opt out ahead of time.
- The UI smoke test loads the sample plugin, a broken DLL and a turned-off plugin on every run, and checks an edit that fails partway leaves the project unchanged.

## History

| API | Added |
|---|---|
| 1.3 | `IPluginHost.Project` with snapshots and edit sessions, `MaximumApiVersion`, one load context per plugin, the plugin manager |
| 1.2 and earlier | Plugin identity, logging, exporters, importers, commands, effect descriptors and workspace descriptors |
