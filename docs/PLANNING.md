# Sequence planning

## Product direction

Sequence is a local-first video and audio editor for people who want direct tools without generative features, accounts, or cloud processing. The interface should feel made by a small team: warm, quick, readable, and willing to expose useful controls without becoming a cockpit.

The long-term goal is one editing shell with replaceable media engines, effects, importers, exporters, workspace panels, and automation plugins. Projects remain portable JSON documents with file references. Destructive source edits are never required.

## Experience principles

- Keep the familiar editor map: assets at the left, a large program monitor in the center, properties at the right, and the timeline across the bottom.
- Use a small token system for color, spacing, type, borders, and radii so new plugin surfaces look native to Sequence.
- Keep primary actions visible and name them plainly. Put advanced tuning in Project Settings instead of hiding it in export-only dialogs.
- Show format, aspect ratio, performance mode, and export quality before a long render starts.
- Preserve Windows resize, snap, drag, maximize, and keyboard behavior while drawing Sequence's own window chrome.
- Prefer calm density: compact editing controls, generous separation between work areas, and blue reserved for actions and selection.

## Performance position

Sequence should feel immediate on launch, remain responsive on hour-long timelines, and stream exports with bounded memory. Performance claims must be backed by repeatable fixtures rather than splash-screen language.

### Release targets

- Measure cold and warm startup from process creation to an interactive main window.
- Keep project loading proportional to project metadata rather than source-media duration.
- Virtualize timeline and media-bank elements so multi-hour projects do not create controls for off-screen clips.
- Decode, probe, proxy, cache, and render away from the UI thread with cancellation at every boundary.
- Keep preview caches bounded by explicit memory and disk budgets.
- Stream export frames and audio instead of materializing full sequences in memory.
- Benchmark CPU encoding and supported hardware encoders separately; never silently trade compatibility for speed.
- Add fixtures for 1, 4, 12, and 24-hour projects with thousands of edits and report startup, seek, memory, and export throughput.

The current build already avoids startup network calls, publishes ReadyToRun, invokes FFmpeg out of process for streaming renders, and keeps the native media boundary in Rust. Export can remux untouched H.264 or HEVC video without re-encoding, uses a smaller concat graph for simple cut timelines, probes NVIDIA NVENC, Intel Quick Sync, and AMD AMF before falling back to libx264, and exposes manual encoder and render-thread controls. Proxy generation, timeline virtualization, and render caching remain milestone work.

## Architecture

| Layer | Current owner | Boundary |
|---|---|---|
| Desktop shell | C# / WPF | Windows UI, project workflow, preview, timeline interaction |
| Plugin SDK | C# / .NET | Versioned interfaces for effects and exporters |
| Media core | Rust | Stable C ABI for performance-sensitive math, buffers, graphs, caching, and decoding work |
| Codec backend | FFmpeg | Mainstream media probing, decoding, filtering, encoding, and containers |
| Project format | JSON | Human-readable `.sequence` document with assets, clips, text, and settings |

The UI references only editor models and services. Native code is reached through a narrow adapter, and plugins reference `Sequence.PluginSdk` rather than the app. That lets the Rust core, FFmpeg command graph, and desktop UI evolve independently.

## First usable slice

- Import common video, audio, and image formats through a picker or drag and drop.
- Keep separate visual and sound banks.
- Preview supported media with playback and seeking.
- Add assets to a sequential timeline, select clips, remove clips, and split at the playhead.
- Apply clip volume, audio fades, three-band EQ, video fades, and dissolves.
- Add centered text layers with editable copy, font, size, start, and duration.
- Save and open portable `.sequence` project files.
- Export MP4, MOV, WebM, MP3, WAV, FLAC, and Ogg through FFmpeg.
- Choose high-quality, balanced, smaller-file, fast, or fastest export presets.
- Discover exporter and effect plugins from the app's `plugins` folder.
- Produce a self-contained Windows build and setup wizard in `builds`.

## Project format rules

The project schema gains a numeric format version before the first public beta. Additive fields receive safe defaults. Breaking migrations live in dedicated migrators and run against a copy before replacing a project. Asset paths can become relative when the source sits beside or beneath the project file.

## Plugin roadmap

### API 1.2 groundwork

The API 1.2 SDK exposes plugin identity and compatibility, host logging, effect descriptors, project exporters, prioritized media importers, editor commands with availability checks, and schema-driven workspace descriptors. Commands and exporters are reachable from the Plugins menu, importer extensions join the media picker, duplicate component IDs are rejected, and a plugin that fails during initialization has its partial registrations rolled back.

### Before third-party release

- Add capability declarations and a manifest separate from executable code.
- Isolate plugins in unloadable assembly contexts.
- Add API compatibility ranges and clear rejection messages.
- Define frame, audio-buffer, render-node, importer, panel, command, and project-extension contracts.
- Add per-plugin settings under the host-provided data path.
- Sign official plugins and show provenance without blocking local development.
- Move risky or native plugins into a worker process with explicit permissions.
- Publish templates, samples, API docs, and compatibility tests.

## Media-core roadmap

1. Replace duration guesses with FFprobe metadata cached by content identity.
2. Model edits as an immutable render graph shared by preview and export.
3. Add frame and waveform caches with bounded memory and disk budgets.
4. Decode ahead on worker threads and cancel stale preview requests.
5. Move resampling, waveform generation, EQ, mixing, and transitions into Rust nodes.
6. Add color management, proxies, background renders, and hardware decoding and filtering.
7. Keep FFmpeg behind a backend trait so platform media APIs or specialist codecs can be added later.

## Editor roadmap

### Platform workspace

The platform workspace starts with editable presets for 16:9 long-form video, 9:16 short-form video, 4:5 social feeds, square delivery, presentations, and 4K masters. Presets set canvas, frame rate, video bitrate, and audio bitrate together. The project keeps those values after applying a preset, and users can change every field afterward.

Project Settings is the canonical surface for resolution, computed aspect ratio, frame rate, color space, video bitrate, audio sample rate, audio bitrate, channel layout, encoder preference, render threads, and safe areas. The export workflow always opens a settings review before choosing the destination. Preview scaling, proxy policy, autosave, and background-render controls should appear only as their workers land.

### Milestone 1: dependable basics

- Marker naming and range-aware export.
- Accurate timeline-to-preview synchronization.
- Folder-based missing-media search and relinking.
- Text positioning, alignment, shadows, backgrounds, and simple keyframes.
- Export validation, progress percentage, cancellation, and useful FFmpeg errors.

### Milestone 2: serious audio work

- Sample-accurate cuts and fades.
- Record from an input device.
- Noise reduction, compressor, limiter, gate, parametric EQ, loudness meters, and normalization.
- Track routing, buses, effect chains, envelopes, and non-destructive spectral views.
- VST3 hosting in an isolated process after licensing and stability research.

### Milestone 3: extensible production

- Nested sequences, compound clips, adjustment layers, masks, and blend modes.
- Keyframe curves and reusable effect presets.
- Background proxy generation and render queue.
- Project packaging and collaborative interchange formats.
- Linux and macOS shells after the editor core no longer depends on WPF concepts.

## Quality gates

- Every release opens projects made by the previous stable release.
- Preview and export use equivalent render-graph parameters.
- Edits never alter source media.
- A failed plugin cannot corrupt a saved project.
- Long renders are cancellable and leave no partial file unless the user keeps it.
- Fixtures cover silent video, variable frame rate, unusual channel layouts, Unicode paths, missing files, and hour-long sources.
- Installer and portable builds are smoke-tested on a clean Windows user profile.

## Known limits of the current build

- The viewer plays the top picture layer through Windows media support, so dissolves, blurred fills of moving video, and see-through upper tracks only show up exactly in the export.
- EQ, cleanup, dynamics, and room effects are rendered in exports; preview currently plays the source audio with level, pan, fades, and crossfades.
- Zoom is fixed per clip. Only the focus point can be keyframed.
- Projects saved by the first sequential build don't open, because clip times are now stored as seconds on tracks.
- Phone footage with rotation metadata exports upright, but the viewer may show it sideways.
- Undo history lives in memory and is capped at 200 steps. Autosave recovery keeps the current project state, not the undo stack.

