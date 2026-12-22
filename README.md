<h1 align="center">Sequence</h1>

<p align="center">
  A local-first video and audio editor for Windows. No accounts, no cloud, no generative features.<br>
  Everything renders on your own machine.
</p>

<p align="center">
  <a href="https://github.com/zlpds/Sequence/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/zlpds/Sequence?label=release"></a>
  <a href="https://github.com/zlpds/Sequence/actions/workflows/tests.yml"><img alt="Tests" src="https://github.com/zlpds/Sequence/actions/workflows/tests.yml/badge.svg"></a>
  <img alt="Windows 10 and 11, x64" src="https://img.shields.io/badge/platform-Windows%20x64-blue">
  <a href="LICENSE"><img alt="License: AGPL-3.0" src="https://img.shields.io/badge/license-AGPL--3.0-blue"></a>
</p>

<p align="center">
  <a href="https://github.com/zlpds/Sequence/releases/latest/download/SequenceSetup.exe"><b>Download the installer</b></a>
  ·
  <a href="https://github.com/zlpds/Sequence/releases/latest">Portable ZIP</a>
  ·
  <a href="docs/QUICKSTART.md">Quickstart</a>
  ·
  <a href="https://github.com/zlpds/Sequence/wiki">Wiki</a>
</p>

![The Sequence editor with a title over a still, two video tracks and two audio tracks](docs/images/editor.png)

Sequence has a native Rust core and a streaming FFmpeg backend, and it's built to stay quick on long projects. The viewer and the export draw every frame with the same Direct3D 11 compositor, so the preview matches the export: every track, effect, transition and title. Footage is decoded on the GPU when the codec allows it and stays on the graphics card all the way to the screen.

## Features

### Editing

- Multi-track timeline with linked video and audio, snapping, a magnetic mode, markers, in/out ranges and full undo
- 21 transitions you can lengthen by dragging on the cut: dissolves, wipes, iris, clock wipe, pushes, slides, zoom, whip pans, blur, glitch and dips to black or white
- Insert, overwrite, replace, fit to fill, place on top, append and ripple overwrite from a source viewer, onto the tracks you pick
- Match frame, paste attributes, select forward and backward, swap clips by dragging, lift and extract, roll, slip, slide and ripple trims, and dynamic trimming with J, K and L
- Multicam clips with every angle in the viewer: press 1 to 9 to cut between angles while it plays
- Speed changes, reverse, freeze frames, speed ramps and optical flow slow motion
- Cut a flattened video back into shots at its scene changes, render heavy clips in place, and a render cache that keeps heavy sections ready to play
- Several timelines per project, compound clips, adjustment layers and track groups
- Bins in the media pool, colour labels, favourites, searchable notes, subclips and a list view with sortable columns
- Bring timelines over from Premiere Pro, DaVinci Resolve and Final Cut (FCP7 XML, FCPXML, EDL and OpenTimelineIO), and send them back as XML, EDL or OTIO
- Transcribe speech on your own computer (or translate it into English), cut by deleting words, remove pauses and turn the transcript into captions that light up each word as it's said
- Remove the silences from a clip in one click, and find the beats in a song so clips and the playhead snap to them
- Sync clips by their sound, search the timeline with Ctrl+F, find footage by what's said in it, and rebind every shortcut (Premiere Pro and DaVinci Resolve layouts included)

### Picture

- Per-clip effect stacks: lift/gamma/gain and curves, LUTs, blur, glow, sharpen, grain, vignette, distortion, chromatic aberration, chroma key
- Stylized looks: directional and zoom blur, twirl, mirror, kaleidoscope, tiles, pixelate, camera shake, glitch, VHS, halftone, edges, light leak, letterbox, posterize and invert
- Masks drawn in the viewer that can follow a tracked point, object masks you make by clicking the subject, blend modes, and alpha or luma mattes from the track above
- A gallery of stills to compare against with a wipe, copy grades from or match other shots to
- Stabilize, deflicker and denoise, plus scopes (waveform, RGB parade, vectorscope, histogram, spectrum)
- Rec. 2020 PQ and HLG grading and export at 10 bits

### Motion and titles

- Keyframe anything with a number, with snapping to keyframes on the timeline and in the graph. Each setting shows whether it's animated and whether the playhead sits on a key, and [ and ] jump between keys
- Drag, retime and re-ease keyframes right on the timeline, with a row for each animated setting
- A graph editor that shows several curves at once, with Bézier handles, box select, frame snapping and nine kinds of easing including overshoot, elastic and bounce
- Resize and rotate images, video and titles by dragging handles in the viewer
- Parenting, nulls, expressions like `wiggle(2, 0.05)`, motion paths and motion blur
- Text with tracking, leading, gradient fills, two strokes and shadows, and animations that bring it in and take it out by character, word or line: typewriter, pop, rise, fade, drop, slide, bounce, stamp, flicker and a looping wave
- An effects library next to the media pool: drag any effect, transition or text animation onto a clip
- Shapes, caption tracks (SRT, VTT and ASS in and out) and templates with editable text

### Sound

- One mixer for preview and export, with buses, sends and master effects
- EQ, filters, gate, compressor, limiter, reverb, parametric EQ, de-esser and noise reduction on any clip
- Voice isolation, a dialogue leveller and music that ducks under speech by itself
- Bounce a track to a new file, and record ADR takes over a marked line
- VST3 effects, hosted in a separate process so a crashing plugin can't take Sequence down
- Volume envelopes on the clip, pitch-preserving speed changes, loudness normalization (e.g. -14 LUFS) and voiceover recording
- Text to speech with the voices built into Windows, offline: type a line or have your titles and captions read aloud

### Export

- The Fastest preset copies untouched H.264 and HEVC instead of re-encoding it, and on cuts-only edits it only re-encodes the frames around each cut
- Hardware encoding with NVIDIA NVENC, Intel Quick Sync and AMD AMF, with a CPU fallback
- Decoding and encoding are split between the processor and the graphics card, so a GPU export of 1080p H.264 footage runs about 40% faster than with both on the card
- H.264, HEVC, AV1, VP9, ProRes, DNxHR and PNG or TIFF sequences, with transparency where the format can carry it
- A render queue that keeps going while you edit, survives closing the project and picks up after a restart
- One-step vertical shorts: pick the format, drag to reframe, keyframe pans, with a safe-zone overlay

### Projects you won't lose

- Autosave every 30 seconds to a separate copy, with crash recovery that brings back your undo history
- Errors are caught where possible so you keep working, and a crash report (with your hardware, if you want) goes to GitHub issues in one click, no account needed
- A ten-second playback test on first launch that tunes preview quality to your computer
- A backup of the previous file on every save
- Recent projects in File > Open recent and the taskbar jump list, and a project double-clicked in Explorer opens in the window you already have
- Relink missing media, and collect a project with everything it uses into a folder or zip

### Open to extend

- A C# plugin SDK for commands, exporters, importers, HLSL shader effects, audio effects, and your own models for object masks and voice isolation. See [Plugins](docs/PLUGINS.md)
- An AI app connector (MCP) so ChatGPT, Claude, Codex and other AI apps can watch and listen to your footage, cut it, title it and check the result when you ask them, on this computer only. Nothing AI is built in, and like voice isolation and speech to text it can be left out at install or removed later
- Batch export from the command line and C# scripts against the same project and export code. See [Command line](docs/PLUGIN_API.md#batch-export)
- A documented project format. See [docs/PROJECT_FORMAT.md](docs/PROJECT_FORMAT.md)

<p align="center">
  <img src="docs/images/graph-editor.png" width="49%" alt="The graph editor showing opacity, rotation and scale curves with Bézier, elastic and overshoot easing">
  <img src="docs/images/export-settings.png" width="32%" alt="Export settings with codec, encoder and loudness options">
</p>

## Getting started

1. Download [SequenceSetup.exe](https://github.com/zlpds/Sequence/releases/latest/download/SequenceSetup.exe) and run it. It installs for your user only and doesn't need admin rights, and lets you untick any extras you don't want.
2. Open Sequence and click **New project**.
3. Drag some footage into the media panel, then onto the timeline.
4. Press **Ctrl+M** to export.

The [quickstart](docs/QUICKSTART.md) walks through a first edit in more detail, and [docs/SHORTCUTS.md](docs/SHORTCUTS.md) lists the default keys. Press **F1** in Sequence for a one-page [shortcut sheet](docs/images/shortcuts-sequence.png), and see the [wiki](https://github.com/zlpds/Sequence/wiki) for guides with pictures. Installed copies check GitHub Releases every few minutes and say so next to the version number when a newer one is out.

## Documentation

| Page | Covers |
|---|---|
| [Quickstart](docs/QUICKSTART.md) | Install, first edit, export |
| [Keyboard shortcuts](docs/SHORTCUTS.md) | The default layout |
| [Writing a plugin](docs/PLUGINS.md) | A first plugin, step by step |
| [Plugin API reference](docs/PLUGIN_API.md) | Everything the SDK offers, plus batch export and scripts |
| [Project format](docs/PROJECT_FORMAT.md) | What's inside a `.sequence` file |
| [Architecture](docs/PLANNING.md) | How the layers fit together |
| [Roadmap](docs/ROADMAP.md) | What's done and what comes next |
| [Profiling](docs/PROFILING.md) | How performance is measured |
| [Wiki](https://github.com/zlpds/Sequence/wiki) | Guides and troubleshooting |

## Building from source

You need Windows 10 or 11 (x64), the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Rust](https://rustup.rs). [Inno Setup](https://jrsoftware.org/isinfo.php) is optional and only needed for the installer.

```powershell
git clone https://github.com/zlpds/Sequence.git
cd Sequence
.\Build.cmd
```

`Build.cmd` builds the Rust media core, downloads FFmpeg, publishes a self-contained ReadyToRun app to `builds/Sequence/Sequence.exe`, and creates `builds/SequenceSetup.exe` when Inno Setup is installed.

For day-to-day work:

```powershell
dotnet run --project src/Sequence.App
cargo test
dotnet run --project tests/Sequence.Smoke -- C:\tools\ffmpeg.exe
```

Running from source needs FFmpeg on PATH for thumbnails, waveforms and export, and the FFmpeg libraries that `Build.cmd` puts in `builds/cache/flyleaf-ffmpeg` for the viewer.

<details>
<summary>Benchmarks</summary>

```powershell
dotnet publish tests/Sequence.Bench -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o bench
bench/Sequence.Bench.exe --baseline tests/Sequence.Bench/baseline.json
```

The benchmark makes its own 1080p60 test video and measures playback across cuts, scrubbing, timeline scroll and edits on 600 clips, idle CPU, three exports, a 1080p effect stack and a minute of mixing. With `--baseline` it fails when anything is more than 10% worse. The baseline in the repo comes from the main dev machine, so compare against your own run on other hardware.

</details>

### Project layout

| Path | What's there |
|---|---|
| `src/Sequence.App` | The WPF editor, compositor (`Engine`), mixer and services |
| `src/Sequence.PluginSdk` | The plugin contracts |
| `native` | The Rust media core |
| `samples` | Two example plugins |
| `tests` | Smoke test, UI smoke test and benchmark |
| `installer` | The Inno Setup script |

Releases are built by GitHub Actions from a version tag. [docs/UPDATING.md](docs/UPDATING.md) has the checklist.

## License

Sequence is free software under the [GNU Affero General Public License v3.0](LICENSE). If you distribute Sequence or anything built from it, or run a modified copy as a service, you have to release your source under the same license. Plugins run inside Sequence, so a plugin you distribute is covered too.

## Third-party software

Sequence bundles FFmpeg (LGPL/GPL) and uses Vortice, Flyleaf.FFmpeg.ABI and Roslyn (MIT). Details are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
