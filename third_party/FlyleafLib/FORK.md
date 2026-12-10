# FlyleafLib fork

This is FlyleafLib from <https://github.com/SuRGeoNix/Flyleaf> at commit 477dd4633a5e60180bca79d3669db504e4a5c4d6 (published as FlyleafLib 3.12.7), licensed under the LGPL 3.0 in LICENSE.txt.

Sequence changes five files:

- `MediaFramework/MediaRenderer/SwapChain.cs` adds `Presenting`, which hands the finished back buffer to the host just before each present. Sequence copies it into a WPF `D3DImage`, so video composites like any other WPF element instead of sitting in its own window.
- `MediaPlayer/Player.Playback.cs` speeds up exact seeks while paused. A target up to 3 seconds ahead of the frame on screen is reached by decoding forward from where the decoder already is, so dragging the playhead forward shows nearly every frame. Other exact seeks go straight to the keyframe before the target, and only fall back to upstream's 3 second lead-in when the decoded frame lands past the target.
- `MediaFramework/MediaRenderer/VideoCache.cs` adds `PeekNext`, used by the forward seek to look at queued frames without taking them.
- `MediaFramework/MediaRenderer/Renderer.VP.cs` replaces a null-conditional on a pointer field, which needs C# 14, with an explicit check so the library builds with the .NET 8 SDK.
- `FlyleafLib.csproj` targets .NET 8 only.

To move to a newer upstream release, copy its `FlyleafLib` folder over this one and apply the same changes.
