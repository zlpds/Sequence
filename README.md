# Sequence

Sequence is a local-first video and audio editor with no generative features, accounts, or cloud processing. It opens to a projects screen and keeps rendering on the machine, with a native Rust core and a streaming FFmpeg backend built for long projects.

The viewer and export draw every frame with the same Direct3D 11 compositor, so what you see while editing is what the export contains: every video track, blurred fills, dissolves, slides, stills and titles. Sources are decoded on the GPU when the codec allows it, and the decoded frames stay on the graphics card all the way to the screen.

Export is built around the quickest safe path. The Fastest preset copies untouched H.264 and HEVC video directly into MP4 or MOV instead of encoding it again, and on cuts-only timelines from one camera it copies every whole group of frames and only re-encodes the few frames around each cut. Everything else is encoded with NVIDIA NVENC, Intel Quick Sync, AMD AMF, or a CPU fallback. Auto keeps small renders on the CPU and tests hardware encoders for larger frames. Exports go into a render queue (File > Render queue) and keep going while you edit, even after you close the project. They can be paused or cancelled, and anything interrupted when Sequence closes starts again the next time it opens.

The current Windows build has a multi-track timeline with linked video and audio, trimming, snapping, splitting, duplication, ripple delete, track locking, markers, in/out ranges, and undo. It also has a mixer with per-track faders, pan, mute, solo and meters, adjustable audio crossfades, styled text clips, three-band EQ, high- and low-pass filters, a noise gate, compressor, limiter, room effect, fades, dissolves, and slide transitions. It opens in a dark theme, and Midnight and Light are under View > Theme.

Every project shows up on the projects screen with a thumbnail, its length and its shape. The thumbnail is the first shot on the timeline unless you give the project a cover image, which is handy for planning a video before any footage exists. The gear next to a project's name opens its settings, both on that screen and in the editor's title bar. New projects are saved to Documents\Sequence Projects the moment you create them.

Edits are autosaved every 30 seconds to a separate copy, so the project file only changes when you save. If Sequence closes before you save, that project's card says "Unsaved changes" and opening it asks whether to restore the autosave or go back to the last save. Leaving a project with unsaved edits asks first. Missing media can be relinked from the media panel or File menu, and unused media can be cleared without touching files on disk.

Playback keeps decoders warm for each file and starts decoding the next clip before the playhead reaches the cut, so cuts land on the right frame. Decoded frames are cached, so scrubbing backwards doesn't decode the same stretch twice. Thumbnails and waveforms are made at low priority and one at a time while playing. For heavy footage, Project settings has a preview quality setting and proxies, which are small copies of tall videos made in the background for the viewer to use. Export always uses the originals. The sound from video files comes from a small cached audio copy so the whole file isn't decoded twice.

Turning a wide video into a short takes two steps. Pick Vertical short from the format menu above the viewer, and choose whether clips crop to fill, sit over a blurred copy of themselves, or keep black bars. Then drag any clip in the viewer to keep the subject in shot. Keyframes let the frame pan across a shot while it plays, and the safe zone overlay shades the parts that app buttons and captions usually cover. The export uses the same framing maths as the viewer, so what you line up is what you get.

Sequence is split into replaceable layers instead of one large editor executable. The WPF shell, project format, C# plugin SDK, Rust media core, and codec backend have narrow boundaries. Plugins can register exporters, effects, importers, commands, and workspace descriptors, and since API 1.3 they can read and edit the timeline as a single undo step. Plugins > Manage plugins shows each plugin's state, turns plugins on or off, and a plugin that crashes is turned off without taking the editor down. [docs/PLUGIN_API.md](docs/PLUGIN_API.md) has the details, and `samples/RoughCutPlugin` builds a rough cut from your markers.

The timeline toolbar has a search box (Ctrl+F) that steps through clips, text and markers that match. File > Export marked range exports just the in/out range, Export selected clip exports one clip with its linked sound, and the export settings can save the mix as a WAV next to the video from the same render. Every setting the export will use is listed before you pick where to save.

Sequence can also export without opening a window:

```powershell
Sequence.exe --export "D:\Projects" --out "D:\Renders" --preset Fastest
```

That exports every project in the folder. `--range`, `--wav` and `--format` work the same way as in the app, and the exit code says whether everything finished. The project file format is described in [docs/PROJECT_FORMAT.md](docs/PROJECT_FORMAT.md).

## Run a build

Open `builds/Sequence/Sequence.exe` after running:

```powershell
Build.cmd
```

The script builds the Rust media core, publishes a ReadyToRun self-contained Windows app, bundles FFmpeg, and creates `builds/SequenceSetup.exe` when Inno Setup is installed.

The installer always adds Sequence to the Start menu and offers a desktop shortcut. Installed copies check GitHub Releases when they open. Updates can also be checked from Help or with Ctrl+U, and each downloaded installer is checked against GitHub's SHA-256 digest before it runs. Clicking Update now closes Sequence, installs the new version in place and opens it again, and the downloaded installer is deleted on the next launch.

## Release an update

Use a three-part version and push a matching tag:

```powershell
git tag v0.2.0
git push origin v0.2.0
```

The release workflow builds the installer and portable ZIP, then publishes them to GitHub Releases. The tag controls the version shown by the app and installer. See [docs/UPDATING.md](docs/UPDATING.md) for the full release checklist.

## Shortcuts

| Keys | Action |
|---|---|
| Space, K, L | Play or pause, pause, play |
| Left / Right | One frame back or forward (Shift for one second) |
| Up / Down | Previous or next edit point |
| Ctrl+B or Ctrl+K | Split at the playhead |
| Ctrl+D | Duplicate the selected clip and linked audio |
| Shift+D, Ctrl+Shift+D | Apply a dissolve, apply an audio crossfade |
| Del, Shift+Del | Delete, ripple delete |
| M, Shift+M | Add a marker, jump to the next marker |
| I, O, Alt+X | Set range in, set range out, clear the range |
| Alt+drag | Move one half of a linked clip on its own |
| N | Snapping on or off |
| Ctrl+wheel, +, -, Shift+Z | Zoom the timeline, zoom to fit |
| Ctrl+Z, Ctrl+Shift+Z | Undo, redo |
| Ctrl+T, Ctrl+I, Ctrl+M | Add text, import, export |

## Develop

```powershell
dotnet run --project src/Sequence.App
dotnet run --project tests/Sequence.Smoke -- C:\tools\ffmpeg.exe
dotnet run --project tests/Sequence.Bench -- --baseline tests/Sequence.Bench/baseline.json
cargo test
```

FFmpeg has to be on PATH for thumbnails, waveforms and export when running from source. Built copies use the one in `tools`. The viewer and export both draw through the Direct3D 11 compositor in `src/Sequence.App/Engine`, which needs the FFmpeg libraries that `Build.cmd` downloads into `builds/cache/flyleaf-ffmpeg`. The benchmark makes its own 1080p60 test video, plays across two cuts and scrubs both ways, three times each, scrolls and drags on a 600-clip timeline, measures idle CPU, times two exports, and writes `bench-results.json`. With `--baseline` it fails if any result is more than 10% worse than the baseline, plus one frame of slack for timings. The baseline in the repo comes from the main dev machine, so compare against your own run on other hardware. Architecture is in [docs/PLANNING.md](docs/PLANNING.md) and the plan for what comes next is in [docs/ROADMAP.md](docs/ROADMAP.md). Plugin assemblies implementing `ISequencePlugin` can be placed in the built app's `plugins` folder.

