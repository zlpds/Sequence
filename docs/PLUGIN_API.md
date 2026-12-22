# Plugin API

Plugins are .NET 10 class libraries that reference `Sequence.PluginSdk`. Plugins already built for .NET 8 keep loading without a rebuild. Sequence loads every DLL in the `plugins` folder next to `Sequence.exe` when it starts. The current API is **1.8**. New to plugins? [PLUGINS.md](PLUGINS.md) walks through a first one. `samples/RoughCutPlugin` is a complete working plugin to start from, and `samples/DuotonePlugin` shows a shader effect.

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

- Each plugin DLL loads into its own collectible load context. The SDK is shared with Sequence; anything else the plugin brings is resolved from its own folder, so two plugins can use different versions of the same library.
- `MinimumApiVersion` (default 1.0) and `MaximumApiVersion` (default none) set the range of API versions a plugin accepts. Outside that range it's listed as failed with the reason, and nothing it registered stays behind.
- Component IDs must be unique across all plugins. A duplicate fails that plugin's start-up.
- Plugins > Manage plugins lists every plugin with its version, author, file and state, and turns them on or off. Turning a plugin off takes its commands, exporters and effects away and unloads it; turning it on loads it again. Neither needs a restart. A plugin that implements `IDisposable` is disposed before it unloads. New DLLs dropped into the folder are picked up at the next start.
- If a command or exporter throws anything other than `ArgumentException`, `InvalidOperationException` or an I/O error, Sequence turns that plugin off, tells the user and keeps running. Throw `ArgumentException` or `InvalidOperationException` with a clear message for problems the user can fix; those are shown without turning the plugin off.
- Plugins run in Sequence's process with the user's permissions. Only install plugins you trust.

## What a plugin can register

| Method | Interface | Appears as |
|---|---|---|
| `RegisterCommand` | `IEditorCommand` | Plugins > Commands |
| `RegisterExporter` | `IProjectExporter` | Plugins > Exporters. Receives the project JSON and an output path |
| `RegisterImporter` | `IMediaImporter` | Extra file types in Import |
| `RegisterEffect` | `IShaderEffect` | A picture effect in the inspector's effect list, drawn by the compositor in preview and export |
| `RegisterEffect` | `IAudioEffect` | A sound effect in the inspector, the bus effects and the master, run by the mixer in preview and export |
| `RegisterAudioModel` | `IAudioModel` | A choice under Isolate the voice. Runs once over a clip's whole sound in the background |
| `RegisterMaskModel` | `IMaskModel` | A choice under Masks > Object. Runs once per frame when a mask is analysed |
| `RegisterWorkspace` | `IWorkspaceDescriptor` | Workspace layouts, stored for future use |

`WriteLog` adds a timestamped line to the log at the bottom of Plugins > Manage plugins, which keeps the last 500 lines. `PluginDataPath` is a folder where a plugin can keep its own files.

## Shader effects (API 1.4)

An `IShaderEffect` gives HLSL source with a function `float4 Effect(float2 Uv, float4 Color)`. `Color` is the pixel under the effect, premultiplied, in linear 16-bit float; return the new one the same way. The parameters you declare become sliders, up to 32, and every one can be keyframed.

| Helper | Gives |
|---|---|
| `Parameter(i)` | The current value of parameter `i`, in declaration order |
| `Source(uv)` | The layer sampled anywhere, for blurs and distortions |
| `PixelSize()` | The size of one pixel in UV units |
| `Time()` | Seconds into the clip |
| `LumaOf(rgb)`, `Unpremultiply(color)` | Rec. 709 luma, and color without its alpha |

Shaders compile as `ps_4_0` the first time they're used. A compile error is shown on the clip and the effect is skipped; nothing crashes. See `samples/DuotonePlugin` for a complete one.

## Sound effects (API 1.5)

An `IAudioEffect` returns a new `IAudioProcessor` for every place it's used, so each instance keeps its own state:

```csharp
public sealed class Quieter : IAudioEffect
{
    public string Id => "example.quieter";
    public string DisplayName => "Quieter";
    public EffectTarget Target => EffectTarget.Audio;
    public IReadOnlyList<EffectParameter> Parameters { get; } = [new("Gain", "Gain", 0, 1, 0.5)];
    public IAudioProcessor CreateProcessor(int SampleRate, int Channels) => new Processor();

    private sealed class Processor : IAudioProcessor
    {
        public void Process(Span<float> Samples, int Frames, IReadOnlyDictionary<string, double> Values)
        {
            foreach (ref float Sample in Samples)
            {
                Sample *= (float)Values["Gain"];
            }
        }

        public void Dispose()
        {
        }
    }
}
```

`Samples` is interleaved stereo at 48 kHz. `Process` runs on the audio thread, so it mustn't block or allocate much. If it throws, that instance goes quiet and the rest of the mix carries on.

## Your own models (API 1.6)

Sequence has no AI built in. These two hooks are where you plug in a model you choose, for example an ONNX file run with `Microsoft.ML.OnnxRuntime` inside your plugin. Both run off the UI thread, and their results are cached on disk, so a slow model costs time once, not every time the clip plays.

An `IMaskModel` gets one frame at a time, front to back from the frame the user clicked, and returns a byte per pixel, 0 for outside the subject and 255 for inside:

```csharp
public sealed class Subject : IMaskModel
{
    public string Id => "example.subject";
    public string DisplayName => "Subject";

    public Task<byte[]> SegmentAsync(MaskRequest Request, CancellationToken CancellationToken)
    {
        byte[] Mask = new byte[Request.Width * Request.Height];
        // Request.Bgra holds the frame, four bytes a pixel. Request.HintX and HintY are where the user
        // clicked, 0 to 1 across the frame, and Request.Previous is the mask you returned for the frame
        // before, null on the first, so you can follow the subject as it moves.
        return Task.FromResult(Mask);
    }
}
```

Frames are at most 384 pixels wide; the mask is scaled up with the clip, then feathered, inverted and limited to effects like any other mask. `Tolerance` carries the inspector's Range slider, from 0.02 to 1, for models that can use it.

An `IAudioModel` gets a clip's whole sound and returns the cleaned-up version, the same length:

```csharp
public Task<float[]> ProcessAsync(float[] Samples, int SampleRate, int Channels, IProgress<double> Progress, CancellationToken CancellationToken)
```

`Samples` is interleaved stereo at 48 kHz. Sequence mixes your result with the original by the amount the user picks, and runs the dialogue leveller after it when that's on.

## Connecting an AI app (MCP)

`plugins/McpServer`, the AI app connector, ships with Sequence and is ticked in the installer. It starts with Sequence, listens on `127.0.0.1` only, and keeps one key in `%LOCALAPPDATA%\Sequence\Plugins\McpServer.json` so apps you've connected stay connected. **Connect an AI app** in Plugins > Manage plugins (or the Plugins menu) opens a note with ready-made settings for each app:

| App | How it connects |
|---|---|
| Claude Desktop | Runs `Sequence.exe --mcp`, a stdio bridge that opens Sequence if it isn't running. Goes in `claude_desktop_config.json` |
| Claude Code | `claude mcp add --transport http` with the address and key, or the same stdio command |
| ChatGPT desktop and Codex | The stdio command, added as an MCP server in the app or in `~/.codex/config.toml` |
| ChatGPT on the web | Developer mode only reaches public HTTPS servers, so it needs a tunnel such as `cloudflared tunnel --url http://127.0.0.1:47420`. The key goes in the address, `https://<tunnel>/mcp/<key>`, because those connectors can't send headers |

It speaks the streamable HTTP transport and refuses requests without the key and requests from web pages. It also tells the app how to work: look at the footage, edit, look at the result, and not to ask you for timestamps. Every edit is an ordinary undo step, and `edit_many` puts a whole run of edits in one. Locked tracks can't be changed until they're unlocked. Turn it off, or make a new key that disconnects every app, from the Plugins menu.

| Tools | What they're for |
|---|---|
| `view_media`, `view_timeline` | See the footage, or the finished picture, as a sheet of frames with their times |
| `find_moments`, `find_beats`, `transcribe` | Find hits, cuts, loud moments and beats, and hear what's said |
| `listen` | Measure the finished mix: loudness, peak, and the level of the mix and each track over time |
| `read_project`, `list_effects`, `list_commands`, `list_projects` | Read the project and what's available |
| `add_track`, `add_clip`, `add_text`, `move_clip`, `trim_clip`, `split_clip`, `remove_clip`, `remove_track` | Cut. Linked sound follows its picture |
| `set_clip_property`, `set_track`, `set_project`, `add_keyframe`, `clear_keyframes`, `add_effect`, `set_effect`, `remove_effect` | Change any setting |
| `edit_many` | Make many of the changes above as one undo step. A step can use an earlier step's result, such as `"$1"` for the first. If one fails, none are kept |
| `add_marker`, `remove_marker`, `set_playhead`, `set_range`, `select_clips`, `run_command` | Run any editor command that doesn't open a window |
| `wait_until_done` | Wait for background commands and exports to finish |
| `import_media`, `new_project`, `open_project`, `save_project`, `export_video` | Files. Exporting never replaces a file, and a project with unsaved changes has to be saved before another opens |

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

Everything inside one `Edit` call is a single undo step. If the callback throws, every change it made is rolled back and the exception reaches the caller. Calls from a background thread are moved onto the UI thread. Adding to a locked track, or changing a clip or linked partner on one, throws `InvalidOperationException`.

Outside a session, `BeatsAsync` finds the beats in a media item, `ListenAsync` measures the finished mix and each track over time, and `WaitAsync` waits for background commands and exports (API 1.8).

| Session method | What it does |
|---|---|
| `Current` | A fresh snapshot including changes made so far in this session |
| `AddTrack(kind)` | Adds a `"Video"` or `"Audio"` track and returns its index. Video tracks are added on top |
| `AddClip(ClipRequest)` | Places part of a media item on a track, overwriting what's underneath like a drop does. Video with sound gets a linked audio clip unless `WithLinkedAudio` is false. Returns the clip ID |
| `AddText(track, start, duration, text)` | Adds a text clip |
| `RemoveClip(id)`, `MoveClip(id, start)`, `TrimClip(id, in, out)` | Remove, move or retrim one clip. Moving or lengthening overwrites what it lands on. Linked partners aren't changed |
| `SetClipProperty(id, name, value)` | Sets a numeric property: `Volume`, `FadeInSeconds`, `FadeOutSeconds`, `CrossfadeSeconds`, `TransitionSeconds`, `Zoom`, `FocalX`, `FocalY`, `PositionX`, `PositionY`, `FontSize`, `TextOpacity`, `LowEq`, `MidEq`, `HighEq`, `Room` |
| `SetClipText(id, text)` | Changes a text clip's text |
| `AddFocusKeyframe(id, sourceTime, x, y)` | Adds a reframing keyframe |
| `AddMarker(time, name)`, `RemoveMarker(id)` | Markers |
| `SetRange(in, out)` | Sets or clears the marked range |
| `SetPlayhead(seconds)` | Moves the playhead |
| `AddKeyframe(id, property, time, value, easing)`, `ClearKeyframes(id, property)` | Keyframes on any numeric property, in clip time. Easing is `Smooth`, `Linear`, `Hold`, `Bezier`, `EaseIn`, `EaseOut`, `Overshoot`, `Elastic` or `Bounce` (API 1.4; the last five since Sequence 0.10) |
| `AddEffect(id, effectId)`, `SetEffectValue(id, instanceId, parameter, value)` | Adds a built-in or plugin effect and returns its instance ID, then sets its parameters (API 1.4) |
| `RemoveEffect(id, instanceId)`, `RemoveTrack(index)` | Take an effect or a whole track away (API 1.7) |
| `SplitClip(id, time)` | Splits a clip and its linked partners, and returns the second half's ID (API 1.7) |
| `SetClipSetting(id, name, value)`, `SetTrackSetting(index, name, value)`, `SetProjectSetting(name, value)` | Sets any setting from text, such as `"Fill"`, `"true"`, `"#FFE14D"` or `"1.5"` (API 1.7) |

Track indexes follow the snapshot's `Tracks` list: video tracks first, top layer first, then audio tracks.

## Batch export

Sequence can export without opening a window, which suits scripts and scheduled jobs:

```
Sequence.exe --export <project.sequence or folder> [--out <folder>] [--preset <name>] [--format mp4|mov|webm|mp3|wav|flac|ogg] [--range] [--wav]
```

Each project is written as `<project name>.<format>` in `--out`, or next to the project. `--range` exports only the marked range when a project has one. `--wav` also writes the mixed sound as a WAV next to a video export, from the same render. Presets are `High quality`, `Balanced` (the default), `Smaller file`, `Fast export` and `Fastest`. The exit code is 0 when every project exported, 1 when any failed and 2 for bad arguments.

## Scripts

C# scripts reach the whole editor without building a plugin:

```
Sequence.exe --script export-all.csx "D:\Projects"
```

```csharp
foreach (string ProjectPath in ProjectsIn(Args[0]))
{
    await ExportAsync(Open(ProjectPath), Path.ChangeExtension(ProjectPath, ".mp4"));
    Print($"Exported {Path.GetFileName(ProjectPath)}");
}
```

Scripts get `Args`, `Print`, `ProjectsIn(folder)`, `Open(path)`, `SaveAsync(project, path)`, `ExportAsync(project, path, preset)` and `Presets`, with `Sequence.App.Models` and `Sequence.App.Services` already imported. Plugins > Run a C# script runs one inside the editor, where `Editor` is the open project's view model. Compile errors are printed with their line numbers and the exit code is 1.

## Compatibility

- Plugins built for API 1.0 to 1.7 still load: every member added since 1.0 has a default or is only used by plugins that ask for it.
- New members are added in minor versions. Removing or changing a member would raise the major version, and plugins that set `MaximumApiVersion` can opt out ahead of time.
- The UI smoke test loads the sample plugin, a broken DLL and a turned-off plugin on every run, and checks an edit that fails partway leaves the project unchanged.

## History

| API | Added |
|---|---|
| 1.8 | Beats, sound levels and waiting for background work on `IProjectAccess`; edit sessions respect locked tracks |
| 1.7 | Frames, moments, transcripts, commands, selection, import, save, open and export on `IProjectAccess`; splitting, removing tracks and effects, and any clip, track or project setting in edit sessions |
| 1.6 | `IAudioModel` and `IMaskModel` for your own models |
| 1.5 | `IAudioEffect` and `IAudioProcessor`; plugins unload when turned off |
| 1.4 | `IShaderEffect`, keyframes and effects in edit sessions and snapshots |
| 1.3 | `IPluginHost.Project` with snapshots and edit sessions, `MaximumApiVersion`, one load context per plugin, the plugin manager |
| 1.2 and earlier | Plugin identity, logging, exporters, importers, commands, effect descriptors and workspace descriptors |
