# Profiling Sequence

This is the routine we run at the end of each stage, and whenever a benchmark number moves the wrong way. It takes about half an hour. Write the results up as a short note at the bottom of this file.

## 1. Benchmark first

Build the benchmark and run it against the baseline:

```
dotnet publish tests\Sequence.Bench -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -o bench
bench\Sequence.Bench.exe --baseline tests\Sequence.Bench\baseline.json
```

Publish it ReadyToRun like the app ships, or first-use JIT shows up as stalls that users never see. `--only transitions`, `--only edit` and `--only export` run one group in about a minute. The benchmark keeps its settings in `%TEMP%\SequenceBench\Data`, never in your own.

It writes `bench-results.json` and fails if any number is more than 10% worse, plus one frame of slack for timings. Only profile once you know which number you're chasing.

What the numbers mean:

| Result | What it measures |
|---|---|
| `cut*StartMs` | Time from pressing play to the first new frame, two seconds before a cut |
| `cut*PictureErrorMs` | Worst gap between the frame on screen and the frame the playhead asks for, just after a cut |
| `cut*LongestFreezeMs` | Longest time one frame stays on screen while playing across a cut. One vsync (about 16 ms at 60 Hz) is a single repeated frame |
| `importPlaybackLongestFreezeMs` | The same, while 50 files import in the background |
| `transitionsLongestStallMs`, `transitionsLongestFreezeMs` | Playing 18 s of dissolves between two files, a slide, a 4000 x 3000 still, a typewriter title, a shape and a clip with effects and a mask: the longest the UI thread went without a frame, and the longest with no new picture. It also prints where each slow moment happened and what it was spent on |
| `play4k*` | Longest freeze and CPU readbacks while playing 4K30 H.264 at full preview quality. A 30 fps source on a 60 Hz screen holds each frame for two vsyncs, so about 33 ms is normal |
| `scrub*` | Frames missed and settle time while dragging the playhead 26 steps forward or back |
| `scrollStepMs`, `dragStepMs` | One scroll or clip-drag step on a 600-clip timeline, layout included |
| `scroll10kStepMs`, `zoom10kStepMs` | One scroll or zoom step on 10,000 clips across 20 tracks |
| `editActionMs` | Split, ripple delete and duplicate on a 600-clip timeline, each with its undo and the timeline's layout, at the 95th percentile |
| `idleCpuPercent` | CPU use of one core while the editor sits paused |
| `export*Seconds` | 24 seconds of cuts, the same with a dissolve and a title, and 48 seconds smart rendered from one camera |
| `lookFrameMs` | One 1080p frame with six effects, a feathered mask and a blended layer above it, readback included |
| `mixMinuteMs` | Mixing a minute of four audio tracks to the WAV that export reads |

## 2. CPU

Use PerfView or `dotnet-trace` while reproducing the slow case by hand or with the benchmark:

```
dotnet-trace collect --process-id <pid> --profile cpu-sampling --duration 00:00:20
```

Open the `.nettrace` in PerfView or Visual Studio and look at the UI thread first. Anything over a couple of milliseconds per tick on the UI thread shows up as a freeze. Decoder threads are named `Decoder <file>` and run above normal priority. Export decoders run below normal.

## 3. GPU

The viewer must never copy frames back to the CPU. The engine counts every readback in `Gpu.Readbacks`, and both the UI smoke test and the 4K benchmark fail if preview adds any. For a deeper look:

1. Record with Windows Performance Recorder: `wpr -start GPU -start CPU`, reproduce for ten seconds, `wpr -stop trace.etl`.
2. Open `trace.etl` in GPUView or Windows Performance Analyzer. During playback you should see decode work on the video engine queue, a few small draws on the 3D queue per frame, and no copy-to-staging work. Export does copy to staging, three frames behind the draw.
3. PIX for Windows can take a timing capture of the `Sequence.exe` process if a single frame looks slow.

## 4. Memory

- GPU frame cache: Project settings > This computer > Frame memory. The preview cache evicts the least recently used frames past that budget and never drops frames the playhead is about to need. Task Manager's dedicated GPU memory column should settle under the budget plus roughly 200 MB for decoders and surfaces.
- Managed heap: `dotnet-counters monitor --process-id <pid> System.Runtime` while scrubbing. The GC heap should stay flat. Frames live on the GPU, so a growing heap points at the UI or the timeline.
- Disk: proxies and audio copies live in `%LOCALAPPDATA%\Sequence\Proxies` and `\Audio`. The oldest are removed first once they pass the disk budget, checked at startup and after every new proxy.

## 5. Allocations

```
dotnet-trace collect --process-id <pid> --profile gc-verbose --duration 00:00:15
```

Playback should allocate almost nothing per frame. Large allocations during export are the 8 MB frame buffer, which is allocated once per render and reused.

## Stage notes

### Stage 2, December 2026

Measured on the main dev machine (16 logical cores, NVIDIA GPU with NVENC) with the benchmark above.

- Preview and export now go through the same compositor. Preview frames hash the same as exported frames, and the smoke test checks nine media fixtures against FFmpeg's own decode with hardware decoding on and off.
- Playback across cuts: picture error is now under one frame (16 ms, down from about 50 ms with the old two-player engine), and the longest freeze is one repeated vsync (14 ms, down from 27 ms). Pressing play shows the first new frame on the next vsync, about 16 ms.
- Scrubbing backwards no longer misses frames or takes 270 ms to settle; both are zero. Stepping back through a GOP decodes it once and serves the rest from the cache.
- 4K30 H.264 at full preview quality plays without dropped frames and with no CPU readbacks.
- Importing 50 files while playing costs at most one repeated frame. Background jobs run at idle priority and one at a time during playback.
- Export: 24 seconds of 1080p cuts takes 4.4 s (was 7.4 s; a plain FFmpeg encode of the same footage takes 5.0 s). The multi-track case takes 4.9 s (was 7.8 s). Frames are converted to NV12 on the GPU, so FFmpeg only encodes.
- Smart render: 48 seconds of 1080p60 from one camera with four cuts that all fall mid-GOP takes 4.7 s, against about 10 s for a full hardware encode. The copied GOPs move at disk speed; the time goes on the re-encoded frames around each cut, about a quarter of this timeline because its source has 2-second GOPs.
- Idle CPU stays under 1% of a core. The paused viewer only redraws when something it shows changes.

### Stage 3, December 2026

- The timeline now draws each track's visible clips itself instead of creating an element per clip. On 10,000 clips across 20 tracks a scroll step takes 1.9 to 2.7 ms and a zoom step 3.9 ms, inside the 4 ms target. Opening that project went from about 3 seconds to 0.3. The 600-clip scroll step dropped from 2.6 ms to 0.1 to 0.2 ms. Text labels are recorded once and replayed; formatting text on every draw was the biggest cost.
- Playback, scrubbing and import numbers are unchanged from Stage 2.
- Export timings came out 15 to 40% slower than the Stage 2 baseline in this run. Building the Stage 2 commit and timing it back to back with this one on the same afternoon gave the same spread (7.6 to 9.8 s for the multi-track export from both), so the machine was slower that day rather than the code. The export rows in the baseline are left at their Stage 2 values.

### Stages 4 to 6, December 2026

- Playback, scrubbing and 4K numbers are where Stage 2 left them: picture error 16 ms after a cut, longest freeze one vsync, 4K30 with no readbacks. Plain clips skip the effect pipeline entirely, so it costs nothing until a clip has a look.
- A 1080p frame with six effects, a feathered mask and a blended layer renders in 27 ms with its readback, inside one frame at 30 fps. Effects run in 16-bit float on pooled surfaces.
- Editing stays quick on 600 clips: split, ripple delete and duplicate with their undo come in under 72 ms at the 95th percentile.
- The 10,000-clip zoom step measured 10 ms, up from 3.9. Clips now draw effect badges and volume envelopes, which adds some of that; the rest is the machine below.
- Mixing sound for export costs about 0.4 s per 24 s of four cuts, done before the encode starts.
- The export rows came out about twice the Stage 2 baseline, and a different number on every run. The GPU on the dev machine was erratic that evening: clearing, copying and reading back one 1080p texture, with none of Sequence's rendering involved, took 4.5 ms on one run and 27 ms on the next, against about 1 ms normally. The same build exported a single static shape in 6.4 s and then 14.7 s. The export rows in the baseline stay at their Stage 2 values until a calm run can replace them.

### Performance pass for 0.9.0, December 2026

The trigger was micro freezes at cuts between different kinds of clip. A benchmark that plays through every kind of cut found UI stalls of 100 to 220 ms and, once those were gone, pictures that didn't change for up to 2.9 s. What was wrong, worst first:

- Decoding and drawing shared one Direct3D 11 context. When a decoder warmed up for the next clip, its seek and burst of decoding sat in the same queue as the viewer's draws, so the viewer waited behind it. The viewer's decoders now run on their own device and hand frames over as shared textures. Export keeps the single device, where nothing is waiting to be shown and the handover would only cost time.
- The viewer spun on a GPU fence after every frame and polled it outside the GPU lock. It now draws into one of two surfaces and shows the frame on a later tick when the GPU says it's done, and it doesn't draw a new frame while one is still waiting. GPU timestamps feed the automatic preview quality, since that wait no longer shows up as CPU time.
- Stills were decoded at full size on the UI thread, inside the GPU lock, the first time they appeared. Titles were laid out on the UI thread too. Both are now prepared on background threads two seconds before they're needed, and the viewer decodes stills no larger than the canvas.
- Seeking converted every frame from the keyframe to the target into a texture. Forward seeks now decode those frames without keeping them.
- Evicting old frames sorted the whole cache with LINQ while holding the lock the viewer needs, for up to 14 ms. It now builds one list, evicts to 85% so it runs less often, and frees textures eight at a time.
- Twenty-four shaders compiled from source every time a compositor started. Compiled shaders are cached on disk, and the viewer draws each one once in the background so drivers don't finish compiling in the middle of playback.
- The first Play built the audio device on the UI thread, and every play, pause and seek started a new audio thread and slept until its buffers drained. The device is created in the background at startup and keeps one feeder thread.
- Keyframes were filtered and sorted on every lookup, several times a frame per layer. Each clip now keeps its keys sorted by property. Each track keeps its clips sorted until an edit changes them, the render plan and the mixer skip straight to the clips near the playhead, and audio envelopes without keyframes are drawn as one line.
- Undo deserialized a new project and rebuilt every panel. It now copies into the open project, and snapshots for undo use compact, source-generated JSON.
- Mixing copies samples straight from the cache when a clip plays at normal speed, adds and measures peaks with vector instructions, and writes the WAV in blocks.

### Follow-up for 0.9.1

- The viewer waited up to 50 ms for WPF to hand back the surface it shows frames on. It now waits at most a millisecond and tries again on the next tick. A lock attempt that fails still has to be released, which the old code never did because the long wait hid it.
- Undo prepares the next undo and redo in the background as soon as an edit lands, so pressing Ctrl+Z only copies a ready project in. Undo on 600 clips went from a 30 to 50 ms median to 25 ms, and its 95th percentile from about 100 ms to 50 ms, even with undo pressed straight after each edit.
- Autosave every 30 seconds serialized the project twice and compressed the whole undo history on the UI thread, which hitched playback in long sessions. The UI thread now only takes the quick snapshot and the rest runs in the background. Older history files still load.
- Text keys for titles are cached per clip and only rebuilt when the clip changes.

Measured on a 150 Hz screen: 14 to 25 of about 2,770 refreshes in the 18 s transitions run arrive more than 24 ms after the one before. No slow UI-thread work or GC pause lines up with them. Collections during playback are background or ephemeral ones of 2 ms or less. They come from WPF's render thread and the desktop compositor. Rendering only on project frames was tried and made pacing worse, so preview still draws every refresh.

The CPU export takes 4.8 s for the cuts-only project against 4.9 s for FFmpeg's own decode and encode of the same footage at the same settings, and the export also mixes, encodes and muxes the sound.

### Follow-up for 0.9.2

Hardware encoders were already used: Auto picks NVENC, Quick Sync or AMF above 720p. The benchmark pins x264 so runs are comparable between machines, which hid that. `exportHardwareSeconds` now measures the same cuts with Auto.

- The mix was rendered to a WAV before FFmpeg started. It now streams to FFmpeg through a named pipe while the frames render, which saves 0.3 to 0.45 s on every encoded export. Exports with loudness normalization or a separate WAV still write the file first, since those need the whole mix.
- Hardware encoders now get NV12 straight from the engine instead of FFmpeg converting it to planar YUV first.

With NVENC, the 1080p export lands at about the same time as x264 superfast on this laptop (RTX 3070 Ti, 16 threads). Decoding is the limit: FFmpeg alone takes 3.1 s to decode the 24 s of 1080p60 source on NVDEC, against 1.4 s on the CPU. Decoding on the CPU during hardware exports was tried, but it starved FFmpeg of CPU and came out slower or no better across runs. Encoding straight from GPU textures would skip a readback that isn't the bottleneck, and the bundled FFmpeg libraries don't include hardware encoders anyway.

### Check for 0.11.0

0.10.0 and 0.11.0 were published ReadyToRun and benchmarked back to back on the dev machine, each with its own data folder.

| Measure | 0.10.0 | 0.11.0 |
|---|---|---|
| Longest freeze playing through transitions | 40.0 ms | 27.5 ms |
| Longest freeze playing 4K | 33.0 ms | 31.8 ms |
| Scroll and zoom step, 10,000 clips | 2.18 and 4.09 ms | 1.86 and 3.79 ms |
| Edit and undo on 600 clips, 95th percentile (median of alternating runs) | 33.7 ms | 34.1 ms |
| Idle CPU, six 10 s samples (`--only idle`) | 1.10% of a core | 0.78% |
| Cuts-only, multi-track and smart export | 4.71, 4.71, 4.48 s | 4.77, 4.83, 4.55 s |
| A 1080p frame with six effects, a mask and a blended layer | 9.8 ms | 10.3 ms |

The first full run put idle CPU at 0% against 1.25% and undo about 7% slower. The idle figure was the 15.6 ms clock tick over a 5 s sample, so `--only idle` now takes three 10 s samples. The undo cost was real: after an undo the media pool refreshed its view three times instead of once, and every selection change redrew the selected clip's track twice for the timeline keyframe rows. Both were fixed before release.

### Check for 0.12.0

0.11.0 and 0.12.0 were published ReadyToRun and benchmarked back to back on the dev machine. A game editor was running the whole time and used a lot of the CPU and graphics card, so single runs swung widely in both builds, the old one included. Each group was run several times, alternating the two builds and the order they started in, and the table gives medians.

| Measure | 0.11.0 | 0.12.0 |
|---|---|---|
| Longest freeze playing through transitions, six runs each | 67.9 ms | 61.0 ms |
| Refreshes later than 24 ms in that run | 17.5 | 14 |
| Longest freeze playing 4K, and across a cut at 60 and 120 s (one full run each) | 31.9, 16.2, 16.6 ms | 32.2, 16.2, 15.3 ms |
| Edit and undo on 600 clips, 95th percentile, seven runs each | 42.1 ms | 41.4 ms |
| Scroll and zoom step, 10,000 clips, four runs each | 2.42 and 4.77 ms | 2.46 and 4.62 ms |
| A 1080p frame with six effects, a mask and a blended layer, nine runs each | 9.9 ms | 9.9 ms |
| A minute of four-track mixing, nine runs each | 552 ms | 461 ms |
| Hardware export and smart export, nine runs each | 4.58 and 5.74 s | 4.62 and 5.47 s |
| CPU x264 export, cuts and layers, nine runs each | 6.44 and 6.19 s | 7.26 and 7.02 s |

The CPU export is the only line where the medians differ, and it's the one most exposed to the other program: FFmpeg encodes below normal priority, so it gets whatever CPU is left. Single runs ranged from 5.95 to 9.97 s on 0.11.0 and 5.64 to 9.59 s on 0.12.0, and the last three rounds put 0.12.0 ahead (6.67, 6.55 and 5.64 s against 9.97, 6.44 and 5.97 s). A build from midway through the release measured the same. The code that runs during those exports, rendering each frame and mixing the sound, measured level or faster on its own in the rows above.

The new features cost nothing until they're used. Optical flow, multicam, object masks, ducking and voice isolation only run on clips and tracks that turn them on, and the render cache returns at once when it's empty. New clip settings left at their defaults aren't written to the project, so undo snapshots stay the size they were.


### Startup and close for 0.19.0

Timed from launch to a visible window with a stopwatch script, a self-contained ReadyToRun build, warm disk cache, medians of four runs on the dev machine.

| Measure | 0.18.1 | 0.19.0 |
|---|---|---|
| Launch to the projects screen | 2.2 s | 1.6 s |
| Launch with a 600-clip project to ready | 2.3 s | 1.5 s |
| Close, nothing to save | 160 ms | 150 ms |
| Close with the 600-clip project open | 180 ms | 180 ms |

The editor used to be laid out for the first frame and then hidden behind the projects screen, and every project in the library was parsed on the UI thread before the window could paint. Now the editor starts collapsed and the library loads in the background.

Two ideas measured no better and were left out: a composite ReadyToRun build (same time, 46 MB bigger) and starting the video engine after the first frame. What's left is about 250 ms for the runtime, 600 ms to load the main window's XAML and 400 ms for Windows to create and paint it.

An autosave of a 600-clip project takes about 15 ms on the UI thread. It no longer runs while playing, and the undo history reuses the autosave's snapshot instead of taking a second one.
