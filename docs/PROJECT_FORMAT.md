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
| `colorSpace` | string | `"Rec. 709"` | |
| `encoderPreference` | string | `"Auto"` | `Auto`, `NVIDIA NVENC`, `Intel Quick Sync`, `AMD AMF` or `CPU (libx264)` |
| `renderThreads` | int | 0 | 0 lets FFmpeg decide |
| `previewQuality` | string | `"Auto"` | `Auto`, `Full`, `Half` or `Quarter`. Preview only; export always renders at full size |
| `useProxies` | bool | false | Preview reads small proxy copies of tall videos when they exist |
| `defaultFit` | `Fit`, `Fill` or `Blur` | `Fit` | Framing for new clips |
| `showSafeAreas` | bool | false | |
| `masterVolumeDb` | number | 0 | |
| `assets` | array of media | [] | |
| `markers` | array of markers | [] | |
| `tracks` | array of tracks | V1 and A1 | Video tracks come first, top layer first |
| `rangeIn`, `rangeOut` | number or null | null | The marked in/out range |
| `openSequenceId`, `openSequenceName` | GUID, string | empty, `"Main timeline"` | Which timeline `tracks` holds. The main timeline's id is all zeros |
| `sequences` | array of `{ id, name, tracks }` | [] | Every other timeline in the project, the main one included when another is open |

## Media

| Property | Type | Notes |
|---|---|---|
| `id` | GUID | Clips point at this |
| `name` | string | |
| `filePath` | string | Path to the source file. Absolute normally; collected projects use paths relative to the project file, and a missing absolute path is also looked for next to the project and in its `Media` folder |
| `markIn`, `markOut` | number or null | The source viewer's in and out, used by insert and overwrite |
| `kind` | `Video`, `Audio` or `Image` | |
| `duration` | number | Seconds |
| `width`, `height`, `framesPerSecond`, `videoCodec`, `hasAudio` | | Filled in by probing; re-probed if missing |

Thumbnails, waveforms, audio preview copies and proxies are caches in `%LOCALAPPDATA%\Sequence`, not part of the project.

## Track

| Property | Type | Notes |
|---|---|---|
| `kind` | `Video` or `Audio` | |
| `name` | string | `V1`, `A2` and so on |
| `clips` | array of clips | |
| `volumeDb`, `pan` | number | Audio tracks |
| `mute`, `solo`, `locked` | bool | |
| `group` | string | Tracks with the same non-empty group mute and lock together |

## Clip

Every clip has `id`, `kind` (`Video`, `Audio`, `Image`, `Text`, `Sequence` or `Adjustment`), `name`, `start` (position on the timeline), and `inPoint` and `outPoint` (the part of the source that plays, so the clip's length is `(outPoint - inPoint) / speed`, or `holdSeconds` for a freeze frame). Media clips also have `assetId` and `filePath`. A video clip and its sound share a non-empty `linkId`.

| Group | Properties |
|---|---|
| Transitions and fades | `transition` (`None`, `Fade`, `Dissolve`, `SlideLeft`, `SlideRight`), `transitionSeconds`, `fadeInSeconds`, `fadeOutSeconds`, `crossfadeSeconds`, `crossfadeCurve` (`EqualPower`, `Linear`, `Exponential`) |
| Audio | `volume` (1 is unchanged), `lowEq`, `midEq`, `highEq`, `highPassHz`, `lowPassHz`, `noiseGate`, `noiseGateThresholdDb`, `compressor`, `compressorThresholdDb`, `compressorRatio`, `compressorAttackMs`, `compressorReleaseMs`, `compressorMakeupDb`, `limiter`, `limiterCeilingDb`, `room` |
| Framing | `fit` (`Fit`, `Fill`, `Blur`), `zoom`, `focalX`, `focalY` (0 to 1 across the frame), `keyframes` (list of `{ time, x, y }` in source seconds) |
| Transform | `opacity` (0 to 1), `rotation` (degrees), `offsetX`, `offsetY` (fractions of the frame) |
| Time | `speed` (1 is normal), `reverse`, `holdSeconds` (above 0 makes a freeze frame of the `inPoint` frame), `frameBlend`, `preservePitch` |
| Animation | `animation`: list of `{ property, time, value, easing }`. `time` is seconds from the clip's start on the timeline, `easing` is `Smooth`, `Linear` or `Hold`. `Speed` keys shape a ramp that still covers the clip's source; `Time` keys map timeline time to source time directly |
| Nesting | `sequenceId` on clips of kind `Sequence` (a compound clip); `inPoint` and `outPoint` are times inside that timeline. Clips of kind `Adjustment` apply their transform and opacity to everything below them |
| Text | `text`, `fontFamily`, `fontSize`, `textColor`, `textBold`, `textItalic`, `textAlignment` (`Left`, `Center`, `Right`), `textOpacity`, `outline`, `textOutline`, `textBackground`, `textBackgroundColor`, `textBackgroundOpacity`, `textPadding`, `positionX`, `positionY` (0 to 1 across the frame) |

## Marker

`id`, `time`, `name` and `color` (a `#RRGGBB` string).

## Autosave

Autosaves are full project files kept in `%LOCALAPPDATA%\Sequence\Recovery`, named after a hash of the project's path. They never overwrite the project itself.
