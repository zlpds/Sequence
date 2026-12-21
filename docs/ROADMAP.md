# Sequence roadmap

This is the working plan for turning Sequence from a capable cut-and-export editor into a full production tool. It covers twelve areas, P1 to P12. Each area has a short note on where the code stands today, then a table: what exists now, the first piece worth shipping, and how we'll know the item is done.

The order of work matters more than the order of the list, so the staging section comes first.

One rule runs through the whole thing: measure before replacing anything. FFmpeg stays for codecs and containers. A part of the pipeline gets rewritten only when a benchmark shows it's the bottleneck and shows the rewrite beats it.

## Where things stand

- **Preview and export share one engine** since Stage 2. FFmpeg's libraries decode into GPU textures, a Direct3D 11 compositor draws every video track with its effects, masks and blend modes, and the viewer shows the result through a shared surface. Export renders the same frames and hands them to the FFmpeg encoder.
- **Sound runs through one mixer** since Stage 5. Every source is decoded once to a 48 kHz float cache, mixed in C# through tracks, sends, buses and the master, with the effects running in the Rust core. Preview plays the mix through XAudio2 and export writes the same mix to a file FFmpeg reads.
- **The timeline** draws each track itself and only the clips in view. Multi-select, the professional edits, compound clips, several timelines, envelopes and speed changes are all in.
- **Keyframes** work on every numeric setting and every effect parameter, with Bézier handles in the graph editor, expressions, parenting and motion paths.
- **The Rust media core** is a C ABI for the sound effects, loudness metering, time stretching, FFT and cross-correlation.
- **Tests** are a smoke test (export, recovery, plugins, effects, motion, text, delivery formats and sound, plus nine media fixtures checked against FFmpeg's own decode), a UI smoke test that renders every window and checks every control has a name a screen reader can say, Rust unit tests and the benchmark in `tests/Sequence.Bench`. A Tests workflow runs them on every pull request.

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

The gap between the 7.4 s export and the 5.0 s plain encode was the graph overhead that P1 and P10 set out to close. After Stage 2 the same cuts-only export takes 4.4 s and the multi-track one 4.9 s, both now faster than the plain encode because the engine decodes on the GPU and hands NV12 straight to the encoder. The full Stage 2 numbers are in [PROFILING.md](PROFILING.md).

The 0.9.0 performance pass, measured on 2026-12-11 with 0.8.1 and 0.9.0 run back to back on the same machine, both ReadyToRun builds. That evening a plain FFmpeg encode of the 24 s took 6.3 s, against 5.0 s on 2026-12-09, so the machine was running about a quarter slower than when the table above was made.

| Measure | 0.8.1 | 0.9.0 |
|---|---|---|
| Longest UI stall playing through dissolves, a slide, a 4000 x 3000 still, a typewriter title, a shape and an effects clip | 100 ms | 32 ms (two refreshes) |
| Longest gap between new pictures on that timeline | up to 2.9 s while a decoder warmed up | 34 ms, the normal cadence of 30 fps footage on a 60 Hz screen |
| Edit and undo on 600 clips, 95th percentile | 80 ms | 58 ms |
| Scroll and zoom step, 10,000 clips | 7.5 ms and 15.6 ms | 2.1 ms and 4.3 ms |
| Idle CPU, editor open and paused | 2.8% of a core | 1.2% |
| Cuts-only export, multi-track export, smart export | 6.6 s, 6.2 s, 6.3 s | 5.2 s, 5.1 s, 4.4 s |
| A 1080p frame with six effects, a mask and a blended layer | 10.6 ms | 8.4 ms |
| Mixing a minute of four audio tracks to a file | 831 ms | 382 ms |

Against the first table: idle CPU went from 16% of a core to about 1%, the 600-clip scroll step from 7 ms to 0.14 ms, and the cuts-only export from 8.6 s to 5.2 s on a slower day, where a plain encode now takes 6.3 s.

## Staging

```
Stage 1  Ground work        P12.1-3, P2.1, P3.1-2, project format versioning
Stage 2  One engine         P1.1-5, then P10.1-2 and P10.5 on top of it
Stage 3  Editing depth      P2.2-5, P4.1, P4.5, P3.3, P9.2-3
Stage 4  Look and motion    P5, P7, P8, P4.2-4, P3.4, P9.1
Stage 5  Sound              P6 (can start alongside Stage 2, see below)
Stage 6  Opening up         P11, P10.3-4, P9.4-5, P12.4
```

**Stage 1** is cheap, independent work that pays off right away and gives us the measurements Stage 2 needs. It's done: project format versioning, the benchmark (P12.1), the fixture set, CI and unit-style checks for timeline edits and the export graph (P12.2), the profiling routine (P12.3), the drawn timeline (P2.1: 10,000 clips across 20 tracks scroll in 1.9 ms and zoom in 3.9 ms per step), the command table, palette and rebindable shortcuts (P3.2), and Discord Rich Presence (P3.1), which uses Sequence's own Discord application and is on by default. It says "Editing a project" unless you choose to share the project name in Settings. The art for the Discord application is in [discord](discord).

**Stage 2** is the critical path. Masks, color grading, motion graphics, real-time effects and true preview-to-export matching (P5, P7, P4, P10.5) all need a compositor that preview and export share. Building effects on the current split engines means building them twice.

Stage 2 status:

| Item | State |
|---|---|
| P1.1 Zero-copy GPU frames | Done for preview. D3D11VA frames are copied GPU to GPU into the frame cache, composited and shown through a shared surface. The engine counts readbacks; the UI smoke test and the 4K benchmark both check preview makes none. Export reads frames back once, as NV12, to feed the encoder |
| P1.2 Decoders, caching, seeking | Done. Decoders stay open per file and position, frames are cached by file and time within a memory budget, and a newer scrub target cancels the old one. The smoke test checks 90% of scrub steps show a frame within 50 ms and that stepping back through a GOP decodes it once |
| P1.3 Hardware acceleration | Done. D3D11VA where the codec allows it, software decoding otherwise, chosen per file when it opens and switchable per computer. The engine tries the graphics card with video decoding, then without, then Windows' software renderer, and checks each can build the compositor's shaders before using it. Settings has a compatibility mode that goes straight to the software renderer, and Sequence switches to it by itself if the engine crashed while starting last time. Nine fixtures (H.264, variable frame rate, rotated, Unicode path, odd size, HEVC 10-bit, ProRes 422, full-range MJPEG, VP9) are compared with FFmpeg's own decode with hardware decoding on and off |
| P1.4 Prioritized scheduling | Done. Playback decoders run above normal priority, export below normal, and thumbnail, waveform and proxy jobs at idle priority, one at a time while playing. Playing while 50 files import holds every frame but one |
| P1.5 Adaptive quality and proxies | Done. Preview quality (Auto, Full, Half, Quarter), proxies made in the background, and frame memory and disk budgets in Project settings |
| P10.1 Smart rendering | Done for H.264 with the Fastest preset, per segment. Every frame is checked against the render plan: where the picture is one untouched clip at full size and normal speed, whole GOPs are copied at disk speed, and only frames under titles, transitions, other tracks, effects or speed changes, plus the part-GOPs at their edges, are re-encoded through the compositor. 48 s of 1080p60 with four cuts mid-GOP takes 4.7 s, against about 10 s for a full hardware encode |
| P10.2 Render queue | Done. Exports queue in the background with pause, resume and cancel, survive closing the project, and restart after a crash |
| P10.5 Consistency | Done. Export renders through the same compositor. Preview frames hash the same as exported frames, and both normal and smart exports are checked against the timeline after encoding |

**Stage 3** is done:

| Item | State |
|---|---|
| P2.2 Professional edits | Insert, overwrite, replace, fit to fill, place on top, append and ripple overwrite from a source viewer with its own in and out (three-point editing) onto target tracks, match frame, paste attributes, select forward and backward, swap by dragging, dynamic trim with J, K and L, lift and extract of the marked range, roll, slip and slide by mouse and keyboard, ripple trims to the playhead (Q, W), rolling the nearest cut to the playhead (E), clip copy, cut and paste. Each has a command, works on linked clips and is covered by the smoke test |
| P2.3 Nesting and structure | Several timelines per project, compound clips that open, nest and break apart, adjustment layers, track groups. A compound clip renders pixel-identical to its contents and its sound flattens to the same clips |
| P2.4 Selection and trimming | Marquee, Ctrl-click and Shift-click multi-select, snapping to the playhead and markers while trimming, frame-accurate nudges and trims, a magnetic timeline toggle |
| P2.5 Speed and time | Constant speed, reverse, freeze frames, speed ramps (a speed curve shaped across the clip), time remapping keyframes, frame blending, optical flow slow motion on the GPU and pitch-corrected sound, in preview and export. Scene detection cuts a flattened video back into shots |
| P4.1 Universal keyframes | Opacity, scale, rotation, position, volume, text position, size and opacity, EQ and filter settings animate, and since Stage 5 every animated sound setting is heard in preview too |
| P4.5 Keyframe editing | Select, copy, paste onto other settings, stretch, offset, reverse and delete keyframes in the inspector. The graph editor is P4.2 in Stage 4 |
| P3.3 Inspector | Shared settings across a multi-selection as one undo step, `+10`, `-5`, `*2` and `/2` in number fields, right-click to reset |
| P9.2 Versions and history | Undo history saved with autosave and save and restored after a crash, rolling backups of the last 20 saves, numbered versions |
| P9.3 Archives | Collect a project and its media into a folder or zip with relative paths; relink every missing file from a folder at once |

**Stage 4** is done:

| Item | State |
|---|---|
| P5.1 Effect stacks | Ordered, reorderable effect stacks per clip, drawn on the GPU in 16-bit float. A 1080p frame with six effects, a feathered mask and a blended layer above it renders in 27 ms including readback |
| P5.2 Masks and blend modes | Bézier masks with feather, expansion, opacity, invert and add, subtract or intersect, animated per point. Alpha and luma mattes from the track above, and the common blend modes. All of it matches in export |
| P5.3 Core effects | Blur, glow, sharpen, grain, vignette, distortion, chromatic aberration and chroma key, each with reset, presets and a smoke render |
| P5.4 Tracking and keying | Point tracking that follows a moving subject in the fixture clip, a mask that follows the track, stabilization, chroma key, masks keyframed point by point for rotoscoping, and object masks from a click that a model follows through the clip. The built-in model grows a region of similar colour; plugins can bring their own. Planar tracking isn't built |
| P5.5 Open effects | Third-party pixel shaders through `IShaderEffect`, saved effect stacks, and effects shared across clips so one edit changes them all. The Duotone sample loads, renders and exports without host changes |
| P7.1 Primary correction | Lift, gamma and gain, exposure, white balance, saturation and RGB curves, matched between preview and export |
| P7.2 Secondary correction | Hue, saturation and luma qualifiers, and grades limited to a mask |
| P7.3 LUTs | Import .cube files with intensity, stack them, and bake the whole grade back out as a LUT that reproduces it |
| P7.4 Scopes | Waveform, RGB parade, vectorscope and histogram computed on the GPU, plus a spectrum for sound. A gallery of stills to wipe against, copy grades from and match shots to |
| P7.5 HDR | Rec. 2020 PQ and HLG output in 10-bit HEVC, with 10-bit sources kept at full depth through a float canvas. The smoke test checks a 10-bit ramp keeps over 600 levels |
| P4.2 Graph editor | Value and speed graphs, several curves at once, Bézier handles that stay linked unless you break them and weight the curve by their length, box select, multi-key drags with frame snapping, typed times and values, and nine easings (linear, smooth, ease in, ease out, Bézier, hold, overshoot, elastic, bounce). The easing drawn there is what exports. The speed graph is read only |
| P4.3 Parenting and expressions | Parent any layer to another or to a null; a small expression language with time, wiggle, random and links to other clips and the parent |
| P4.4 Motion paths and blur | Curved position paths drawn in the viewer, motion blur by sub-frame sampling that matches between preview and export, saved animation presets |
| P4.5 Keyframe editing | Done in Stage 3, and the graph editor edits the same keys |
| P8.1 Typography | Tracking, leading, kerning, gradient fills, a second stroke and shadows, glyph for glyph in preview and export |
| P8.2 Animated text | Reveals by character, word or line, with typewriter and word pop presets |
| P8.3 Shapes | Rectangles, ellipses and pen paths with fills, strokes and union, subtract, intersect and exclude. Shapes animate and mask like any other layer |
| P8.4 Captions | Caption tracks; SRT, VTT and ASS import and export; burned in or written beside the export. An imported SRT round-trips with unchanged timing |
| P8.5 Templates | Lower third, word pop title and typewriter built in; save any selection as a template with editable text fields |
| P3.4 Viewer handles | Move, scale and rotate handles, anchor points and guides to the frame edges, centre and other layers |
| P9.1 Quick open | "Edit in Sequence" in Explorer opens a video in a light viewer: mark in and out, save the trim losslessly or start a project from it |

**Stage 5** is done:

| Item | State |
|---|---|
| P6.1 Mixer routing | Buses, sends before or after the fader, master effects. A send to a reverb bus is heard in preview and export |
| P6.2 Sample-accurate editing | Cuts and fades land on samples, the waveform cache lives on disk, and time stretching keeps pitch at any speed. The smoke test finds no clicks at cuts |
| P6.3 Analysis and repair | Parametric EQ, spectrum, de-esser, noise reduction and a loudness meter. Normalizing to -14 LUFS lands within 0.5 LU of FFmpeg's own measurement |
| P6.4 Automation | Keyframed volume and pan, envelopes drawn on clips, and a curve per fade. Envelopes sound the same in preview and export |
| P6.5 VST3, recording | Voiceover recording onto a new track, and VST3 effects hosted in a separate process. A crashing plugin is reported and the editor keeps going |

**Stage 6** was meant to wait until the internal APIs stopped moving. It was pulled forward in 0.5.0, so the SDK is versioned carefully: every API version since 1.3 only adds members, and plugins can cap the API version they accept.

Stage 6 status:

| Item | State |
|---|---|
| P11.1 Wider SDK | Done. Snapshots and edit sessions over tracks, clips, text, keyframes on any property, effects, markers, range and playhead, sound effects through `IAudioEffect` that run in the mixer (API 1.5), and your own mask and voice models through `IMaskModel` and `IAudioModel` (API 1.6). An AI app connector (MCP) lets ChatGPT, Claude, Codex and others use the same API, over HTTP on this computer or through `Sequence.exe --mcp`. The installer and Plugins > Manage plugins add or remove it, voice isolation and speech to text |
| P11.2 Shader effects | Done. `IShaderEffect` takes HLSL source and parameters; compile errors are shown on the clip instead of crashing |
| P11.3 Scripting and batch | Done. `Sequence.exe --script file.csx` and Plugins > Run a C# script. The smoke test runs a script that exports every project in a folder |
| P11.4 Plugin management | Done. Each plugin loads in a collectible context, so turning it off unloads it and turning it on loads it again without a restart |
| P11.5 Docs and compatibility | Done: PROJECT_FORMAT.md, PLUGIN_API.md and a pre-version project fixture checked on every run |
| P10.3 Full configuration | Done. Codec, profile, rate control, quality, bit depth, frame rate, audio codec and loudness target, all listed before rendering |
| P10.4 More outputs | Done. PNG, TIFF and JPEG sequences, transparent ProRes 4444 and VP9, marked range, single clip, and a WAV of the mix from the same render |
| P9.4 Multicam and source monitor | Done. The source viewer has its own in and out, and selected angles sync by cross-correlating their sound. Four angles land within a frame. Multicam clips show every angle in the viewer and cut between them with 1 to 9, live while playing |
| P9.5 Templates and search | Done. Project presets in New project, importing media and timelines from another project, and search that moves to whichever timeline holds the match |
| P9.6 Interchange | Done. Timelines come in from FCP7 XML (Premiere Pro, Resolve), FCPXML (Final Cut Pro, Resolve), CMX 3600 EDL and OpenTimelineIO with links, dissolves and speed, and go out as XML, EDL and OTIO. AAF isn't read or written |
| P9.7 Media organisation | Done. Nested bins, colour labels, favourites, searchable notes, subclips and a sortable list view |
| P6.6 Speech | Done. whisper.cpp runs on this computer to transcribe selected clips; the transcript cuts the timeline when words are deleted, removes pauses and makes captions |
| P6.7 Dialogue | Done. Voice isolation (RNNoise through FFmpeg, or a plugin's model), a dialogue leveller, tracks that duck under the others, bounce to track and ADR takes over a marked line |
| P10.6 Render cache | Done. Render in place bakes a clip into a ProRes 4444 file and can restore it. The render cache keeps sections as files named by their contents, so edits drop them and undo brings them back; smart cache fills it with the sections that missed real time |
| P12.4 Comparisons | Blocked on Premiere Pro and VEGAS licenses |

Two items sit outside the stages:

| Item | State |
|---|---|
| P3.5 Polish, DPI, accessibility | Per-monitor DPI since 0.4.0, and every control has a name a screen reader can say, checked across every window by the UI smoke test. The benchmark times split, ripple delete and duplicate with their undo on 600 clips: 72 ms at the 95th percentile. Nobody has yet tried it by hand with Narrator at 150% and 200% scaling |
| P12.5 Debt | Done. Every known limit in PLANNING.md has an owner on this roadmap |

## P1: Media engine

Today: one engine in `src/Sequence.App/Engine`. FFmpeg's shared libraries decode (D3D11VA where possible) into textures held in a frame cache, a Direct3D 11 compositor draws each frame, the viewer shows it through a shared surface, and export converts it to NV12 and pipes it to the FFmpeg encoder. Cuts land within a frame, scrubbing both ways settles immediately, and 4K30 plays without dropped frames (see [PROFILING.md](PROFILING.md)). Thumbnails, waveforms, audio copies and proxies are made by FFmpeg at idle priority.

The engine lives in C# rather than the Rust core. FlyleafLib had already proved the FFmpeg, D3D11 and WPF path in .NET, and the bindings (Flyleaf.FFmpeg.ABI and Vortice) were already in the build, so this was the shorter road. FlyleafLib itself is gone.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Zero-copy GPU frames | Decode with D3D11VA into textures that stay on the GPU through compositing and into NVENC/AMF/QSV | A 4K H.264 timeline with no effects plays with no CPU readback per frame (confirmed in a GPU trace) |
| 2 | Persistent decoders, caching, seeking | One decoder per source kept warm; a frame cache keyed by source and timestamp; stale requests cancelled on scrub | Scrubbing a 1080p H.264 file shows a frame within 50 ms (90th percentile) and stepping back one frame never re-decodes a whole GOP twice |
| 3 | Hardware acceleration | NVDEC/D3D11VA decode with a software fallback picked per source at open time | Every fixture in the compatibility set plays with hardware on and off, with identical frames within a set tolerance |
| 4 | Prioritized scheduling | One job scheduler with priorities: playback, then scrub, then export, then thumbnails and waveforms | Importing 50 files never drops a frame during playback |
| 5 | Adaptive quality and proxies | Preview resolution drops under load; optional proxies made in the background; disk and memory budgets in settings | 4K playback holds frame rate on a mid-range laptop with proxies on, and caches never exceed their budgets |

Decided: Direct3D 11 directly. A macOS or Linux shell would need a second compositor backend, and the render plan in `RenderPlan.cs` is the part to share when that happens.

## P2: Timeline

Today: each track draws its own clips and only the ones in view. Multi-select, the professional edits, compound clips, several timelines per project, adjustment layers, track groups and speed changes are in (see Stage 3).

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Virtualized rendering | Draw clips in a custom element that only creates visuals for the visible time range | 10,000 clips across 20 tracks: scroll and zoom stay under 4 ms per step |
| 2 | Professional edits | Insert, lift and extract first, then roll, slip and slide trims, then three-point editing with source in/out | Each edit has a keyboard path, works on linked clips, and is covered by a smoke check |
| 3 | Nesting and structure | Multiple timelines per project, then nested sequences, compound clips, adjustment layers and track groups | A nested timeline exports the same as its contents flattened |
| 4 | Snapping, selection, trimming, zoom | Marquee and shift-click multi-select, snapping to the playhead and markers while trimming, frame-accurate trim nudging, magnetic mode as a toggle | Multi-select drag, trim and delete work across tracks with linked partners following |
| 5 | Speed and time | Constant speed and reverse first, then freeze frame, then speed ramps with frame blending, then full time remapping | Speed changes play correctly in preview (needs P1) and export, with pitch-corrected audio as an option |

## P3: Interface and workflow

Today: every action is a command with rebindable shortcuts (Sequence, Premiere Pro and DaVinci Resolve layouts) and a palette (Ctrl+Shift+P), an inspector that edits many clips at once and takes simple expressions, move, scale and rotate handles in the viewer, a screen reader name on every control, Discord Rich Presence, Dark, Midnight and Light themes, the running version shown next to the update button, and a Settings window (Ctrl+, or the gear at the top left) for choices that apply to the whole program, which opens from the projects screen too.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Discord Rich Presence | Talk to Discord over its local IPC pipe, no SDK needed. Shows "Editing", "Exporting 43%" or idle, with elapsed time. On by default; the project name is only shown if you turn it on in Settings | Toggling it in settings connects and disconnects cleanly, and having Discord closed causes no errors or delays |
| 2 | Shortcuts, command search, macros | Move every action into a command table; shortcuts read from that table and save per user; add a command palette (Ctrl+Shift+P); presets for Premiere and Resolve layouts | Every menu action is reachable from the palette and rebindable, and conflicts are reported when you bind |
| 3 | Inspector | Edit shared properties across a multi-selection; type expressions such as `+10` or `*2` into number fields; right-click to reset | Changing one field on 20 selected clips is one undo step |
| 4 | Viewer manipulation | Transform handles for position, scale and rotation; alignment guides to frame edges, centre and other layers; anchor points | Handles match the exported result to the pixel at 100% zoom |
| 5 | Polish, DPI, accessibility | Per-monitor DPI awareness (declared in the app manifest since 0.4.0), keyboard focus order, screen reader names for every control, a latency check on common actions | Usable at 100%, 150% and 200% scaling and with Narrator on |

## P4: Animation and motion graphics

Today: every numeric setting and effect parameter takes keyframes with linear, smooth, ease in, ease out, Bézier, hold, overshoot, elastic or bounce easing, edited in the inspector and the graph editor (Shift+F3). Layers parent to each other or to nulls, expressions drive values, position can follow a curved path, and motion blur samples between frames.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Universal keyframes | One keyframe model on any numeric, color or point property, stored in the project format | Opacity, position, scale, rotation, volume and every effect parameter can animate |
| 2 | Graph editor | Value graph with Bézier handles first, then a velocity graph and weighted tangents | Easing drawn in the graph exports identically |
| 3 | Parenting and expressions | Parent layers to each other or to a null object; link properties; a small expression language for driving values | A child follows its parent through position, scale and rotation |
| 4 | Motion paths and blur | Spatial interpolation along curved paths drawn in the viewer, motion blur by sub-frame sampling, saved animation presets | Motion blur matches between preview at full quality and export |
| 5 | Keyframe editing | Multi-select, copy, paste across properties, scale in time, offset, reverse | All of it works in both the timeline and the graph editor |

## P5: Effects and compositing

Today: effect stacks, masks, blend modes, mattes, shapes, point tracking, stabilization and chroma key, all drawn by the GPU compositor that preview and export share. Plugins add their own shaders.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | GPU compositor with effect stacks | Built as part of P1: ordered, reorderable effect stacks per clip; only changed nodes re-render | Toggling an effect redraws in under one frame on a 1080p timeline |
| 2 | Masks and blend modes | Bézier masks with feather and expansion, track mattes (alpha and luma), the common blend modes | Masks animate with P4 keyframes and match in export |
| 3 | Core effects | Blur, glow, sharpen, grain, vignette, distortion, chromatic aberration as shader nodes | Each effect has a preset, a reset and a smoke render |
| 4 | Tracking and keying | Point tracking, then planar tracking and stabilization, then chroma key and manual rotoscoping | A tracked mask follows a moving subject in the fixture clip |
| 5 | Open effect architecture | Custom shaders through the P11.2 interface, effect presets, effects shared across clips | A third-party shader effect loads, renders and exports without host changes |

## P6: Audio

Today: one mixer for preview and export, with track faders, pan, sends, buses, master effects, envelopes, fade curves, loudness metering and normalization, a spectrum, voiceover recording and VST3 effects in their own process.

The real-time graph ended up as XAudio2 output with the mixing in C# and the effects in the Rust core, rather than WASAPI and mixing in Rust. The mixer reads memory-mapped float caches, so the C# side does little more than add buffers, and XAudio2 gave low-latency output without writing a device layer.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Mixer routing | Buses, sends and aux tracks; master effects | A send to a reverb bus is heard in preview and export |
| 2 | Sample-accurate editing | Cuts and fades at sample positions; waveform cache on disk; time stretching separate from speed | No clicks at cuts in the fixture set |
| 3 | Analysis and repair | Parametric EQ, spectrum view, de-esser, noise reduction, loudness meter with LUFS targets | Normalizing to -14 LUFS lands within 0.5 LU |
| 4 | Automation | Keyframed volume and pan through P4; drawn envelopes on clips; fade curves picked per fade | Envelopes drawn on the timeline match the export |
| 5 | VST3, recording, low latency | Record from an input device with a voiceover mode; VST3 hosting in a separate process | A crashing plugin doesn't take the editor down |

Sequence hosts VST3 effects by declaring the plugin interfaces itself and ships none of Steinberg's SDK code.

## P7: Color grading

Today: primary and secondary grading, LUTs in and out, GPU scopes, and Rec. 2020 PQ and HLG output at 10 bits.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Primary correction | Lift, gamma and gain wheels; exposure; white balance; RGB curves | Grades match in preview and export within a fixed tolerance |
| 2 | Secondary correction | Hue, saturation and luma qualifiers; grades limited to a P5 mask | A qualified grade affects only the selected range |
| 3 | LUTs | Import .cube files, stack them, set intensity, export the grade as a LUT | A round-tripped LUT reproduces the grade |
| 4 | Scopes | Waveform, histogram, RGB parade, vectorscope, computed on the GPU | Scopes update during playback without dropping frames |
| 5 | High bit depth and HDR | 16-bit float pipeline, color-managed inputs, Rec. 2020 PQ and HLG output | A 10-bit HDR source survives to a 10-bit export without banding |

## P8: Text and graphics

Today: text with full typography, gradient fills, two strokes, shadows and animated reveals; shapes with Boolean operations; caption tracks; and templates with editable fields. Text is drawn as vector outlines, so it stays sharp at any size.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Typography | Kerning, tracking, line spacing, shadows, gradient fills, multiple strokes | Preview and export match glyph for glyph |
| 2 | Animated text | Per-character, per-word and per-line animators built on P4 | A typewriter and a word pop-in ship as presets |
| 3 | Shapes | Rectangles, ellipses and pen paths with fills, strokes and Boolean operations | Shapes animate and mask like any other layer |
| 4 | Captions | Caption tracks; SRT, VTT and ASS import and export; burn-in or sidecar on export | An imported SRT round-trips with unchanged timing |
| 5 | Templates | Saved titles, lower thirds and graphic compositions with editable fields | A template applied to a new project keeps its animation |

## P9: Project and media management

Today: a project library with thumbnails and covers, autosave recovery every 30 seconds with its undo history, backups and numbered versions, missing-media relinking one file or a whole folder at a time, collecting a project and its media into a folder or zip, unused-media cleanup, undo capped at 200 steps, search (Ctrl+F) across clips, text and markers on every timeline, quick open from Explorer, multicam sync by sound, project presets and importing from another project.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Quick open | Open a video straight into Sequence without a project: "Open with Sequence" and an "Edit in Sequence" right-click entry, a light viewer with J/K/L, in and out marks, a lossless trim saved through smart copy, and a button that starts a project from the clip or adds it to the open one with its marks | A clip opened from Explorer is trimmed and saved without re-encoding in under 10 seconds, or lands on a timeline with its marks in two clicks |
| 2 | Versions, backups, history | Numbered project versions, rolling backups, undo history saved with the project | Reopening a project after a crash restores both the edit and its undo history |
| 3 | Archives and consolidation | Collect a project and its media into one folder or archive; relink many files at once by folder | An archived project opens on another machine with nothing missing |
| 4 | Multicam and source monitor | Source monitor with its own in/out, then multicam clips synced by waveform | Four camera angles sync to within one frame |
| 5 | Templates and search | Project presets, importing assets from other projects, search across clips, markers and text | Search finds a word inside a text clip in any open project |

Item 1 is not a media player. Windows' player and VLC already handle playlists, subtitles, streaming and every odd format, and keeping up with them would be a second product. Quick open only covers what leads into an edit, and reuses the viewer, decoder, source marks and smart copy that already exist.

Projects carry a format version since 0.4.0, and newer files are refused instead of being saved back with fields missing. Projects that use several timelines are format 2; everything else is still written as format 1 so older versions keep opening it.

## P10: Export

Today: export renders through the preview compositor, one-clip smart copy for untouched H.264 and HEVC, smart rendering that copies every untouched stretch of H.264 and re-encodes only what changed, a background render queue, hardware encoders with a CPU fallback, five presets, H.264, HEVC, AV1, VP9 and ProRes with their profiles, rate control and bit depth, HDR, transparency, image sequences, marked range export, a WAV of the mix from the same render, batch export and scripting from the command line, and a summary of every setting before rendering.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Smart rendering everywhere | Stream copy runs of untouched clips between keyframes and encode only the segments that changed | A cuts-only timeline from one camera exports close to disk speed |
| 2 | Queue and background exports | A render queue that keeps working while you edit; pause, cancel, and resume after a crash | Closing a project doesn't stop its queued export |
| 3 | Full configuration | Codec, profile, bitrate mode, bit depth, frame rate and audio layout per export | Every setting appears in the export summary before rendering |
| 4 | More outputs | Image sequences, transparent video (ProRes 4444, VP9 alpha), single clips, the marked range, several formats from one render | One render writes an MP4 and a WAV at the same time |
| 5 | Consistency and throughput | Export through the P1 graph so preview and export are the same code | Frame hashes of preview and export match on the fixture set |

## P11: Extensibility

Today: API 1.5 covers plugin identity, logging, shader and sound effects, exporters, importers, commands, workspace descriptors, project snapshots and edit sessions. Each plugin loads in its own collectible context inside the app's process, Plugins > Manage plugins turns them on and off without a restart, and C# scripts run from the command line or the File menu.

| # | Item | First cut | Done when |
|---|---|---|---|
| 1 | Wider SDK | Read and edit timelines, properties and keyframes; register effects and media processors | A sample plugin builds a rough cut from markers |
| 2 | Shader effects | A documented shader interface with typed parameters | A sample shader effect ships in the SDK repo |
| 3 | Scripting and batch | A scripting host over the same API (C# scripts to start), plus batch export | A script can export every project in a folder |
| 4 | Plugin management | A plugin manager screen, version ranges, dependency checks, unloadable plugin contexts | A broken plugin is disabled with a clear message and the editor keeps running |
| 5 | Documentation and compatibility | Published project format and API docs, compatibility tests for older projects and plugins | Projects and plugins from the previous stable release still load |

## P12: Quality and optimization

Today: smoke and UI smoke tests with a media fixture set, Rust unit tests, a Tests workflow on every pull request, the profiling routine in [PROFILING.md](PROFILING.md), and `tests/Sequence.Bench`, which covers playback cuts, scrubbing, 4K playback, playing during an import, timeline scrolling and dragging with 600 clips, edit latency, scrolling and zooming 10,000 clips, idle CPU, a 1080p effect stack and three exports, with a JSON baseline and a 10% regression check.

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
- A custom FFmpeg build: not now. Sequence scales, composites and converts color in its own Direct3D compositor, so FFmpeg only encodes, muxes and mixes sound, and filters like libplacebo or zimg would never touch the picture. The bundled build already has zimg, libass, libvmaf, Opus, x264, x265 and hardware AV1 encoders. Revisit it for SVT-AV1 if AV1 export becomes a format, or libsoxr if resampling quality is ever measured short.
- What P3.1 and P9.1 were meant to be. This plan treats Discord Rich Presence as P3.1 and quick open as P9.1.
- Who has access to Premiere Pro and VEGAS licenses for P12.4.
