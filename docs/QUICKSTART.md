# Quickstart

This takes you from a fresh install to an exported video in about ten minutes.

## Install

Download [SequenceSetup.exe](https://github.com/zlpds/Sequence/releases/latest/download/SequenceSetup.exe) from the latest release and run it. It installs to `%LOCALAPPDATA%\Programs\Sequence` for your user only, so it doesn't ask for admin rights. It adds a Start menu entry and asks what else to install: the AI app connector, voice isolation, speech to text (a 69 MB download) and a desktop shortcut. Everything starts ticked. Plugins > Manage plugins adds or removes any of them later. Updates keep whatever you chose and show the same small progress window as the rest of the app.

The installer isn't code-signed yet, so Windows SmartScreen may say it "protected your PC". Click **More info**, then **Run anyway**.

If you'd rather not install anything, the release also has a portable ZIP. Unzip it anywhere and run `Sequence.exe`.

The first time Sequence opens it asks two things. It can run a ten-second playback test that picks preview settings to suit your computer, and it can switch the keyboard shortcuts to Premiere Pro's or DaVinci Resolve's if you're used to those. **Help > Set up playback and shortcuts** brings it back.

Sequence needs Windows 10 or 11 on x64. Any graphics card with Direct3D 11 works, and NVIDIA, Intel and AMD cards also get hardware decoding and encoding.

## Make a project

Sequence opens on the projects screen. Click **New project**, give it a name and pick a frame shape: widescreen 1080p, vertical short, portrait 4:5, square, 4K or cinema. Click **Create project** and it's saved right away in `Documents\Sequence Projects`.

You can change the frame shape later from the viewer, and the frame rate and everything else from the sliders next to the project name in the title bar.

## Bring in footage

Drag video, audio and image files onto the media panel on the left, or press **Ctrl+I**. Thumbnails and waveforms fill in on their own.

Drag a clip from the media panel onto the timeline. Video with sound lands as a linked pair: the picture on a video track, the sound on an audio track below.

## Cut it together

| To | Do |
|---|---|
| Play and pause | **Space**, or **J** / **K** / **L** for back, stop, forward |
| Step a frame | **Left** / **Right** |
| Split at the playhead | **Ctrl+B** |
| Trim | Drag either edge of a clip |
| Delete and close the gap | **Shift+Del** |
| Trim to the playhead and close the gap | **Q** for the start, **W** for the end |
| Add a title | **Ctrl+T** |
| Undo | **Ctrl+Z** |

Select a clip and the inspector on the right shows its settings in three tabs: the clip itself, its **Effects**, and **Animate** for keyframes. Click the ◇ next to any slider to animate it, then move the playhead and change the value: each change adds or updates a keyframe. The diamond fills in (◆) when the playhead sits on a keyframe, and **[** and **]** jump between keyframes. **Shift+F3** opens the graph editor, where you can drag keys, pick the easing between them and shape it with handles. Keyframes also show on the selected clip in the timeline, where you can drag them and right-click them for easing.

The **Effects** tab next to Media lists every effect, transition and text animation, such as a typewriter that types a title out letter by letter. Drag one onto a clip, or select clips and double-click it. Clips snap to the edges of their neighbours on the same track from further away than to anything else, and a clip dropped a frame or two over its neighbour lines up against it instead of cutting into it.

You can also resize and rotate things right in the viewer: select an image, video or title, drag a corner of its box to resize it, or drag the round handle above the box to rotate it. Drag inside a logo or picture that is smaller than the frame to move it; on footage that fills the frame, dragging reframes the shot instead, and Shift-drag moves it. Hold **Shift** to rotate in 15° steps. On a title, resizing changes its text size, so to grow a title over time, click the ◇ next to **Size**, move the playhead and drag a corner again.

Coming from another editor? **File > Import a timeline from Premiere, Resolve or Final Cut** reads FCP7 XML, FCPXML, EDL and OpenTimelineIO. For spoken pieces, **Alt+T** opens the transcript: select the clips, press Transcribe, then delete words to cut them.

Press **F1** for a sheet with every shortcut on one page, **Ctrl+Shift+P** to find any command by name, and **Ctrl+Alt+K** to change the keys. If you're coming from Premiere Pro or DaVinci Resolve, the shortcuts window can switch to their layout. The full default list is in [SHORTCUTS.md](SHORTCUTS.md).

## Save

Press **Ctrl+S**. Sequence also autosaves every 30 seconds to a separate copy, so if it ever closes before you save, the project's card says "Unsaved changes" and you can restore it. **Ctrl+Alt+S** saves a numbered version alongside the original.

The **X** in the corner takes you from the editor back to your projects, asking about unsaved changes first. Click it again there, or use **File > Exit**, to quit.

## Export

Press **Ctrl+M** or click **Export** at the top right.

![Export settings](images/export-settings.png)

**Quality** is the main choice:

- **Fastest** copies untouched H.264 and HEVC straight into the file instead of re-encoding it. On a plain cuts-only edit from one camera this is close to instant.
- **Balanced** is the default and suits most uploads.
- **High quality** and **Smaller file** trade size for quality one way or the other.

Everything else is optional. **Loudness on export** set to -14 LUFS suits YouTube and most streaming sites. Click **Choose where to save** and the export goes into the render queue (File > Render queue). You can keep editing, or even close the project, while it renders. The bottom of the window shows how far along it is and about how long is left.

To export only part of the timeline, mark it with **I** and **O** and use File > Export marked range.

## Make a vertical short

1. Click the frame size above the viewer and pick **Vertical short**.
2. Choose what happens to clips that don't fit: crop to fill, fit over a blurred copy, or fit with black bars. Click **Apply**.
3. Drag any clip in the viewer to keep the subject in shot. Add keyframes to pan while it plays.

The safe zone overlay shades the areas that app buttons and captions usually cover.

## If something goes wrong

If Sequence hits an error it keeps running when it can, saves a recovery copy of your project and offers to send a crash report. If it closes outright, it offers the report the next time it opens. The report holds the error, the last few things you did and, if you leave it ticked, your Windows version, processor, memory and graphics card. You can read it before you send it. It's posted to Sequence's GitHub issues without your name and without signing in. **Help > Report a crash or problem** sends one at any time, and the logs are in `%LOCALAPPDATA%\Sequence\Crashes`.

## Next

- The [wiki](https://github.com/zlpds/Sequence/wiki) has guides for sound, effects and troubleshooting.
- [PLUGINS.md](PLUGINS.md) shows how to add your own commands and effects.
- Settings (**Ctrl+,** or the gear at the top left) has the theme, shortcuts, updates, memory limits and Discord status.
