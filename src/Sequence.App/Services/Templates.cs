using Sequence.App.Models;

namespace Sequence.App.Services;

public sealed record TemplateField(Guid ClipId, string Label, string Text);

public static class ProjectPresets
{
    public static string Folder => Path.Combine(Config.DataFolder, "Presets");

    public static IReadOnlyList<PlatformPreset> All()
    {
        List<PlatformPreset> Found = [];
        if (Directory.Exists(Folder))
        {
            foreach (string FilePath in Directory.GetFiles(Folder, $"*{Config.ProjectExtension}").Order())
            {
                try
                {
                    ProjectState Saved = ProjectService.Deserialize(File.ReadAllText(FilePath));
                    Found.Add(new PlatformPreset(Path.GetFileNameWithoutExtension(FilePath), "Your preset", Saved.CanvasWidth, Saved.CanvasHeight, Saved.FramesPerSecond, Saved.VideoBitrateKbps, Saved.AudioBitrateKbps) { FilePath = FilePath });
                }
                catch (Exception Error) when (Error is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
                {
                }
            }
        }

        return Found;
    }

    public static void Save(ProjectState Project, string FilePath)
    {
        ProjectState Preset = ProjectService.Deserialize(ProjectService.Serialize(Project));
        Preset.Assets.Clear();
        Preset.Sequences.Clear();
        Preset.Markers.Clear();
        Preset.OpenSequenceId = Guid.Empty;
        Preset.OpenSequenceName = "Main timeline";
        Preset.RangeIn = Preset.RangeOut = null;
        Preset.CoverImagePath = null;
        foreach (Track Lane in Preset.Tracks)
        {
            Lane.Clips.Clear();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, ProjectService.Serialize(Preset));
    }

    public static ProjectState Start(PlatformPreset Preset, string Name)
    {
        ProjectState Project = ProjectService.Deserialize(File.ReadAllText(Preset.FilePath!));
        Project.ProjectName = Name;
        return Project;
    }
}

public static class Templates
{
    public static string Folder => Path.Combine(Config.DataFolder, "Templates");

    public static IReadOnlyList<ProjectState> All()
    {
        List<ProjectState> Found = [.. BuiltIn()];
        if (Directory.Exists(Folder))
        {
            foreach (string FilePath in Directory.GetFiles(Folder, $"*{Config.TemplateExtension}").Order())
            {
                try
                {
                    Found.Add(ProjectService.Deserialize(File.ReadAllText(FilePath)));
                }
                catch (Exception Error) when (Error is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
                {
                }
            }
        }

        return Found;
    }

    public static ProjectState Capture(ProjectState Project, IReadOnlyCollection<TimelineClip> Clips, string Name)
    {
        double First = Clips.Min(Clip => Clip.Start);
        ProjectState Template = new() { ProjectName = Name, CanvasWidth = Project.CanvasWidth, CanvasHeight = Project.CanvasHeight };
        Template.Tracks.Clear();
        foreach (Track Track in Project.Tracks.Where(Track => Track.Kind == TrackKind.Video))
        {
            List<TimelineClip> Kept = Track.Clips.Where(Clips.Contains).ToList();
            if (Kept.Count == 0)
            {
                continue;
            }

            Track Copy = new() { Name = $"V{Template.Tracks.Count + 1}", Kind = TrackKind.Video };
            foreach (TimelineClip Clip in Kept)
            {
                TimelineClip Moved = Clip.Clone();
                Moved.Id = Clip.Id;
                Moved.Start = Clip.Start - First;
                Moved.IsSelected = false;
                Copy.Clips.Add(Moved);
            }

            Template.Tracks.Add(Copy);
        }

        return Template;
    }

    public static void Save(ProjectState Template, string FilePath) => File.WriteAllText(FilePath, ProjectService.Serialize(Template));

    public static IReadOnlyList<TemplateField> Fields(ProjectState Template) => Template.Tracks
        .SelectMany(Track => Track.Clips)
        .Where(Clip => Clip.Kind == MediaKind.Text)
        .Select(Clip => new TemplateField(Clip.Id, Clip.Name, Clip.Text))
        .ToList();

    public static List<TimelineClip> Insert(ProjectState Project, ProjectState Template, IReadOnlyDictionary<Guid, string> Values, double At, Func<Track> NewTrack)
    {
        ProjectState Copy = ProjectService.Deserialize(ProjectService.Serialize(Template));
        Dictionary<Guid, Guid> Renamed = Copy.Tracks.SelectMany(Track => Track.Clips).ToDictionary(Clip => Clip.Id, _ => Guid.NewGuid());
        double ScaleX = Project.CanvasWidth / (double)Math.Max(1, Template.CanvasWidth);
        List<TimelineClip> Placed = [];
        foreach (Track Source in Copy.Tracks.AsEnumerable().Reverse())
        {
            Track Target = NewTrack();
            foreach (TimelineClip Clip in Source.Clips)
            {
                if (Values.TryGetValue(Clip.Id, out string? Text))
                {
                    Clip.Text = Text;
                }

                Clip.Id = Renamed[Clip.Id];
                Clip.ParentId = Renamed.GetValueOrDefault(Clip.ParentId);
                Clip.Start += At;
                if (Clip.Shape is { } Style && ScaleX != 1)
                {
                    Style.Width *= ScaleX;
                    Style.Height *= ScaleX;
                }

                if (Clip.Kind == MediaKind.Text && ScaleX != 1)
                {
                    Clip.FontSize *= ScaleX;
                }

                Target.Clips.Add(Clip);
                Placed.Add(Clip);
            }
        }

        return Placed;
    }

    public static IEnumerable<ProjectState> BuiltIn()
    {
        ProjectState Lower = new() { ProjectName = "Lower third", CanvasWidth = 1920, CanvasHeight = 1080 };
        Lower.Tracks.Clear();
        TimelineClip Bar = new()
        {
            Kind = MediaKind.Shape,
            Name = "Bar",
            OutPoint = 5,
            OffsetX = -0.22,
            OffsetY = 0.33,
            Shape = new ShapeStyle { Width = 760, Height = 150, Fill = "#111111", FillOpacity = 0.82 },
            Animation =
            [
                new PropertyKeyframe("OffsetX", 0, -0.72, KeyEasing.Bezier, 0.15, 0, 0.3, 0),
                new PropertyKeyframe("OffsetX", 0.6, -0.22),
                new PropertyKeyframe("Opacity", 4.4, 1),
                new PropertyKeyframe("Opacity", 5, 0)
            ]
        };
        TimelineClip Name = new()
        {
            Kind = MediaKind.Text,
            Text = "Your name",
            Name = "Name",
            OutPoint = 5,
            Start = 0.25,
            FontSize = 64,
            PositionX = 0.29,
            PositionY = 0.8,
            TextAlignment = TextAlignmentMode.Left,
            Outline = false,
            TextReveal = TextReveal.Rise,
            TextRevealUnit = TextUnit.Character,
            TextRevealSeconds = 0.6,
            FadeOutSeconds = 0.6
        };
        TimelineClip Role = new()
        {
            Kind = MediaKind.Text,
            Text = "What you do",
            Name = "Title",
            OutPoint = 4.5,
            Start = 0.5,
            FontSize = 38,
            TextBold = false,
            TextColor = "#FFE14D",
            PositionX = 0.29,
            PositionY = 0.865,
            TextAlignment = TextAlignmentMode.Left,
            Outline = false,
            TextReveal = TextReveal.Fade,
            TextRevealUnit = TextUnit.Word,
            TextRevealSeconds = 0.5,
            FadeOutSeconds = 0.5
        };
        Lower.Tracks.Add(new Track { Name = "V1", Kind = TrackKind.Video, Clips = [Name, Role] });
        Lower.Tracks.Add(new Track { Name = "V2", Kind = TrackKind.Video, Clips = [Bar] });
        yield return Lower;

        ProjectState Title = new() { ProjectName = "Word pop title", CanvasWidth = 1920, CanvasHeight = 1080 };
        Title.Tracks.Clear();
        Title.Tracks.Add(new Track
        {
            Name = "V1",
            Kind = TrackKind.Video,
            Clips =
            [
                new TimelineClip { Kind = MediaKind.Text, Name = "Title", Text = "Big news today", OutPoint = 4, FontSize = 140, TextReveal = TextReveal.Pop, TextRevealUnit = TextUnit.Word, TextRevealSeconds = 0.8, TextShadow = true, FadeOutSeconds = 0.4 }
            ]
        });
        yield return Title;

        ProjectState Typed = new() { ProjectName = "Typewriter", CanvasWidth = 1920, CanvasHeight = 1080 };
        Typed.Tracks.Clear();
        Typed.Tracks.Add(new Track
        {
            Name = "V1",
            Kind = TrackKind.Video,
            Clips =
            [
                new TimelineClip { Kind = MediaKind.Text, Name = "Line", Text = "Once upon a time…", OutPoint = 5, FontSize = 90, FontFamily = "Consolas", TextBold = false, TextReveal = TextReveal.Typewriter, TextRevealUnit = TextUnit.Character, TextRevealSeconds = 1.6 }
            ]
        });
        yield return Typed;
    }
}
