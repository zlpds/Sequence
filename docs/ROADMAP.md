# Sequence roadmap

This is the working plan for turning Sequence from a capable cut-and-export editor into a full production tool. It covers twelve areas, P1 to P12. Each area has a short note on where the code stands today, then a table: what exists now, the first piece worth shipping, and how we'll know the item is done.

The order of work matters more than the order of the list, so the staging section comes first.

One rule runs through the whole thing: measure before replacing anything. FFmpeg stays for codecs and containers. A part of the pipeline gets rewritten only when a benchmark shows it's the bottleneck and shows the rewrite beats it.

## Where things stand

- **Preview and export are two different engines.** Since 0.4.0 the viewer plays the top video layer through a patched FlyleafLib (FFmpeg decoding with hardware acceleration, frames handed to WPF through a shared D3D surface), with a second player parked on the next clip's first frame. WPF's MediaElement is only a fallback when the FFmpeg libraries are missing. Export still builds an FFmpeg filter graph and runs the FFmpeg command-line tool, so dissolves, blurred fills of moving video, see-through upper tracks and audio effects only show up exactly in the export.
- **Audio preview** uses one MediaPlayer per track, playing a cached AAC copy of each source. Level, pan, fades and crossfades work. EQ, dynamics and the room effect are export-only.
- **The timeline** is a WPF Canvas holding one live element per clip. There's one selected clip at a time. Edits: split, trim, ripple delete, overwrite on drop, duplicate, linked audio and video, snapping, markers, in/out range and track locking.
- **Keyframes** exist only for the reframing focus point on video clips.
- **The Rust media core** is a stable C ABI with three small functions. It's the right home for the engine work below, but nothing heavy lives there yet.
- **Tests** are a smoke test (export, recovery, plugins, framing maths), a UI smoke test that renders every window and checks cuts, project format and updates, two Rust unit tests, and the playback benchmark in `tests/Sequence.Bench`.

### Baseline numbers

Measured on 2026-12-09 during the performance pass, on the main dev machine (16 logical cores), with 600 clips on the timeline where it applies. They're rough, but they're the starting line for P12.

| Measure | Before the pass | After |
|---|---|---|
| Idle CPU, editor open and paused | about 16% of one core | about 6% |
| Timeline scroll step | 7 ms | 0.13 ms |
| Timeline drag step | 0.13 ms | unchanged |
| Cuts-only export, 24 s of 1080p30 from a 1080p60 source, x264 veryfast | 8.6 s | 7.4 s |
| Multi-track export, same source, with a dissolve and a title | 8.2 s | 7.8 s |
| Plain FFmpeg encode of the same 24 s, for reference | 5.0 s | |

The gap between the 7.4 s export and the 5.0 s plain encode is the graph overhead that P1 and P10 should close.

## Staging

```
Stage 1  Ground work        P12.1-3, P2.1, P3.1-2, project format versioning
Stage 2  One engine         P1.1-5, then P10.1-2 and P10.5 on top of it
Stage 3  Editing depth      P2.2-5, P4.1, P4.5, P3.3, P9.2-3
Stage 4  Look and motion    P5, P7, P8, P4.2-4, P3.4
Stage 5  Sound              P6 (can start alongside Stage 2, see below)
Stage 6  Opening up         P11, P10.3-4, P9.4-5, P12.4
```

**Stage 1** is cheap, independent work that pays off right away and gives us the measurements Stage 2 needs. Done so far: project format versioning and the first cut of P12.1 (playback, scrub, scroll and idle CPU). Still open: drag and export numbers in the benchmark, P12.2-3, P2.1 and P3.2. P3.1 waits on a Discord application ID.

**Stage 2** is the critical path. Masks, color grading, motion graphics, real-time effects and true preview-to-export matching (P5, P7, P4, P10.5) all need a compositor that preview and export share. Building effects on the current split engines means building them twice.

**Stage 5** depends only on a real-time audio graph, not on the video compositor, so a second person could take it on in parallel with Stage 2.

**Stage 6** was meant to wait until the internal APIs stopped moving. It was pulled forward in 0.5.0, so the SDK is versioned carefully: API 1.3 only adds members, and plugins can cap the API version they accept.

Stage 6 status after 0.5.0:

| Item | State |
|---|---|
| P11.1 Wider SDK | First cut done. Snapshots and edit sessions over tracks, clips, text, focus keyframes, markers, range and playhead; the rough-cut sample works. Registering media processors and keyframes on other properties wait for P4.1 |
| P11.2 Shader effects | Not started. Needs the Stage 2 compositor to render anything |
| P11.3 Scripting and batch | Batch export done (`Sequence.exe --export`). A C# scripting host isn't built yet |
| P11.4 Plugin management | Done: manager window, on/off, API version ranges, one load context per plugin, crashing plugins turned off with a message. Unloading without a restart isn't possible yet |
| P11.5 Docs and compatibility | Done: PROJECT_FORMAT.md, PLUGIN_API.md and a pre-version project fixture checked on every run |
| P10.3 Full configuration | Partly done: every setting is listed before rendering. Codec, profile, bitrate mode and bit depth choices are still to come |
| P10.4 More outputs | Partly done: marked range export, selected clip export, and a WAV of the mix from the same render. Image sequences and transparent video are still to come |
| P9.4 Multicam and source monitor | Not started |
| P9.5 Templates and search | Search across clips, text and markers is done. Project presets and importing from other projects are still to come |
| P12.4 Comparisons | Blocked on Premiere Pro and VEGAS licenses |

## P1: Media engine

Today: FlyleafLib for preview with hardware decoding and exact-frame seeks, FFmpeg CLI for export, NVENC/Quick Sync/AMF encoding with a libx264 fallback, no frame cache. Cuts land within about 50 ms and scrubbing forward shows nearly every frame (see the benchmark baseline); scrubbing backward still re-decodes from the keyframe, about 270 ms to settle on 2-second GOPs, which is what P1.2's frame cache should fix. Thumbnails, waveforms and audio copies are made by FFmpeg on import workers.

The plan is to link FFmpeg's libraries into the Rust core (decode and demux only, to start), keep decoders alive per source, and composite on the GPU with Direct3D 11. Preview frames reach WPF through a shared D3D surface. Export reuses the same graph and hands finished frames to the encoder.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Zero-copy GPU frames | Decode with D3D11VA into textures that stay on the GPU through compositing and into NVENC/AMF/QSV | A 4K H.264 timeline with no effects plays with no CPU readback per frame (confirmed in a GPU trace) |
| 2 | Persistent decoders, caching, seeking | One decoder per source kept warm; a frame cache keyed by source and timestamp; stale requests cancelled on scrub | Scrubbing a 1080p H.264 file shows a frame within 50 ms (90th percentile) and stepping back one frame never re-decodes a whole GOP twice |
| 3 | Hardware acceleration | NVDEC/D3D11VA decode with a software fallback picked per source at open time | Every fixture in the compatibility set plays with hardware on and off, with identical frames within a set tolerance |
| 4 | Prioritized scheduling | One job scheduler with priorities: playback, then scrub, then export, then thumbnails and waveforms | Importing 50 files never drops a frame during playback |
| 5 | Adaptive quality and proxies | Preview resolution drops under load; optional proxies made in the background; disk and memory budgets in settings | 4K playback holds frame rate on a mid-range laptop with proxies on, and caches never exceed their budgets |

Open decision: compositing in Direct3D 11 directly or through wgpu. Direct3D 11 is the shorter road to D3D11VA and WPF interop, and the FlyleafLib bridge already proves the D3D11 to WPF path. wgpu would leave the door open for macOS and Linux shells later.

## P2: Timeline

Today: a Canvas with one element per clip and single selection. At 600 clips, dragging and scrolling are both fast after this pass. Thousands of clips will still cost memory and layout time.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Virtualized rendering | Draw clips in a custom element that only creates visuals for the visible time range | 10,000 clips across 20 tracks: scroll and zoom stay under 4 ms per step |
| 2 | Professional edits | Insert, lift and extract first, then roll, slip and slide trims, then three-point editing with source in/out | Each edit has a keyboard path, works on linked clips, and is covered by a smoke check |
| 3 | Nesting and structure | Multiple timelines per project, then nested sequences, compound clips, adjustment layers and track groups | A nested timeline exports the same as its contents flattened |
| 4 | Snapping, selection, trimming, zoom | Marquee and shift-click multi-select, snapping to the playhead and markers while trimming, frame-accurate trim nudging, magnetic mode as a toggle | Multi-select drag, trim and delete work across tracks with linked partners following |
| 5 | Speed and time | Constant speed and reverse first, then freeze frame, then speed ramps with frame blending, then full time remapping | Speed changes play correctly in preview (needs P1) and export, with pitch-corrected audio as an option |

## P3: Interface and workflow

Today: fixed keyboard shortcuts handled in one key handler, a single-clip inspector, drag to reframe and drag to move text in the viewer, and Dark, Midnight and Light themes.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Discord Rich Presence | Talk to Discord over its local IPC pipe, no SDK needed. Shows "Editing", "Exporting 43%" or idle, with elapsed time. Off by default; project names stay hidden unless switched on | Toggling it in settings connects and disconnects cleanly, and having Discord closed causes no errors or delays |
| 2 | Shortcuts, command search, macros | Move every action into a command table; shortcuts read from that table and save per user; add a command palette (Ctrl+Shift+P); presets for Premiere and Resolve layouts | Every menu action is reachable from the palette and rebindable, and conflicts are reported when you bind |
| 3 | Inspector | Edit shared properties across a multi-selection; type expressions such as `+10` or `*2` into number fields; right-click to reset | Changing one field on 20 selected clips is one undo step |
| 4 | Viewer manipulation | Transform handles for position, scale and rotation; alignment guides to frame edges, centre and other layers; anchor points | Handles match the exported result to the pixel at 100% zoom |
| 5 | Polish, DPI, accessibility | Per-monitor DPI awareness (declared in the app manifest since 0.4.0), keyboard focus order, screen reader names for every control, a latency check on common actions | Usable at 100%, 150% and 200% scaling and with Narrator on |

For item 1 we need a Discord application ID from the Discord Developer Portal before building it.

## P4: Animation and motion graphics

Today: only the reframing focus point animates, with fixed smoothstep easing.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Universal keyframes | One keyframe model on any numeric, color or point property, stored in the project format | Opacity, position, scale, rotation, volume and every effect parameter can animate |
| 2 | Graph editor | Value graph with Bézier handles first, then a velocity graph and weighted tangents | Easing drawn in the graph exports identically |
| 3 | Parenting and expressions | Parent layers to each other or to a null object; link properties; a small expression language for driving values | A child follows its parent through position, scale and rotation |
| 4 | Motion paths and blur | Spatial interpolation along curved paths drawn in the viewer, motion blur by sub-frame sampling, saved animation presets | Motion blur matches between preview at full quality and export |
| 5 | Keyframe editing | Multi-select, copy, paste across properties, scale in time, offset, reverse | All of it works in both the timeline and the graph editor |

## P5: Effects and compositing

Today: Fit, Fill and blurred-fill framing; dissolve, slide and fade transitions; all composited in FFmpeg at export.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | GPU compositor with effect stacks | Built as part of P1: ordered, reorderable effect stacks per clip; only changed nodes re-render | Toggling an effect redraws in under one frame on a 1080p timeline |
| 2 | Masks and blend modes | Bézier masks with feather and expansion, track mattes (alpha and luma), the common blend modes | Masks animate with P4 keyframes and match in export |
| 3 | Core effects | Blur, glow, sharpen, grain, vignette, distortion, chromatic aberration as shader nodes | Each effect has a preset, a reset and a smoke render |
| 4 | Tracking and keying | Point tracking, then planar tracking and stabilization, then chroma key and manual rotoscoping | A tracked mask follows a moving subject in the fixture clip |
| 5 | Open effect architecture | Custom shaders through the P11.2 interface, effect presets, effects shared across clips | A third-party shader effect loads, renders and exports without host changes |

## P6: Audio

Today: per-track faders, pan, mute, solo and meters, equal-power and other crossfades, and a set of cleanup and dynamics effects that only apply at export.

Before any of the items below, preview audio needs its own real-time graph (WASAPI output, mixing in the Rust core) to replace the per-track MediaPlayers. Then preview and export run the same effect code.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Mixer routing | Buses, sends and aux tracks; master effects | A send to a reverb bus is heard in preview and export |
| 2 | Sample-accurate editing | Cuts and fades at sample positions; waveform cache on disk; time stretching separate from speed | No clicks at cuts in the fixture set |
| 3 | Analysis and repair | Parametric EQ, spectrum view, de-esser, noise reduction, loudness meter with LUFS targets | Normalizing to -14 LUFS lands within 0.5 LU |
| 4 | Automation | Keyframed volume and pan through P4; drawn envelopes on clips; fade curves picked per fade | Envelopes drawn on the timeline match the export |
| 5 | VST3, recording, low latency | Record from an input device with a voiceover mode; VST3 hosting in a separate process | A crashing plugin doesn't take the editor down |

Licensing check before item 5: confirm the current VST3 SDK terms.

## P7: Color grading

Today: Rec. 709 output only, no grading tools.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Primary correction | Lift, gamma and gain wheels; exposure; white balance; RGB curves | Grades match in preview and export within a fixed tolerance |
| 2 | Secondary correction | Hue, saturation and luma qualifiers; grades limited to a P5 mask | A qualified grade affects only the selected range |
| 3 | LUTs | Import .cube files, stack them, set intensity, export the grade as a LUT | A round-tripped LUT reproduces the grade |
| 4 | Scopes | Waveform, histogram, RGB parade, vectorscope, computed on the GPU | Scopes update during playback without dropping frames |
| 5 | High bit depth and HDR | 16-bit float pipeline, color-managed inputs, Rec. 2020 PQ and HLG output | A 10-bit HDR source survives to a 10-bit export without banding |

## P8: Text and graphics

Today: text clips with font, size, bold, italic, alignment, color, opacity, outline and a background box. Preview text is now drawn as vector outlines, so it stays sharp at any size.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Typography | Kerning, tracking, line spacing, shadows, gradient fills, multiple strokes | Preview and export match glyph for glyph |
| 2 | Animated text | Per-character, per-word and per-line animators built on P4 | A typewriter and a word pop-in ship as presets |
| 3 | Shapes | Rectangles, ellipses and pen paths with fills, strokes and Boolean operations | Shapes animate and mask like any other layer |
| 4 | Captions | Caption tracks; SRT, VTT and ASS import and export; burn-in or sidecar on export | An imported SRT round-trips with unchanged timing |
| 5 | Templates | Saved titles, lower thirds and graphic compositions with editable fields | A template applied to a new project keeps its animation |

## P9: Project and media management

Today: a project library with thumbnails and covers, autosave recovery every 30 seconds, missing-media relinking, unused-media cleanup, in-memory undo capped at 200 steps, and timeline search (Ctrl+F) across clips, text and markers.

The pasted plan has no P9.1. It's left open here until we decide what goes there.

| # | Item | First cut | Done when |
|---|---|---|---|
| 2 | Versions, backups, history | Numbered project versions, rolling backups, undo history saved with the project | Reopening a project after a crash restores both the edit and its undo history |
| 3 | Archives and consolidation | Collect a project and its media into one folder or archive; relink many files at once by folder | An archived project opens on another machine with nothing missing |
| 4 | Multicam and source monitor | Source monitor with its own in/out, then multicam clips synced by waveform | Four camera angles sync to within one frame |
| 5 | Templates and search | Project presets, importing assets from other projects, search across clips, markers and text | Search finds a word inside a text clip in any open project |

Projects carry a format version since 0.4.0 (`formatVersion` 1), and newer files are refused instead of being saved back with fields missing.

## P10: Export

Today: one-clip smart copy for untouched H.264 and HEVC, a concat graph for cuts-only timelines, hardware encoders with a CPU fallback, five presets and seven output formats, marked range export, a WAV of the mix from the same render, batch export from the command line, and a summary of every setting before rendering.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Smart rendering everywhere | Stream copy runs of untouched clips between keyframes and encode only the segments that changed | A cuts-only timeline from one camera exports close to disk speed |
| 2 | Queue and background exports | A render queue that keeps working while you edit; pause, cancel, and resume after a crash | Closing a project doesn't stop its queued export |
| 3 | Full configuration | Codec, profile, bitrate mode, bit depth, frame rate and audio layout per export | Every setting appears in the export summary before rendering |
| 4 | More outputs | Image sequences, transparent video (ProRes 4444, VP9 alpha), single clips, the marked range, several formats from one render | One render writes an MP4 and a WAV at the same time |
| 5 | Consistency and throughput | Export through the P1 graph so preview and export are the same code | Frame hashes of preview and export match on the fixture set |

## P11: Extensibility

Today: API 1.3 adds project snapshots and edit sessions to plugin identity, logging, effect descriptors, exporters, importers, commands and workspace descriptors. Each plugin loads in its own load context inside the app's process, and Plugins > Manage plugins shows and controls them.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Wider SDK | Read and edit timelines, properties and keyframes; register effects and media processors | A sample plugin builds a rough cut from markers |
| 2 | Shader effects | A documented shader interface with typed parameters | A sample shader effect ships in the SDK repo |
| 3 | Scripting and batch | A scripting host over the same API (C# scripts to start), plus batch export | A script can export every project in a folder |
| 4 | Plugin management | A plugin manager screen, version ranges, dependency checks, unloadable plugin contexts | A broken plugin is disabled with a clear message and the editor keeps running |
| 5 | Documentation and compatibility | Published project format and API docs, compatibility tests for older projects and plugins | Projects and plugins from the previous stable release still load |

## P12: Quality and optimization

Today: smoke and UI smoke tests, Rust unit tests, and `tests/Sequence.Bench`, which covers playback cuts, scrubbing, timeline scrolling with 600 clips and idle CPU, with a JSON baseline and a 10% regression check. Its scroll figure averages every step, ruler rebuilds included, so it reads higher than the 0.13 ms in the table above. Drag and export throughput are still measured with throwaway harnesses.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Benchmarks | Turn this pass's harnesses into a `tests/Sequence.Bench` project covering idle CPU, scroll, drag, seek latency and export throughput, with results saved as JSON | Every release has a benchmark report, and a regression over 10% fails the run |
| 2 | Test coverage | Unit tests for timeline edits and the export graph; a media compatibility fixture set (variable frame rate, rotation metadata, odd channel layouts, Unicode paths); stress projects | The fixture set runs in CI on every pull request |
| 3 | Profiling | A documented routine for CPU, GPU, memory and allocation traces, run at the end of each stage | Each stage closes with a short profile note in docs |
| 4 | Comparisons | The same edit and export workloads timed in Resolve, Premiere and VEGAS on the same machine | A published comparison with the method written down |
| 5 | Debt before features | A feature isn't done while it has known regressions or unfinished paths | The known-limits list in PLANNING.md is empty or each item has an owner |

## Decisions needed

- Compositor: Direct3D 11 directly, or wgpu for later cross-platform support (P1).
- FFmpeg licensing: the bundled build is a GPL build. Linking FFmpeg's libraries into the Rust core means picking an LGPL or GPL build deliberately and meeting its terms.
- Discord Rich Presence: create a Discord application for Sequence, and confirm it stays off by default.
- What P3.1 and P9.1 were meant to be. This plan treats Discord Rich Presence as P3.1 and leaves P9.1 empty.
- Who has access to Premiere Pro and VEGAS licenses for P12.4.
