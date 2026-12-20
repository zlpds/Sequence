# Project format

A `.sequence` file is UTF-8 JSON. Property names are camelCase, enums are written as their names (`"Video"`, `"Fill"`), times are in seconds, and IDs are GUIDs. Sequence writes the file atomically: it saves to a temporary file and renames it over the old one.

## Versions

`formatVersion` is the first property in every file. This build reads versions **1** and **2**.

- A file with no `formatVersion` is treated as version 1. Every project saved before 0.4.1 is in this shape.
- Version 2 adds `sequences` and `openSequenceId` for projects with more than one timeline. Sequence only writes 2 when a project uses them, so everything else stays readable by 0.4 to 0.6.
- A file with a higher version than this build knows is refused with "This project was saved by a newer version of Sequence". Sequence never opens a newer file and saves it back without the fields it doesn't understand.
- New fields are additive and get a default, so older files keep opening. A change that can't be expressed that way raises the version and gets a migration that runs on a copy of the project.

Unknown properties are ignored when reading, so a project saved by a newer build at the same version opens in an older one.

## Project

| Property | Type | Default | Notes |
|---|---|---|---|
| `formatVersion` | int | 1 | See above |
| `projectName` | string | `"Untitled"` | |
| `coverImagePath` | string or null | null | Image shown on the projects screen |
| `canvasWidth`, `canvasHeight` | int | 1920, 1080 | Output frame size |
| `framesPerSecond` | number | 30 | |
| `videoBitrateKbps`, `audioBitrateKbps` | int | 8000, 384 | |
| `audioSampleRate` | int | 48000 | |
| `channelLayout` | string | `"Stereo"` | |
| `colorSpace` | string | `"Rec. 709"` | `Rec. 709`, `sRGB`, `Rec. 2020 PQ` or `Rec. 2020 HLG`. The two Rec. 2020 choices export HDR |
| `encoderPreference` | string | `"Auto"` | `Auto`, `NVIDIA NVENC`, `Intel Quick Sync`, `AMD AMF` or `CPU (libx264)` |
| `renderThreads` | int | 0 | 0 lets FFmpeg decide |
| `previewQuality` | string | `"Auto"` | `Auto`, `Full`, `Half` or `Quarter`. Preview only; export always renders at full size |
| `useProxies` | bool | false | Preview reads small proxy copies of tall videos when they exist |
| `defaultFit` | `Fit`, `Fill` or `Blur` | `Fit` | Framing for new clips |
| `showSafeAreas` | bool | false | |
| `masterVolumeDb` | number | 0 | |
| `videoCodec` | string | `"H.264"` | `H.264`, `HEVC`, `AV1`, `VP9`, `ProRes 422`, `ProRes 4444`, `DNxHR` (HQ, or HQX at 10 bits), or an image format for sequences |
| `codecProfile` | string | `"Auto"` | |
| `rateControl`, `quality` | string, int | `"Variable bitrate"`, 20 | `Constant quality` uses `quality` instead of the bitrate |
| `bitDepth` | int | 8 | 8 or 10 |
| `exportFrameRate` | number | 0 | 0 exports at `framesPerSecond` |
| `audioCodec` | string | `"Auto"` | `Auto`, `AAC`, `Opus` or `PCM` |
| `exportAlpha` | bool | false | Keep transparency in ProRes 4444, VP9 and PNG or TIFF sequences |
| `captionExport` | string | `"Burn in"` | `Burn in`, `Sidecar file` (written beside the video) or `Off` |
| `loudnessTarget` | number | 0 | Integrated LUFS the export is normalized to. 0 leaves the level alone |
| `buses` | array of `{ id, name, volumeDb, mute, effects }` | [] | Mixer buses. Tracks reach them through `sends` and `outputBus` |
| `masterEffects` | array of effects | [] | Run on the whole mix |
| `assets` | array of media | [] | |
| `bins` | array of strings | [] | Bin paths in the media pool, nested with `/`, such as `Footage/Day 1`. Empty bins are kept here |
| `markers` | array of markers | [] | |
| `tracks` | array of tracks | V1 and A1 | Video tracks come first, top layer first |
| `rangeIn`, `rangeOut` | number or null | null | The marked in/out range |
| `openSequenceId`, `openSequenceName` | GUID, string | empty, `"Main timeline"` | Which timeline `tracks` holds. The main timeline's id is all zeros |
| `sequences` | array of `{ id, name, tracks }` | [] | Every other timeline in the project, the main one included when another is open |
| `multicams` | array of GUIDs | [] | Timelines in `sequences` that are multicam clips. Each video track is an angle, V1 first, and each audio track an angle's sound |
| `stills` | array of `{ id, name, imagePath, grade }` | [] | The gallery. `imagePath` is a PNG in the app's data folder and `grade` is a copy of the clip's `Color` and `Lut` effects when the still was grabbed |
| `smartCache` | bool | false | Render sections that play slower than real time into the cache after playback stops |

## Media

| Property | Type | Notes |
|---|---|---|
| `id` | GUID | Clips point at this |
| `name` | string | |
| `filePath` | string | Path to the source file. Absolute normally; collected projects use paths relative to the project file, and a missing absolute path is also looked for next to the project and in its `Media` folder |
| `markIn`, `markOut` | number or null | The source viewer's in and out, used by insert and overwrite |
| `isSubclip` | bool | A subclip: it drops into the timeline with just `markIn` to `markOut` |
| `bin` | string | The bin it's filed in, empty for the top level |
| `label`, `favorite`, `notes` | string, bool, string | Colour label (`Red`, `Orange`, `Yellow`, `Green`, `Blue`, `Purple` or empty), favourite flag and free notes |
| `kind` | `Video`, `Audio` or `Image` | |
| `duration` | number | Seconds |
| `width`, `height`, `framesPerSecond`, `videoCodec`, `hasAudio` | | Filled in by probing; re-probed if missing |
| `beats` | array of numbers | Beat times in source seconds, from Find the beats. Clips and the playhead snap to them wherever the media is on the timeline |

Thumbnails, waveforms, decoded sound, cleaned-up voices, proxies, speech transcripts, object mask frames, gallery stills and the render cache live in `%LOCALAPPDATA%\Sequence`, not in the project.

## Track

| Property | Type | Notes |
|---|---|---|
| `kind` | `Video` or `Audio` | |
| `name` | string | `V1`, `A2` and so on |
| `clips` | array of clips | |
| `volumeDb`, `pan` | number | Audio tracks |
| `mute`, `solo`, `locked` | bool | |
| `group` | string | Tracks with the same non-empty group mute and lock together |
| `sends` | array of `{ busId, levelDb, preFader }` | Audio sent on to buses as well as the track's output |
| `outputBus` | GUID | The bus the track plays into instead of the master. All zeros is the master |
| `isCaptions` | bool | A caption track: its text clips are captions for import, export and the caption export setting |
| `target` | bool | Source edits land on the video and audio tracks marked as targets. One of each kind |
| `duck`, `duckDb` | bool, number | An audio track that turns down by `duckDb` (default -15) while the other, unducked tracks have sound |

## Clip

Every clip has `id`, `kind` (`Video`, `Audio`, `Image`, `Text`, `Sequence`, `Adjustment`, `Shape` or `Null`), `name`, `start` (position on the timeline), and `inPoint` and `outPoint` (the part of the source that plays, so the clip's length is `(outPoint - inPoint) / speed`, or `holdSeconds` for a freeze frame). Media clips also have `assetId` and `filePath`. A video clip and its sound share a non-empty `linkId`.

| Group | Properties |
|---|---|
| Transitions and fades | `transition` (`None`, `Fade`, `Dissolve`, `SlideLeft`, `SlideRight`, `WipeLeft`, `WipeRight`, `WipeUp`, `WipeDown`, `Iris`, `ClockWipe`, `PushLeft`, `PushRight`, `PushUp`, `PushDown`, `ZoomIn`, `WhipLeft`, `WhipRight`, `BlurDissolve`, `Glitch`, `DipToBlack`, `DipToWhite`), `transitionSeconds`, `fadeInSeconds`, `fadeOutSeconds`, `crossfadeSeconds`, `crossfadeCurve` (`EqualPower`, `Linear`, `Exponential`) |
| Audio | `volume` (1 is unchanged), `pan` (-1 to 1), `fadeInCurve`, `fadeOutCurve` (`Linear`, `EqualPower`, `Exponential`, `SCurve`), `lowEq`, `midEq`, `highEq`, `highPassHz`, `lowPassHz`, `noiseGate`, `noiseGateThresholdDb`, `compressor`, `compressorThresholdDb`, `compressorRatio`, `compressorAttackMs`, `compressorReleaseMs`, `compressorMakeupDb`, `limiter`, `limiterCeilingDb`, `room`, `voiceIsolation` (0 to 1), `voiceModel` (a plugin's audio model id, empty for the built-in one), `dialogueLeveler` |
| Framing | `fit` (`Fit`, `Fill`, `Blur`), `zoom`, `focalX`, `focalY` (0 to 1 across the frame), `keyframes` (list of `{ time, x, y }` in source seconds) |
| Transform | `opacity` (0 to 1), `rotation` (degrees), `offsetX`, `offsetY` (fractions of the frame), `anchorX`, `anchorY` (the pivot, 0 to 1 across the layer), `parentId` (another clip whose transform this one follows), `curvedPath`, `motionBlur`, `shutter` (degrees, 1 to 720) |
| Look | `effects` (below), `masks` (below), `blend` (`Normal`, `Add`, `Multiply`, `Screen`, `Overlay`, `SoftLight`, `Darken`, `Lighten`, `Difference`), `matte` (`None`, `Alpha`, `AlphaInverted`, `Luma`, `LumaInverted`, taken from the track above) |
| Shape | `shape`: `{ width, height, fill, fillOpacity, stroke, strokeWidth, paths }`, where each path is `{ kind, points, corner, operation }`, `kind` is `Rectangle`, `Ellipse` or `Pen` and `operation` is `Union`, `Subtract`, `Intersect` or `Exclude` |
| Time | `speed` (1 is normal), `reverse`, `holdSeconds` (above 0 makes a freeze frame of the `inPoint` frame), `frameBlend`, `opticalFlow`, `preservePitch` |
| Animation | `animation`: list of `{ property, time, value, easing }`. `time` is seconds from the clip's start on the timeline, `easing` is `Smooth`, `Linear`, `Hold`, `Bezier`, `EaseIn`, `EaseOut`, `Overshoot`, `Elastic` or `Bounce`; Bézier keys also carry `outTime`, `outValue`, `inTime` and `inValue`, the handles as offsets from the key. Effect parameters animate under the property name `fx:<effect id without dashes>:<parameter>`. `Speed` keys shape a ramp that still covers the clip's source; `Time` keys map timeline time to source time directly |
| Nesting | `sequenceId` on clips of kind `Sequence` (a compound clip); `inPoint` and `outPoint` are times inside that timeline. On a multicam clip `angle` picks the video track that shows and `audioAngle` the audio track that plays, -1 to follow the picture. Clips of kind `Adjustment` apply their transform and opacity to everything below them |
| Rendered in place | `original`: the clip as it was before Render in place, as clip JSON, so it can be restored |
| Expressions | `expressions`: property name to expression text, evaluated every frame on top of the keyframed value |
| Text | `text`, `fontFamily`, `fontSize`, `textColor`, `textBold`, `textItalic`, `textAlignment` (`Left`, `Center`, `Right`), `textOpacity`, `outline`, `textOutline`, `textBackground`, `textBackgroundColor`, `textBackgroundOpacity`, `textPadding`, `positionX`, `positionY` (0 to 1 across the frame), `textTracking`, `textLineSpacing`, `textKerning`, `textGradient`, `textColor2`, `textGradientAngle`, `textOutlineColor`, `textStroke2`, `textStroke2Color`, `textShadow`, `textShadowColor`, `textShadowOpacity`, `textShadowBlur`, `textShadowDistance`, `textShadowAngle`, `textReveal` and `textExit` (`None`, `Typewriter`, `Pop`, `Rise`, `Fade`, `Drop`, `Slide`, `Bounce`, `Stamp`, `Flicker`, `Wave`), `textRevealUnit` (`Character`, `Word`, `Line`), `textRevealSeconds`, `textKaraoke` (light up the word being said), `textHighlightColor`, `wordTimes` (when each word starts, in seconds from the clip's start; captions made from speech fill it, and without it the words step through evenly) |

### Effects

Each effect in `effects`, a bus's `effects` or `masterEffects` is `{ id, kind, values, enabled }`, plus:

- `values`: parameter name to number. Missing parameters take their defaults.
- `linkId`: effects with the same non-empty `linkId` are shared, and changing one changes them all.
- `path`: a `.cube` file for `Lut`, or a `.vst3` plugin for `Vst3`.
- `curves`: for `Color`, channel name to a list of `{ x, y }` points.
- `limitToMask`: the effect applies only inside the clip's masks.

`kind` is a built-in name (`Color`, `Lut`, `Blur`, `Glow`, `Sharpen`, `Grain`, `Vignette`, `Distort`, `Chromatic`, `Key`, `AudioEq`, `AudioHighPass`, `AudioLowPass`, `AudioGate`, `AudioCompressor`, `AudioLimiter`, `AudioReverb`, `ParametricEq`, `DeEsser`, `NoiseReduction`, `Vst3`) or `plugin:<id>` for a plugin's effect. A project that names a plugin effect that isn't installed keeps it and skips it.

### Masks

Each mask is `{ id, name, points, keys, feather, expansion, opacity, invert, mode, forEffects }`. `points` are `{ x, y, inX, inY, outX, outY }` across the frame from 0 to 1, with Bézier handles; `keys` are `{ time, points }` for animated masks. `mode` is `Add`, `Subtract` or `Intersect`.

An object mask has a `model` instead of points: `similar-colour` for the built-in one or a plugin's mask model id, with `hintX`, `hintY` (where the subject was clicked, 0 to 1 across the source frame), `hintTime` (the source second it was clicked on) and `tolerance`. Its frames are a cache worked out from those, so a project opened elsewhere needs Analyse pressed once.

## Marker

`id`, `time`, `name` and `color` (a `#RRGGBB` string).

## Autosave

Autosaves are full project files kept in `%LOCALAPPDATA%\Sequence\Recovery`, named after a hash of the project's path. They never overwrite the project itself.
