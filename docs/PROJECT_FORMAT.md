# Project format

A `.sequence` file is UTF-8 JSON. Property names are camelCase, enums are written as their names (`"Video"`, `"Fill"`), times are in seconds, and IDs are GUIDs. Sequence writes the file atomically: it saves to a temporary file and renames it over the old one.

## Versions

`formatVersion` is the first property in every file. The current version is **1**.

- A file with no `formatVersion` is treated as version 1. Every project saved before 0.4.1 is in this shape.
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

## Media

| Property | Type | Notes |
|---|---|---|
| `id` | GUID | Clips point at this |
| `name` | string | |
| `filePath` | string | Absolute path to the source file |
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

## Clip

Every clip has `id`, `kind` (`Video`, `Audio`, `Image` or `Text`), `name`, `start` (position on the timeline), and `inPoint` and `outPoint` (the part of the source that plays, so the clip's length is `outPoint - inPoint`). Media clips also have `assetId` and `filePath`. A video clip and its sound share a non-empty `linkId`.

| Group | Properties |
|---|---|
| Transitions and fades | `transition` (`None`, `Fade`, `Dissolve`, `SlideLeft`, `SlideRight`), `transitionSeconds`, `fadeInSeconds`, `fadeOutSeconds`, `crossfadeSeconds`, `crossfadeCurve` (`EqualPower`, `Linear`, `Exponential`) |
| Audio | `volume` (1 is unchanged), `lowEq`, `midEq`, `highEq`, `highPassHz`, `lowPassHz`, `noiseGate`, `noiseGateThresholdDb`, `compressor`, `compressorThresholdDb`, `compressorRatio`, `compressorAttackMs`, `compressorReleaseMs`, `compressorMakeupDb`, `limiter`, `limiterCeilingDb`, `room` |
| Framing | `fit` (`Fit`, `Fill`, `Blur`), `zoom`, `focalX`, `focalY` (0 to 1 across the frame), `keyframes` (list of `{ time, x, y }` in source seconds) |
| Text | `text`, `fontFamily`, `fontSize`, `textColor`, `textBold`, `textItalic`, `textAlignment` (`Left`, `Center`, `Right`), `textOpacity`, `outline`, `textOutline`, `textBackground`, `textBackgroundColor`, `textBackgroundOpacity`, `textPadding`, `positionX`, `positionY` (0 to 1 across the frame) |

## Marker

`id`, `time`, `name` and `color` (a `#RRGGBB` string).

## Autosave

Autosaves are full project files kept in `%LOCALAPPDATA%\Sequence\Recovery`, named after a hash of the project's path. They never overwrite the project itself.
