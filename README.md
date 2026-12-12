# Sequence

Sequence is a local-first video and audio editor with no generative features, accounts, or cloud processing. It opens to a projects screen and keeps rendering on the machine, with a native Rust core and a streaming FFmpeg backend built for long projects.

The viewer and export draw every frame with the same Direct3D 11 compositor, so what you see while editing is what the export contains: every video track, blurred fills, dissolves, slides, stills and titles. Sources are decoded on the GPU when the codec allows it, and the decoded frames stay on the graphics card all the way to the screen.

Export is built around the quickest safe path. The Fastest preset copies untouched H.264 and HEVC video directly into MP4 or MOV instead of encoding it again, and on cuts-only timelines from one camera it copies every whole group of frames and only re-encodes the few frames around each cut. Everything else is encoded with NVIDIA NVENC, Intel Quick Sync, AMD AMF, or a CPU fallback. Auto keeps small renders on the CPU and tests hardware encoders for larger frames. Exports go into a render queue (File > Render queue) and keep going while you edit, even after you close the project. They can be paused or cancelled, and anything interrupted when Sequence closes starts again the next time it opens.

The current Windows build has a multi-track timeline with linked video and audio, trimming, snapping, splitting, duplication, ripple delete, track locking, markers, in/out ranges, and undo. It opens in a dark theme, and Midnight and Light are under View > Theme or in Settings.

Every clip can carry a stack of effects: color correction with lift, gamma, gain and curves, LUTs, blur, glow, sharpen, grain, vignette, distortion, chromatic aberration and chroma key. Masks are drawn in the viewer and can follow a tracked point, clips blend into the tracks below with the usual blend modes, and the track above can be used as an alpha or luma matte. Stabilize smooths out a shaky shot. Scopes (Ctrl+Shift+W) show the waveform, RGB parade, vectorscope, histogram and the sound's spectrum. Projects can be graded and exported in Rec. 2020 PQ or HLG at 10 bits.

Anything with a number can be keyframed, and the graph editor (Shift+F3) shapes the easing with Bézier handles. Layers can be parented to each other or to a null, driven by small expressions such as `wiggle(2, 0.05)`, moved along curved paths and given motion blur. Text has tracking, leading, gradient fills, a second stroke, shadows and reveals by character, word or line. Shapes, caption tracks with SRT, VTT and ASS import and export, and templates with editable text round it out.

Sound goes through one mixer for both preview and export. Tracks feed buses through sends, the master has its own effects, and every clip can have EQ, filters, a gate, compressor, limiter, reverb, a parametric EQ, a de-esser, noise reduction or a VST3 effect. VST3 plugins run in a separate process, so one that crashes doesn't take Sequence with it. Volume can be drawn as an envelope right on the clip, each fade picks its own curve, speed changes keep their pitch, and an export can be normalized to a loudness target such as -14 LUFS. Ctrl+Shift+R records a voiceover onto a new track.

Every project shows up on the projects screen with a thumbnail, its length and its shape. The thumbnail is the first shot on the timeline unless you give the project a cover image, which is handy for planning a video before any footage exists. The sliders next to a project's name open its settings, both on that screen and in the editor's title bar. The gear at the top left (Ctrl+,) opens Settings for the whole program, such as theme, shortcuts, updates, memory and Discord, without opening a project, and the version you're running is shown next to the update button. If video won't show on your computer, Settings has a compatibility mode that draws on the processor instead of the graphics card. New projects are saved to Documents\Sequence Projects the moment you create them.

Edits are autosaved every 30 seconds to a separate copy, so the project file only changes when you save. If Sequence closes before you save, that project's card says "Unsaved changes" and opening it asks whether to restore the autosave or go back to the last save. Leaving a project with unsaved edits asks first. Missing media can be relinked from the media panel or File menu, and unused media can be cleared without touching files on disk.

Playback keeps decoders warm for each file and starts decoding the next clip before the playhead reaches the cut, so cuts land on the right frame. Decoded frames are cached, so scrubbing backwards doesn't decode the same stretch twice. Thumbnails and waveforms are made at low priority and one at a time while playing. For heavy footage, Project settings has a preview quality setting and proxies, which are small copies of tall videos made in the background for the viewer to use. Export always uses the originals. Sound is decoded once into a cache that preview and export both read.

Turning a wide video into a short takes two steps. Pick Vertical short from the format menu above the viewer, and choose whether clips crop to fill, sit over a blurred copy of themselves, or keep black bars. Then drag any clip in the viewer to keep the subject in shot. Keyframes let the frame pan across a shot while it plays, and the safe zone overlay shades the parts that app buttons and captions usually cover. The export uses the same framing maths as the viewer, so what you line up is what you get.

Sequence is split into replaceable layers instead of one large editor executable. The WPF shell, project format, C# plugin SDK, Rust media core, and codec backend have narrow boundaries. Plugins can register exporters, importers, commands, workspace descriptors, picture effects written as HLSL shaders and sound effects that run in the mixer, and they can read and edit the timeline as a single undo step. Plugins > Manage plugins shows each plugin's state and turns plugins on or off without a restart, and a plugin that crashes is turned off without taking the editor down. [docs/PLUGIN_API.md](docs/PLUGIN_API.md) has the details. `samples/RoughCutPlugin` builds a rough cut from your markers and `samples/DuotonePlugin` is a shader effect.

Editing goes as deep as a full editor: insert and overwrite from a source viewer with its own in and out, lift and extract, roll, slip and slide, ripple trims, a magnetic timeline, multi-select, copy and paste, speed changes, reverse, freeze frames and speed ramps, and keyframes on opacity, scale, rotation, position, volume and EQ. With several clips selected the inspector changes all of them, and its number fields take `+10` or `*2`. A project can hold several timelines, selections nest into compound clips, adjustment layers move or fade everything under them, and tracks can be grouped.

Every save keeps the previous file as a backup and the undo history is saved with autosave, so reopening after a crash brings back both. File > Collect project and media packs a project and everything it uses into a folder or zip that opens on another computer.

The timeline toolbar has a search box (Ctrl+F) that steps through clips, text and markers that match, on whichever timeline holds them. File > Import from another project brings in its media and timelines, and project settings can be saved as a preset that shows up under New project. Select a few angles of the same scene and Sync selected clips by sound lines them up by their audio.

Right-click a video in Explorer and pick Edit in Sequence to open it without a project: mark an in and out, then save the trim without re-encoding or start a project from it. File > Export marked range exports just the in/out range, Export selected clip exports one clip with its linked sound, and the export settings can save the mix as a WAV next to the video from the same render. With the Fastest preset, stretches of H.264 that the edit leaves untouched are copied rather than re-encoded, so only titles, transitions, effects and speed changes cost encoding time. Every setting the export will use is listed before you pick where to save.

Sequence can also export without opening a window:

```powershell
Sequence.exe --export "D:\Projects" --out "D:\Renders" --preset Fastest
```

That exports every project in the folder. `--range`, `--wav` and `--format` work the same way as in the app, and the exit code says whether everything finished. For anything more involved, `Sequence.exe --script file.csx` runs a C# script against the same project and export code, and File > Run a C# script runs one inside the editor. The project file format is described in [docs/PROJECT_FORMAT.md](docs/PROJECT_FORMAT.md).

## Run a build

Open `builds/Sequence/Sequence.exe` after running:

```powershell
Build.cmd
```

The script builds the Rust media core, publishes a ReadyToRun self-contained Windows app, bundles FFmpeg, and creates `builds/SequenceSetup.exe` when Inno Setup is installed.

The installer always adds Sequence to the Start menu and offers a desktop shortcut. Installed copies check GitHub Releases when they open. Updates can also be checked from Help or with Ctrl+U, and each downloaded installer is checked against GitHub's SHA-256 digest before it runs. Clicking Update now shows the download's progress, can be cancelled until the installer is verified, then closes Sequence while the installer shows its own progress, and opens the new version when it's done, and the downloaded installer is deleted on the next launch.

## Release an update

Use a three-part version and push a matching tag:

```powershell
git tag v0.2.0
git push origin v0.2.0
```

The release workflow builds the installer and portable ZIP, then publishes them to GitHub Releases. The tag controls the version shown by the app and installer. See [docs/UPDATING.md](docs/UPDATING.md) for the full release checklist.

## Shortcuts

These are the Sequence layout. Edit > Keyboard shortcuts (Ctrl+Alt+K) rebinds any of them or switches to a Premiere Pro or DaVinci Resolve layout, and Ctrl+Shift+P finds any command by name. Ctrl+, opens Settings.

| Keys | Action |
|---|---|
| Space, J, K, L | Play or pause, play backwards, stop, play (J and L speed up each press) |
| Left / Right | One frame back or forward (Shift for one second) |
| Up / Down | Previous or next edit point |
| Ctrl+B or Ctrl+K | Split at the playhead |
| Ctrl+C, Ctrl+X, Ctrl+V, Ctrl+Shift+V | Copy, cut, paste, paste and push the rest along |
| Ctrl+D | Duplicate the selection |
| Ctrl+A, click, Ctrl+click, Shift+click, drag on empty space | Select clips |
| Del, Shift+Del | Delete, ripple delete |
| Q, W, E | Trim the start or end to the playhead and close the gap, roll the nearest cut to the playhead |
| Alt+Left / Right | Move the selection a frame |
| Ctrl+Alt+Left / Right, Alt+Shift+Left / Right | Slip, slide a frame |
| Ctrl+Left / Right, Ctrl+Shift+Left / Right | Trim the end, trim the start a frame |
| Ctrl-drag an edge, Shift-drag an edge | Roll the cut, ripple trim |
| Ctrl-drag a clip, Ctrl+Shift-drag a clip | Slip, slide |
| Shift+2, Shift+3 | Source viewer, timeline in the viewer |
| I, O | Set the range (or the source's in and out in the source viewer) |
| comma, full stop | Insert or overwrite the source at the playhead |
| ; and ' | Lift or extract the marked range |
| Alt+M, N | Magnetic timeline on or off, snapping on or off |
| Ctrl+R, Shift+F | Play the clip backwards, add a freeze frame |
| Alt+G, Ctrl+Enter, Ctrl+Alt+G | Nest the selection into a compound clip, open it, break it apart |
| M, Shift+M | Add a marker, jump to the next marker |
| Shift+D, Ctrl+Shift+D | Apply a dissolve, apply an audio crossfade |
| Alt+drag | Move one half of a linked clip on its own |
| Ctrl+wheel, =, -, Shift+Z | Zoom the timeline, zoom to fit |
| Ctrl+Z, Ctrl+Shift+Z | Undo, redo |
| Ctrl+S, Ctrl+Alt+S | Save, save a numbered version |
| Ctrl+T, Ctrl+I, Ctrl+M | Add text, import, export |
| Shift+F3, Ctrl+Shift+W | Graph editor, scopes |
| Ctrl+Shift+O, Ctrl+Shift+R | Quick open a video, record a voiceover |

## Develop

```powershell
dotnet run --project src/Sequence.App
dotnet run --project tests/Sequence.Smoke -- C:\tools\ffmpeg.exe
dotnet publish tests/Sequence.Bench -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o bench
bench/Sequence.Bench.exe --baseline tests/Sequence.Bench/baseline.json
cargo test
```

Building the app also builds the Rust media core with `cargo build --release`, so Rust has to be installed. FFmpeg has to be on PATH for thumbnails, waveforms and export when running from source. Built copies use the one in `tools`. The viewer and export both draw through the Direct3D 11 compositor in `src/Sequence.App/Engine`, which needs the FFmpeg libraries that `Build.cmd` downloads into `builds/cache/flyleaf-ffmpeg`. The benchmark makes its own 1080p60 test video, plays across two cuts and scrubs both ways, three times each, plays through every kind of cut (dissolves, slides, stills, titles, shapes and effects) and reports any stall, scrolls, drags and edits on a 600-clip timeline, measures idle CPU, times three exports, a 1080p effect stack and a minute of mixing, and writes `bench-results.json`. Publish it ReadyToRun as above so it measures what users run. With `--baseline` it fails if any result is more than 10% worse than the baseline, plus one frame of slack for timings. The baseline in the repo comes from the main dev machine, so compare against your own run on other hardware. Architecture is in [docs/PLANNING.md](docs/PLANNING.md) and the plan for what comes next is in [docs/ROADMAP.md](docs/ROADMAP.md). Plugin assemblies implementing `ISequencePlugin` can be placed in the built app's `plugins` folder.

