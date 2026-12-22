using Sequence.App;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

internal static class EditChecks
{
    public static void Run()
    {
        CheckProjectImport();
        Retiming();
        SelectionAndRipple();
        SourceEdits();
        TrimTools();
        Magnetic();
        ExportEstimate();
        Check(new Track { Name = "A2", Kind = TrackKind.Audio }.LongName == "Audio 2" && new Track { Name = "Voice", Kind = TrackKind.Audio }.LongName == "Voice"
            && new Track { Name = "V", Kind = TrackKind.Video }.LongName == "V", "Tracks with their own names should show those names in full");
        Keyframes();
        SharedEdits();
        Repairs();
        ExportGraph();
        Nesting();
    }

    private static void Repairs()
    {
        MainViewModel Editor = Timeline((0, 0, 10));
        Editor.RemoveRange(4, 5, true);
        List<IGrouping<Guid, TimelineClip>> Pairs = [.. Editor.Project.AllClips.GroupBy(Clip => Clip.LinkId)];
        Check(Pairs.Count == 2 && Pairs.All(Pair => Pair.Key != Guid.Empty && Pair.Count() == 2 && Pair.Select(Clip => Clip.Kind).Distinct().Count() == 2),
            "Cutting a stretch out of linked clips should leave each piece of picture linked to its own sound");

        TimelineClip Long = new() { Start = 0, OutPoint = 10 };
        TimelineClip Short = new() { Start = 0, OutPoint = 5 };
        List<(double From, double To)> Shared = MainViewModel.SharedSilences([(Long, [(2, 4), (6, 8)]), (Short, [(1, 3)])]);
        Check(Shared.SequenceEqual([(2.0, 3.0), (6.0, 8.0)]), $"A silence should only count where every clip playing at that moment is quiet, got {string.Join(", ", Shared)}");

        double[] Flicker = [.. Enumerable.Range(0, 30).Select(Index => Index % 2 == 0 ? 100.0 : 120.0)];
        double[] Gains = MainViewModel.SteadyGains(Flicker, 3);
        double[] Evened = [.. Flicker.Zip(Gains, (Level, Gain) => Level * Gain)];
        Check(Evened.Skip(3).SkipLast(3).Max() - Evened.Skip(3).SkipLast(3).Min() < 3, $"Deflicker should even out brightness that jumps every frame, still spread {Evened.Max() - Evened.Min():0.0}");

        TimelineClip Sung = new() { Kind = MediaKind.Text, Text = "one two three", OutPoint = 3, WordTimes = [0, 1, 2.5] };
        Check(Sung.SpokenWord(3, 0.5) == 0 && Sung.SpokenWord(3, 1.2) == 1 && Sung.SpokenWord(3, 2.6) == 2 && Sung.SpokenWord(4, 2.9) == 3 && Sung.Clone().WordTimes is [0, 1, 2.5],
            "Karaoke should light the word being said, or step evenly when the words were edited");
        TimelineClip Later = MainViewModel.SplitClip(Sung, 1.5);
        Check(Later.SpokenWord(3, 0.1) == 1 && Later.SpokenWord(3, 1.1) == 2 && Sung.SpokenWord(3, 1.2) == 1, "Splitting a karaoke caption should keep each half lighting the right words");
    }

    private static void Nesting()
    {
        MainViewModel Editor = Timeline((0, 0, 2), (2, 10, 13), (5, 20, 21));
        List<TimelineClip> Clips = Video(Editor);
        Clips[1].Zoom = 1.5;
        Clips[2].Animation = [new("Opacity", 0, 0.2), new("Opacity", 1, 1)];
        double[] Times = [0.5, 2.25, 4.9, 5.5];
        List<string> Before = Times.Select(Time => Describe(RenderPlan.At(Editor.Project, Time))).ToList();
        List<string> SoundBefore = Sounds(Editor.Project);
        Editor.Select([Clips[1], Clips[2]], Clips[1]);
        Editor.NestSelection();
        TimelineClip Compound = Video(Editor).Single(Clip => Clip.Kind == MediaKind.Sequence);
        Check(Editor.Project.Sequences.Count == 1 && Near(Compound.Start, 2) && Near(Compound.Duration, 4) && Editor.Project.Tracks[1].Clips.Count == 1,
            "Nesting should move the clips and their sound into a compound clip of the same length");
        Check(Times.Select(Time => Describe(RenderPlan.At(Editor.Project, Time))).SequenceEqual(Before), "A compound clip should render exactly like its contents laid out flat");
        Check(Sounds(ProjectService.Flatten(Editor.Project)).SequenceEqual(SoundBefore), "A compound clip's sound should flatten to the same clips");
        ProjectState Saved = ProjectService.Deserialize(ProjectService.Serialize(Editor.Project));
        Check(Saved.FormatVersion == 2 && Saved.Sequences.Count == 1 && new ProjectState().FormatVersion == 1, "Projects with extra timelines should save as format 2, others stay at 1");
        bool Refused = false;
        try
        {
            ProjectService.Deserialize(ProjectService.Serialize(Editor.Project).Replace("\"formatVersion\": 2", "\"formatVersion\": 3"));
        }
        catch (InvalidDataException)
        {
            Refused = true;
        }

        Check(Refused, "A project from a newer format should be refused");

        Editor.OpenSequence(Compound.SequenceId);
        Check(Editor.IsNested && Video(Editor).Count == 2 && Editor.Timelines.Count == 2, "Opening a compound clip should show its contents");
        Video(Editor)[0].Zoom = 1.2;
        Editor.OpenSequence(Guid.Empty);
        Check(!Editor.IsNested && RenderPlan.At(Editor.Project, 2.25)[0].Destination.Width > 1920 * 1.15, "Edits inside a compound clip should show on the main timeline");
        Editor.SelectedClip = Video(Editor).Single(Clip => Clip.Kind == MediaKind.Sequence);
        Editor.BreakApart();
        Check(Video(Editor).Count == 3 && Editor.Project.Sequences.Count == 0 && Editor.Project.Tracks[1].Clips.Count == 3, "Breaking a compound clip apart should put its clips back");

        Editor = Timeline((0, 0, 4));
        Editor.PlayheadSeconds = 0;
        Editor.AddAdjustmentLayer();
        TimelineClip Adjustment = Editor.SelectedClip!;
        Adjustment.Zoom = 2;
        Adjustment.Opacity = 0.5;
        Layer Under = RenderPlan.At(Editor.Project, 1).Single();
        Check(Near(Under.Destination.Width, 3840) && Near(Under.Destination.X, -960) && Near(Under.Alpha, 0.5), "An adjustment layer should scale and fade everything under it");

        Editor = Timeline((0, 0, 4));
        Track First = Editor.Project.Tracks[0];
        Editor.GroupWithNext(First);
        First.Mute = true;
        Editor.SyncGroup(First);
        Check(Editor.Project.Tracks[1].Mute && First.Group == Editor.Project.Tracks[1].Group && First.Group.Length > 0, "Muting a grouped track should mute the whole group");
    }

    internal static string Describe(IEnumerable<Layer> Layers) => string.Join(";", Layers.Select(Layer => $"{Layer.Clip.Id}@{Layer.SourceTime:0.####} {Layer.Destination} {Layer.Alpha:0.####} {Layer.Rotation:0.##}"));

    internal static List<string> Sounds(ProjectState Project) => Project.Tracks.Where(Track => Track.Kind == TrackKind.Audio).SelectMany(Track => Track.Clips)
        .Select(Clip => $"{Clip.Start:0.###}/{Clip.InPoint:0.###}/{Clip.OutPoint:0.###}").Order().ToList();

    private static void CheckProjectImport()
    {
        MainViewModel Editor = Timeline((0, 0, 2));
        MediaAsset Shared = Editor.Project.Assets[0];
        ProjectState Other = new() { ProjectName = "Harbour cut" };
        MediaAsset Same = new() { Name = "Camera", FilePath = Shared.FilePath, Kind = MediaKind.Video, Duration = 100 };
        MediaAsset Fresh = new() { Name = "Drone", FilePath = Path.Combine(AppContext.BaseDirectory, "drone.mp4"), Kind = MediaKind.Video, Duration = 50 };
        Other.Assets.Add(Same);
        Other.Assets.Add(Fresh);
        Other.Tracks[0].Clips.Add(new TimelineClip { AssetId = Same.Id, FilePath = Same.FilePath, Kind = MediaKind.Video, Start = 0, OutPoint = 3 });
        Other.Tracks[0].Clips.Add(new TimelineClip { AssetId = Fresh.Id, FilePath = Fresh.FilePath, Kind = MediaKind.Video, Start = 3, OutPoint = 2 });
        Other.Tracks[0].Clips.Add(new TimelineClip { Kind = MediaKind.Text, Text = "Welcome to the harbour", Start = 5, OutPoint = 2 });
        Editor.ImportProject(ProjectService.Relink(Other));
        SequenceState Brought = Editor.Project.Sequences.Single();
        Check(Editor.Project.Assets.Count == 2 && Brought.Tracks[0].Clips[0].Asset == Shared && Brought.Tracks[0].Clips[1].Asset == Fresh,
            "Importing a project should bring its timeline and only the media this project doesn't have yet");
        Check(Editor.FindNext("harbour") && Editor.Project.OpenSequenceId == Brought.Id && Editor.SelectedClip?.Text.Contains("harbour") == true,
            "Search should find a word in a text clip on another timeline and open it");

        Editor.Project.FramesPerSecond = 25;
        Editor.Project.Buses.Add(new AudioBus { Name = "Dialogue" });
        string PresetPath = Path.Combine(ProjectPresets.Folder, $"Smoke preset{Config.ProjectExtension}");
        ProjectPresets.Save(Editor.Project, PresetPath);
        PlatformPreset Listed = ProjectPresets.All().Single(Preset => Preset.FilePath == PresetPath);
        ProjectState Started = ProjectPresets.Start(Listed, "From preset");
        Check(Started.ProjectName == "From preset" && Started.FramesPerSecond == 25 && Started.Buses.Single().Name == "Dialogue" && !Started.EveryClip.Any() && Started.Assets.Count == 0,
            "A project preset should keep the settings, tracks and buses but none of the media or clips");
        File.Delete(PresetPath);
    }

    internal static MainViewModel Timeline(params (double Start, double In, double Out)[] Clips)
    {
        MainViewModel Editor = new();
        Editor.Project.FramesPerSecond = 30;
        MediaAsset Asset = new() { Name = "Camera", FilePath = Environment.ProcessPath!, Kind = MediaKind.Video, Duration = 100, HasAudio = true, Width = 1920, Height = 1080, FramesPerSecond = 30 };
        Editor.Project.Assets.Add(Asset);
        foreach ((double Start, double In, double Out) in Clips)
        {
            Guid Link = Guid.NewGuid();
            Editor.Project.Tracks[0].Clips.Add(new TimelineClip { Asset = Asset, AssetId = Asset.Id, FilePath = Asset.FilePath, Kind = MediaKind.Video, Start = Start, InPoint = In, OutPoint = Out, LinkId = Link });
            Editor.Project.Tracks[1].Clips.Add(new TimelineClip { Asset = Asset, AssetId = Asset.Id, FilePath = Asset.FilePath, Kind = MediaKind.Audio, Start = Start, InPoint = In, OutPoint = Out, LinkId = Link });
        }

        Editor.NotifyTimelineChanged();
        return Editor;
    }

    internal static List<TimelineClip> Video(MainViewModel Editor) => [.. Editor.Project.Tracks[0].Clips.OrderBy(Clip => Clip.Start)];

    private static void Retiming()
    {
        TimelineClip Fast = new() { Kind = MediaKind.Video, InPoint = 0, OutPoint = 4, Speed = 2 };
        Check(Near(Fast.Duration, 2) && Near(Fast.SourceTimeAt(1), 2), "Double speed should halve the length and map time twice as fast");
        Fast.Reverse = true;
        Check(Near(Fast.SourceTimeAt(0), 4) && Near(Fast.SourceTimeAt(1), 2), "A reversed clip should start from its out point");
        TimelineClip Ramp = new() { Kind = MediaKind.Video, InPoint = 0, OutPoint = 4, Animation = [new("Speed", 0, 1, KeyEasing.Linear), new("Speed", 4, 3, KeyEasing.Linear)] };
        Check(Near(Ramp.SourceTimeAt(0), 0) && Near(Ramp.SourceTimeAt(Ramp.Duration), 4) && Ramp.SourceTimeAt(1) < 1, "A speed ramp should cover the whole source and start slowly");
        Check(Near(Curves.Integral([new("Speed", 0, 1, KeyEasing.Linear), new("Speed", 2, 3, KeyEasing.Linear)], 2), 4), "Integrating a linear speed ramp should give the area under it");

        MainViewModel Editor = Timeline((0, 0, 4));
        TimelineClip Clip = Video(Editor)[0];
        Editor.SelectedClip = Clip;
        Editor.SetSpeed(2);
        Check(Near(Clip.Duration, 2) && Editor.Selection.All(Item => Item.Speed == 2), "Changing speed should change the linked sound too");
        Editor.PlayheadSeconds = 1;
        Editor.Split();
        List<TimelineClip> Halves = Video(Editor);
        Check(Halves.Count == 2 && Near(Halves[0].OutPoint, 2) && Near(Halves[1].InPoint, 2) && Near(Halves[1].Start, 1), "Splitting a fast clip should cut the source at the right place");

        Editor = Timeline((0, 0, 4), (4, 10, 14));
        Editor.PlayheadSeconds = 1;
        Editor.SelectedClip = Video(Editor)[0];
        Editor.AddFreezeFrame();
        List<TimelineClip> Frozen = Video(Editor);
        Check(Frozen.Count == 4 && Frozen[1].IsFrozen && Near(Frozen[1].Duration, Config.FreezeSeconds) && Near(Frozen[2].Start, 1 + Config.FreezeSeconds) && Near(Frozen[2].InPoint, 1),
            "A freeze frame should hold the frame at the playhead and push the rest along");
    }

    private static void SelectionAndRipple()
    {
        MainViewModel Editor = Timeline((0, 0, 2), (2, 10, 13), (5, 20, 21));
        List<TimelineClip> Clips = Video(Editor);
        Editor.Select([Clips[0], Clips[1]], Clips[0]);
        Check(Editor.Selection.Count == 4, "Selecting clips should bring their linked sound along");
        Editor.DeleteSelected(true);
        Check(Editor.Project.Tracks.All(Track => Track.Clips.Count == 1 && Near(Track.Clips[0].Start, 0)), "Ripple deleting two clips should close both gaps on every linked track");
        Editor.Undo();
        Check(Editor.Project.Tracks[0].Clips.Count == 3, "Undo should bring back a multi-clip delete in one step");

        Editor = Timeline((0, 0, 2), (2, 10, 13));
        Editor.SelectedClip = Video(Editor)[0];
        Editor.CopySelection();
        Editor.PlayheadSeconds = 6;
        Editor.PasteClips(false);
        Check(Video(Editor).Count == 3 && Near(Video(Editor)[2].Start, 6) && Editor.Project.Tracks[1].Clips.Count == 3 && Editor.Selection.All(Clip => Clip.IsLinked),
            "Paste should drop the copied clip and its sound at the playhead, still linked to each other");
        Editor.PlayheadSeconds = 1;
        Editor.PasteClips(true);
        Check(Video(Editor).Count == 5 && Near(Video(Editor)[1].Start, 1) && Near(Video(Editor)[2].Start, 3) && Near(Video(Editor)[^1].Start, 8), "Paste insert should push everything after the playhead along");
    }

    private static void SourceEdits()
    {
        MainViewModel Editor = Timeline((0, 0, 2), (2, 10, 12));
        MediaAsset Asset = Editor.Project.Assets[0];
        Editor.SelectedAsset = Asset;
        Editor.SourceMode = true;
        Editor.SourcePlayhead = 30;
        Editor.MarkSource(true);
        Editor.SourcePlayhead = 31.5;
        Editor.MarkSource(false);
        Editor.SourceMode = false;
        Editor.PlayheadSeconds = 1;
        Editor.PlaceFromSource(SourceEdit.Insert);
        List<TimelineClip> Clips = Video(Editor);
        Check(Clips.Count == 4 && Near(Clips[1].Start, 1) && Near(Clips[1].InPoint, 30) && Near(Clips[1].Duration, 1.5) && Near(Clips[2].Start, 2.5) && Near(Clips[3].Start, 3.5),
            $"Insert should split at the playhead, add the marked source and push everything later, got {Describe(Clips)}");
        Editor.Undo();
        Editor.PlayheadSeconds = 1;
        Editor.PlaceFromSource(SourceEdit.Overwrite);
        Clips = Video(Editor);
        Check(Near(Clips[^1].Start, 2.5) && Near(Clips[^1].InPoint, 10.5) && Near(Editor.DurationSeconds, 4), "Overwrite should replace what was underneath without moving the rest");

        Editor = Timeline((0, 0, 10));
        Editor.PlayheadSeconds = 2;
        Editor.SetRangeIn();
        Editor.PlayheadSeconds = 5;
        Editor.SetRangeOut();
        Editor.Lift(false);
        Check(Video(Editor).Count == 2 && Near(Editor.DurationSeconds, 10), "Lift should leave a gap the size of the range");
        Editor.Undo();
        Editor.Lift(true);
        Check(Video(Editor).Count == 2 && Near(Editor.DurationSeconds, 7) && Near(Video(Editor)[1].InPoint, 5), "Extract should close the gap");
    }

    private static void TrimTools()
    {
        MainViewModel Editor = Timeline((0, 0, 4), (4, 20, 24));
        List<TimelineClip> Clips = Video(Editor);
        Editor.Roll(Clips[0], Clips[1], 1);
        Check(Near(Clips[0].OutPoint, 5) && Near(Clips[1].Start, 5) && Near(Clips[1].InPoint, 21) && Near(Clips[1].End, 8), "Rolling a cut should move it without changing the total length");

        Editor = Timeline((0, 5, 9));
        TimelineClip Clip = Video(Editor)[0];
        Editor.SelectedClip = Clip;
        Editor.Slip(15);
        Check(Near(Clip.InPoint, 5.5) && Near(Clip.OutPoint, 9.5) && Near(Clip.Start, 0), "Slip should move the source under a clip that stays put");

        Editor = Timeline((0, 0, 4), (4, 20, 24), (8, 40, 44));
        Clips = Video(Editor);
        Editor.Select([Clips[1]], Clips[1], false);
        Editor.Slide(30);
        Check(Near(Clips[1].Start, 5) && Near(Clips[0].End, 5) && Near(Clips[2].Start, 9) && Near(Clips[2].InPoint, 41) && Near(Clips[2].End, 12), "Slide should move a clip and trim its neighbours to match");

        Editor = Timeline((0, 0, 4), (4, 20, 24));
        Editor.PlayheadSeconds = 1;
        Editor.RippleTrimToPlayhead(true);
        Clips = Video(Editor);
        Check(Near(Clips[0].Start, 0) && Near(Clips[0].InPoint, 1) && Near(Clips[1].Start, 3), "Q should trim the start to the playhead and pull the rest back");
        Editor.PlayheadSeconds = 4;
        Editor.RippleTrimToPlayhead(false);
        Clips = Video(Editor);
        Check(Near(Clips[1].End, 4) && Near(Clips[1].Start, 3), "W should trim the end to the playhead");

        Editor = Timeline((0, 0, 4), (4, 20, 24));
        Editor.PlayheadSeconds = 3;
        Editor.ExtendEditToPlayhead();
        Check(Near(Video(Editor)[0].End, 3) && Near(Video(Editor)[1].InPoint, 19), "E should roll the nearest cut to the playhead");

        Editor = Timeline((1, 0, 4));
        Editor.SelectedClip = Video(Editor)[0];
        Editor.Nudge(-3);
        Editor.TrimSelection(false, 3);
        Check(Near(Video(Editor)[0].Start, 0.9) && Near(Video(Editor)[0].End, 5), "Nudging and trimming by frames should be frame-accurate");
    }

    private static void ExportEstimate()
    {
        MainViewModel Editor = new();
        Editor.ExportProgress = 0;
        long Start = System.Diagnostics.Stopwatch.GetTimestamp();
        long Second = System.Diagnostics.Stopwatch.Frequency;
        Check(Editor.ExportTimeLeft == "Working out the time left…", $"An export that's just started shouldn't guess yet, got {Editor.ExportTimeLeft}");
        Editor.Estimate(0.1, Start + 10 * Second);
        Check(Editor.ExportTimeLeft == "About 1 min 30 s left", $"A tenth done in ten seconds should leave about a minute and a half, got {Editor.ExportTimeLeft}");
        Editor.Estimate(0.2, Start + 20 * Second);
        Check(Editor.ExportTimeLeft == "About 1 min 20 s left", $"The estimate should count down as it goes, got {Editor.ExportTimeLeft}");
        Editor.ExportPaused = true;
        Check(Editor.ExportTimeLeft == "Paused", "A paused export should say so instead of a time");
        Editor.ExportPaused = false;
        Editor.ExportProgress = -1;
        Check(Editor.ExportTimeLeft == "", "The estimate should go away when the export ends");
    }

    private static void Magnetic()
    {
        MainViewModel Editor = Timeline((0, 0, 2), (2, 10, 13), (5, 20, 21));
        Editor.Magnetic = true;
        List<TimelineClip> Clips = Video(Editor);
        double Start = Clips[0].Start;
        Clips[0].Start = 6;
        Editor.RippleMove([(Clips[0], Start)]);
        Clips = Video(Editor);
        Check(Clips.Select(Clip => Clip.InPoint).SequenceEqual([10, 20, 0]) && Near(Clips[0].Start, 0) && Near(Clips[1].Start, 3) && Near(Clips[2].Start, 4),
            $"A magnetic move should close the old gap and insert at the drop point, got {string.Join(", ", Clips.Select(Clip => $"{Clip.InPoint}@{Clip.Start}"))}");
        Editor.SelectedClip = Clips[1];
        Editor.DeleteSelected(false);
        Check(Near(Video(Editor)[1].Start, 3), "Deleting with the magnetic timeline on should close the gap");

        Editor = Timeline((0, 0, 2), (2, 10, 13), (5, 20, 21));
        Editor.Magnetic = true;
        Clips = Video(Editor);
        Clips[0].Start = 1.5;
        Clips[1].Start = 3.5;
        Editor.RippleMove([(Clips[0], 0), (Clips[1], 2)]);
        Clips = Video(Editor);
        Check(Clips.Select(Clip => Clip.InPoint).SequenceEqual([0, 10, 20]) && Near(Clips[1].Start, 2) && Near(Clips[2].Start, 5),
            $"Nudging two clips together inside their own space shouldn't reorder anything, got {string.Join(", ", Clips.Select(Clip => $"{Clip.InPoint}@{Clip.Start}"))}");
        Clips[0].Start = 6;
        Clips[1].Start = 8;
        Editor.RippleMove([(Clips[0], 0), (Clips[1], 2)]);
        Clips = Video(Editor);
        Check(Clips.Select(Clip => Clip.InPoint).SequenceEqual([20, 0, 10]) && Near(Clips[1].Start, 1) && Near(Clips[2].Start, 3),
            $"Two clips dragged past a third should land after it in their own order, got {string.Join(", ", Clips.Select(Clip => $"{Clip.InPoint}@{Clip.Start}"))}");

        Editor = new MainViewModel();
        Track Subtitles = Editor.Project.Tracks[0];
        Editor.Project.Tracks[1].Clips.Add(new TimelineClip { Kind = MediaKind.Audio, FilePath = Environment.ProcessPath!, OutPoint = 3 });
        foreach (int Index in Enumerable.Range(0, 4))
        {
            Subtitles.Clips.Add(new TimelineClip { Kind = MediaKind.Text, Text = $"Line {Index}", Start = Index * 2, OutPoint = 2 });
        }

        Editor.SelectTrack(Subtitles);
        Check(Editor.Selection.Count == 4 && Editor.Selection.All(Clip => Clip.Kind == MediaKind.Text), "Selecting a track should select every clip on it and nothing else");
        Editor.SelectedClip!.TextShadow = true;
        Editor.SelectedClip.TextReveal = TextReveal.Typewriter;
        Editor.SelectedClip.TextTracking = 8;
        Check(Subtitles.Clips.All(Clip => Clip.TextShadow && Clip.TextReveal == TextReveal.Typewriter && Clip.TextTracking == 8),
            "Changing a title's shadow, tracking and animation should change every selected title");

        Editor = Timeline((0, 0, 2), (2, 10, 13));
        Editor.PixelsPerSecond = 100;
        Editor.PlayheadSeconds = 50;
        Track Lane = Editor.Project.Tracks[0];
        TimelineClip Second = Video(Editor)[1];
        Check(Near(Editor.Snap(2.2, [Second], Lane), 2) && Near(Editor.Snap(2.2, [Second]), 2.2) && Near(Editor.Snap(2.1, [Second]), 2),
            "Edges on the same track should pull from twice as far as other snap points");
        TimelineClip Keyed = Video(Editor)[0];
        Editor.SelectedClip = Keyed;
        PropertyKeyframe Dragged = new("Opacity", 0.75, 1);
        Keyed.Animation.Add(Dragged);
        Keyed.InPoint = 5;
        Keyed.OutPoint = 7;
        Keyed.Keyframes.Add(new FocalKeyframe(6.25, 0.5, 0.5));
        Check(Near(Editor.Snap(0.8, []), 0.75) && Near(Editor.Snap(1.2, []), 1.25) && Near(Editor.Snap(0.8, [Keyed]), 0.8), "The playhead and other clips should snap to keyframes, framing ones too");
        Check(Near(Editor.Snap(0.8, [], Held: new HashSet<PropertyKeyframe> { Dragged }), 0.8), "A keyframe being dragged shouldn't stick to where it was");
        foreach (int Frame in Enumerable.Range(0, 60))
        {
            Keyed.Animation.Add(new PropertyKeyframe("OffsetX", Frame / 30.0, 0));
        }

        Check(Near(Editor.Snap(1.93, []), 2) && Near(Editor.Snap(0.42, []), 0.42), "Keyframes on every frame shouldn't pull clips away from the cuts");
        Second.Start = 1.9;
        Check(Near(Editor.Abut([Second]), 0.1), "Dropping a clip a few frames over its neighbour should butt it up instead");
        Second.Start = 1;
        Check(Editor.Abut([Second]) == 0, "A big overlap is a real overwrite and should be left alone");
    }

    private static void Keyframes()
    {
        MainViewModel Editor = Timeline((0, 0, 10));
        TimelineClip Clip = Video(Editor)[0];
        Editor.SelectedClip = Clip;
        Editor.PlayheadSeconds = 1;
        Editor.ToggleKeyframe("Opacity");
        Editor.PlayheadSeconds = 3;
        Editor.Animated["Opacity"] = 0;
        Check(Clip.Animation.Count == 2 && Near(Clip.ValueAt("Opacity", 2, 1), 0.5) && Near(Clip.Opacity, 1), "Changing an animated setting should add a keyframe and leave the base value alone");
        ProjectState Plan = Editor.Project;
        Check(Near(RenderPlan.At(Plan, 2)[0].Alpha, 0.5), "The renderer should use the animated opacity");
        Editor.CopyKeyframes();
        Editor.PlayheadSeconds = 5;
        Editor.PasteKeyframes("Volume");
        Check(Clip.Animation.Count(Key => Key.Property == "Volume") == 2 && Near(Clip.ValueAt("Volume", 7, 9), 0), "Keyframes should paste onto another setting at the playhead");
        Editor.SelectedKeyframes.Clear();
        foreach (PropertyKeyframe Key in Clip.Animation.Where(Key => Key.Property == "Opacity").ToList())
        {
            Editor.SelectedKeyframes.Add(Key);
        }

        Editor.TransformKeyframes(2, 0, false);
        Check(Clip.Animation.Where(Key => Key.Property == "Opacity").Max(Key => Key.Time) is var Last && Near(Last, 5), "Scaling keyframes should stretch them in time");
        Editor.TransformKeyframes(1, 0, true);
        Check(Near(Clip.ValueAt("Opacity", 1, 1), 0) && Near(Clip.ValueAt("Opacity", 5, 1), 1), "Reversing keyframes should swap their order");
        Editor.PlayheadSeconds = 0;
        Editor.Split();
        Editor.PlayheadSeconds = 2;
        Editor.Split();
        TimelineClip Right = Video(Editor)[^1];
        Check(Near(Right.ValueAt("Opacity", 0, -1), Clip.ValueAt("Opacity", 2, -1)), "Splitting should keep animation lined up with the picture");
    }

    private static void SharedEdits()
    {
        MainViewModel Editor = Timeline((0, 0, 2), (2, 10, 12), (4, 20, 22));
        Editor.SelectAll();
        int Before = Editor.CanUndo ? 1 : 0;
        Editor.BeginGesture();
        Editor.Animated["Volume"] = 0.5;
        Editor.EndGesture();
        Check(Editor.Project.AllClips.Where(Clip => Clip.Kind == MediaKind.Audio).All(Clip => Near(Clip.Volume, 0.5)), "Changing a setting with many clips selected should change all of them");
        Editor.Undo();
        Check(Editor.Project.AllClips.Where(Clip => Clip.Kind == MediaKind.Audio).All(Clip => Near(Clip.Volume, 1)), "That change should undo in one step");
        Editor.SelectAll();
        Editor.Project.Tracks[1].Clips[0].Volume = 0.2;
        Check(Editor.ApplyExpression("Volume", "+0.3"), "Expressions should be accepted");
        Check(Near(Editor.Project.Tracks[1].Clips[0].Volume, 0.5) && Near(Editor.Project.Tracks[1].Clips[1].Volume, 1.3), "+0.3 should add to each clip's own value");
        Editor.ApplyExpression("Zoom", "*2");
        Check(Editor.Project.Tracks[0].Clips.All(Clip => Near(Clip.Zoom, 2)), "*2 should double each picture's scale");
        Editor.ResetProperty("Zoom");
        Check(Editor.Project.Tracks[0].Clips.All(Clip => Near(Clip.Zoom, 1)), "Reset should put a setting back to its default on every selected clip");
    }

    private static void ExportGraph()
    {
        MainViewModel Editor = Timeline((0, 0, 4), (2, 10, 14));
        List<TimelineClip> Sounds = [.. Editor.Project.Tracks[1].Clips.OrderBy(Clip => Clip.Start)];
        Editor.Project.Tracks[1].Clips.Remove(Sounds[1]);
        Sounds[0].Speed = 2;
        Sounds[0].PreservePitch = true;
        Sounds[0].Animation = [new("Volume", 0, 1), new("Volume", 1, 0), new("LowEq", 0, 0), new("LowEq", 1, 6)];
        IReadOnlyList<string> Arguments = FfmpegExportService.BuildArguments(Editor.Project, @"C:\Out\a.mp4", FfmpegExportService.Presets[1]);
        string Graph = Arguments[Arguments.ToList().IndexOf("-filter_complex") + 1];
        Check(Arguments.Contains(@"C:\Out\a.mix.wav") && Graph.Contains("[1:a]aresample=") && Graph.Contains("apad=whole_dur="), $"The export should read the mixed sound and pad it to the project length: {Graph}");
    }

    internal static string Describe(IEnumerable<TimelineClip> Clips) => string.Join(" | ", Clips.Select(Clip => $"{Clip.Start:0.###}+{Clip.Duration:0.###} in {Clip.InPoint:0.###}"));

    internal static bool Near(double Left, double Right) => Math.Abs(Left - Right) < 1e-6;

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
