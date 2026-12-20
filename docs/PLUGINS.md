# Writing a plugin

Plugins are ordinary .NET 10 class libraries. Plugins already built for .NET 8 still load without a rebuild. A plugin can add commands, exporters, importers, picture effects written in HLSL, and sound effects that run in the mixer. It can also read and edit the open project as a single undo step.

This guide builds a small command that drops a marker on every cut. [PLUGIN_API.md](PLUGIN_API.md) is the full reference.

## What you need

- Sequence installed, either from the installer or the portable ZIP
- The [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Any editor. Visual Studio, Rider and VS Code all work

You don't need the Sequence source. The SDK, `Sequence.PluginSdk.dll`, ships next to `Sequence.exe`.

## 1. Create the project

```powershell
dotnet new classlib -n MarkTheCuts -f net10.0
cd MarkTheCuts
del Class1.cs
```

## 2. Reference the SDK

Replace `MarkTheCuts.csproj` with this:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <SequenceFolder>$(LOCALAPPDATA)\Programs\Sequence</SequenceFolder>
    <PluginsFolder>$(SequenceFolder)\plugins</PluginsFolder>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="Sequence.PluginSdk">
      <HintPath>$(SequenceFolder)\Sequence.PluginSdk.dll</HintPath>
      <Private>false</Private>
    </Reference>
  </ItemGroup>
  <Target Name="CopyToSequence" AfterTargets="Build">
    <Copy SourceFiles="$(TargetPath)" DestinationFolder="$(PluginsFolder)" />
  </Target>
</Project>
```

`SequenceFolder` is where the installer puts Sequence. Change it if you use the portable ZIP. `Private` set to false keeps the SDK out of your build output, so your plugin always uses the copy that ships with Sequence. The `CopyToSequence` step puts the built DLL straight into Sequence's `plugins` folder.

If you're building inside the Sequence repo, reference the SDK project instead, the way the samples do:

```xml
<ProjectReference Include="..\..\src\Sequence.PluginSdk\Sequence.PluginSdk.csproj" Private="false" ExcludeAssets="runtime" />
```

## 3. Write the plugin

Create `MarkTheCuts.cs`:

```csharp
using Sequence.PluginSdk;

namespace MarkTheCuts;

public sealed class MarkTheCuts : ISequencePlugin, IEditorCommand
{
    private IPluginHost? Host;

    public string Name => "Mark the cuts";
    public Version Version => new(1, 0);
    public string Author => "You";
    public Version MinimumApiVersion => new(1, 3);

    public string Id => "example.mark-the-cuts";
    public string DisplayName => "Mark the cuts";
    public string Category => "Examples";

    public void Initialize(IPluginHost Host)
    {
        this.Host = Host;
        Host.RegisterCommand(this);
    }

    public Task ExecuteAsync(IReadOnlyDictionary<string, string> Context, CancellationToken CancellationToken)
    {
        ProjectSnapshot Project = Host!.Project.Read();
        IEnumerable<double> Cuts = Project.Tracks
            .Where(Track => Track.Kind == "Video")
            .SelectMany(Track => Track.Clips)
            .Select(Clip => Clip.Start)
            .Where(Start => Start > 0)
            .Distinct();

        Host.Project.Edit("Marked the cuts", Editor =>
        {
            foreach (double Cut in Cuts)
            {
                Editor.AddMarker(Cut, "Cut");
            }
        });
        return Task.CompletedTask;
    }
}
```

The class does two jobs. As an `ISequencePlugin` it gets one call to `Initialize` when Sequence loads it, and registers whatever it offers. As an `IEditorCommand` it shows up in the Plugins menu and runs when clicked.

`Project.Read()` gives you a snapshot of the project. Changing the snapshot does nothing. Changes go through `Project.Edit`, and everything inside one `Edit` call becomes one undo step. If the callback throws, all of it is rolled back.

## 4. Build and load it

Close Sequence, then:

```powershell
dotnet build
```

Open Sequence and a project with a few clips on the timeline. Run **Plugins > Commands > Mark the cuts**. A marker appears at every cut, and **Ctrl+Z** takes them all away again.

Anything a plugin passes to `Host.WriteLog` shows up in the log at the bottom of **Plugins > Manage plugins**, which is handy for quick debugging.

**Plugins > Manage plugins** lists every plugin with its version and state, and has a button that opens the plugins folder. If a plugin fails to load, the reason is shown there.

## When things go wrong

- **The command isn't there.** Check that `MarkTheCuts.dll` is in the `plugins` folder and that Sequence was restarted. Manage plugins shows whether it loaded.
- **It says the API version doesn't match.** `MinimumApiVersion` is higher than the Sequence you're running. Update Sequence or lower it.
- **Sequence turned my plugin off.** A command that throws anything other than `ArgumentException`, `InvalidOperationException` or an I/O error gets its plugin turned off so the editor keeps running. Throw `InvalidOperationException` with a clear message for problems the user can fix. That message is shown without turning anything off.
- **Debugging.** Build in Debug, start Sequence, then attach your debugger to `Sequence.exe`. Breakpoints in your plugin work as usual.

Plugins run inside Sequence with the user's permissions. Only install plugins you trust, and tell your users the same.

Sequence is licensed under the [AGPL-3.0](../LICENSE). A plugin runs in the same process and uses the SDK's types, so if you distribute one, release its source under the AGPL-3.0 as well.

## Where to go next

| You want to | Start from |
|---|---|
| Edit the timeline | [Reading and editing the project](PLUGIN_API.md#reading-and-editing-the-project-api-13) and [`samples/RoughCutPlugin`](../samples/RoughCutPlugin), which builds a rough cut from your markers |
| Add a picture effect | [Shader effects](PLUGIN_API.md#shader-effects-api-14) and [`samples/DuotonePlugin`](../samples/DuotonePlugin) |
| Add a sound effect | [Sound effects](PLUGIN_API.md#sound-effects-api-15) |
| Use your own model for object masks or voice isolation | [Your own models](PLUGIN_API.md#your-own-models-api-16) |
| Let ChatGPT, Claude or another AI app work in Sequence | [Connecting an AI app](PLUGIN_API.md#connecting-an-ai-app-mcp) and [`plugins/McpServer`](../plugins/McpServer) |
| Write a new export format | `IProjectExporter` in [What a plugin can register](PLUGIN_API.md#what-a-plugin-can-register) |
| Automate without a plugin | [Scripts](PLUGIN_API.md#scripts) and [batch export](PLUGIN_API.md#batch-export) |
