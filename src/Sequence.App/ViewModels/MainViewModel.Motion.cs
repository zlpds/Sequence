using System.Collections.ObjectModel;
using System.Text.Json;
using Sequence.App.Models;

namespace Sequence.App.ViewModels;

public sealed record ParentChoice(Guid Id, string Name)
{
    public override string ToString() => Name;
}

public sealed record AnimationPreset(List<PropertyKeyframe> Keys, Dictionary<string, string> Expressions);

public sealed partial class MainViewModel
{
    private static string PresetFolder => Path.Combine(Config.DataFolder, "Presets", "Animation");

    public ObservableCollection<ExpressionView> ExpressionViews { get; } = [];

    private string LoudnessValue = "";

    public string Loudness
    {
        get => LoudnessValue;
        set => SetField(ref LoudnessValue, value);
    }

    private string LoudnessDetailValue = "Loudness of what's playing, in LUFS";

    public string LoudnessDetail
    {
        get => LoudnessDetailValue;
        set => SetField(ref LoudnessDetailValue, value);
    }

    public IReadOnlyList<ParentChoice> ParentChoices
    {
        get
        {
            List<ParentChoice> Choices = [new(Guid.Empty, "None")];
            if (SelectedClip is not { } Clip)
            {
                return Choices;
            }

            foreach (Track Track in Project.Tracks.Where(Track => Track.Kind == TrackKind.Video))
            {
                foreach (TimelineClip Candidate in Track.Clips.Where(Candidate => Candidate != Clip && (Candidate.IsVisual || Candidate.Kind == MediaKind.Text) && !Descends(Candidate, Clip)))
                {
                    Choices.Add(new ParentChoice(Candidate.Id, $"{Candidate.Name} ({Track.Name})"));
                }
            }

            return Choices;
        }
    }

    private bool Descends(TimelineClip Candidate, TimelineClip Ancestor)
    {
        TimelineClip? Current = Candidate;
        for (int Depth = 0; Current is not null && Depth < Config.MaximumNesting; Depth++)
        {
            if (Current.ParentId == Ancestor.Id)
            {
                return true;
            }

            Current = Current.ParentId == Guid.Empty ? null : Project.EveryClip.FirstOrDefault(Item => Item.Id == Current.ParentId);
        }

        return false;
    }

    public Guid SelectedParent
    {
        get => SelectedClip?.ParentId ?? Guid.Empty;
        set
        {
            if (SelectedClip is { } Clip && CanEdit(Clip) && Clip.ParentId != value)
            {
                Checkpoint(() => Clip.ParentId = value);
                Status = value == Guid.Empty ? $"{Clip.Name} no longer has a parent" : $"{Clip.Name} now follows {Project.EveryClip.FirstOrDefault(Item => Item.Id == value)?.Name}";
            }
        }
    }

    internal void RebuildMotion()
    {
        ExpressionViews.Clear();
        if (SelectedClip is { } Clip)
        {
            foreach ((string Property, string Code) in Clip.Expressions.OrderBy(Pair => Pair.Key))
            {
                ExpressionViews.Add(new ExpressionView(this, Property, Code));
            }
        }

        OnPropertyChanged(nameof(ParentChoices));
        OnPropertyChanged(nameof(SelectedParent));
        OnPropertyChanged(nameof(HasExpressions));
    }

    public bool HasExpressions => ExpressionViews.Count > 0;

    public void AddExpression(string Property)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip) || Clip.Expressions.ContainsKey(Property))
        {
            return;
        }

        Checkpoint(() =>
        {
            Clip.Expressions = new Dictionary<string, string>(Clip.Expressions) { [Property] = "value" };
            Clip.NotifyLook();
        });
        RebuildMotion();
        Status = $"Added an expression to {Label(Property)}. Type something like value * 2, time * 90 or wiggle(2, 0.1).";
    }

    public string? SetExpression(string Property, string Code)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return null;
        }

        string? Problem = Formula.Problem(Code);
        Checkpoint(() =>
        {
            Clip.Expressions = new Dictionary<string, string>(Clip.Expressions) { [Property] = Code };
            Clip.NotifyLook();
        });
        Animated.Refresh();
        return Problem;
    }

    public void RemoveExpression(string Property)
    {
        if (SelectedClip is { } Clip && CanEdit(Clip))
        {
            Checkpoint(() =>
            {
                Dictionary<string, string> Kept = new(Clip.Expressions);
                Kept.Remove(Property);
                Clip.Expressions = Kept;
                Clip.NotifyLook();
            });
            RebuildMotion();
        }
    }

    public void AddNull()
    {
        PlaceGraphic(new TimelineClip { Kind = MediaKind.Null, Name = "Null", OutPoint = Config.AdjustmentSeconds * 2 });
        Status = "Added a null object. Pick it as the parent of other clips to move them together.";
    }

    public IReadOnlyList<string> AnimationPresets =>
        Directory.Exists(PresetFolder) ? Directory.GetFiles(PresetFolder, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order().ToList() : [];

    public static string PresetPath(string Name) => Path.Combine(PresetFolder, $"{Name}.json");

    public static string PresetDirectory()
    {
        Directory.CreateDirectory(PresetFolder);
        return PresetFolder;
    }

    public void SaveAnimationPreset(string FilePath)
    {
        if (SelectedClip is not { } Clip || Clip.Animation.Count == 0 && Clip.Expressions.Count == 0)
        {
            Status = "Animate something on this clip before saving it as a preset";
            return;
        }

        List<PropertyKeyframe> Keys = SelectedKeyframes.Count > 0 ? [.. SelectedKeyframes] : [.. Clip.Animation];
        double First = Keys.Count > 0 ? Keys.Min(Key => Key.Time) : 0;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(new AnimationPreset(Keys.Where(Key => !TimelineClip.IsScoped(Key.Property)).Select(Key => Key with { Time = Key.Time - First }).ToList(),
            Clip.Expressions.Where(Pair => !TimelineClip.IsScoped(Pair.Key)).ToDictionary(Pair => Pair.Key, Pair => Pair.Value))));
        OnPropertyChanged(nameof(AnimationPresets));
        Status = $"Saved the animation as {Path.GetFileNameWithoutExtension(FilePath)}";
    }

    public void ApplyAnimationPreset(string Name)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return;
        }

        AnimationPreset? Preset;
        try
        {
            Preset = JsonSerializer.Deserialize<AnimationPreset>(File.ReadAllText(PresetPath(Name)));
        }
        catch (Exception Error) when (Error is IOException or JsonException or UnauthorizedAccessException)
        {
            Status = $"The preset {Name} couldn't be read: {Error.Message}";
            return;
        }

        if (Preset is null)
        {
            return;
        }

        double Local = Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        Checkpoint(() =>
        {
            foreach (PropertyKeyframe Key in Preset.Keys.Where(Key => typeof(TimelineClip).GetProperty(Key.Property) is not null && Applies(Clip, Key.Property)))
            {
                PropertyKeyframe Placed = Key with { Time = Key.Time + Local };
                foreach (PropertyKeyframe Clash in Clip.Animation.Where(Other => Other.Property == Placed.Property && Math.Abs(Other.Time - Placed.Time) < 1e-4).ToList())
                {
                    Clip.Animation.Remove(Clash);
                }

                Clip.Animation.Add(Placed);
            }

            Dictionary<string, string> Merged = new(Clip.Expressions);
            foreach ((string Property, string Code) in Preset.Expressions)
            {
                Merged[Property] = Code;
            }

            Clip.Expressions = Merged;
            Clip.NotifyLook();
        });
        OnPropertyChanged(nameof(SelectedAnimation));
        RebuildMotion();
        Status = $"Applied {Name} at the playhead";
    }

    public void InsertTemplate(ProjectState Template, IReadOnlyDictionary<Guid, string> Values)
    {
        List<TimelineClip> Placed = [];
        Checkpoint(() => Placed = Services.Templates.Insert(Project, Template, Values, PlayheadSeconds, () => AddTrack(TrackKind.Video)));
        Select(Placed, Placed.FirstOrDefault());
        Status = $"Inserted {Template.ProjectName}";
    }

    public bool CanSaveTemplate => SelectionSet.Any(Clip => Clip.IsVisual || Clip.Kind == MediaKind.Text);

    public void SaveTemplate(string FilePath)
    {
        List<TimelineClip> Chosen = SelectionSet.Where(Clip => (Clip.IsVisual || Clip.Kind == MediaKind.Text) && Clip.Kind is not MediaKind.Sequence).ToList();
        if (Chosen.Count == 0)
        {
            Status = "Select the titles, shapes or clips to keep as a template";
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        Services.Templates.Save(Services.Templates.Capture(Project, Chosen, Path.GetFileNameWithoutExtension(FilePath)), FilePath);
        Status = $"Saved {Chosen.Count} clip{(Chosen.Count == 1 ? "" : "s")} as the template {Path.GetFileNameWithoutExtension(FilePath)}";
    }

    public void ImportCaptions(string FilePath)
    {
        List<Services.Cue> Cues;
        try
        {
            Cues = Services.Captions.Read(FilePath);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
            Status = $"{Path.GetFileName(FilePath)} couldn't be read: {Error.Message}";
            return;
        }

        if (Cues.Count == 0)
        {
            Status = $"There are no captions in {Path.GetFileName(FilePath)}";
            return;
        }

        Checkpoint(() =>
        {
            Track Captions = AddTrack(TrackKind.Video);
            Captions.IsCaptions = true;
            foreach (Services.Cue Cue in Cues)
            {
                Captions.Clips.Add(Services.Captions.Clip(Cue, Project.IsPortrait));
            }
        });
        Status = $"Added {Cues.Count} captions from {Path.GetFileName(FilePath)}";
    }

    public void ExportCaptions(string FilePath)
    {
        List<Services.Cue> Cues = Services.Captions.From(Project);
        if (Cues.Count == 0)
        {
            Status = "There's no caption track to export. Import captions or mark a track as captions first.";
            return;
        }

        Services.Captions.Write(Cues, FilePath);
        Status = $"Saved {Cues.Count} captions to {Path.GetFileName(FilePath)}";
    }

    public void ToggleCaptionTrack(Track Target)
    {
        if (Target.Kind == TrackKind.Video)
        {
            Checkpoint(() => Target.IsCaptions = !Target.IsCaptions);
            Status = Target.IsCaptions ? $"{Target.Name} is a caption track. Its text exports as captions." : $"{Target.Name} is an ordinary video track again";
        }
    }

    public void SetKeyframe(PropertyKeyframe Old, PropertyKeyframe New) => SetKeyframes([(Old, New)]);

    public void SetKeyframes(IReadOnlyList<(PropertyKeyframe Old, PropertyKeyframe New)> Changes)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return;
        }

        foreach ((PropertyKeyframe Old, PropertyKeyframe New) in Changes)
        {
            if (Clip.Animation.IndexOf(Old) is var Index && Index >= 0)
            {
                Clip.Animation[Index] = New;
            }
        }

        Animated.Refresh();
    }

    public void NotifyAnimation()
    {
        OnPropertyChanged(nameof(SelectedAnimation));
        Animated.Refresh();
    }
}

public sealed class ExpressionView(MainViewModel Owner, string Property, string Code) : ObservableObject
{
    private string CodeValue = Code;
    private string ProblemValue = Formula.Problem(Code) ?? "";

    public string Property { get; } = Property;
    public string Label => MainViewModel.Label(Property);

    public string Code
    {
        get => CodeValue;
        set
        {
            if (SetField(ref CodeValue, value))
            {
                Problem = Owner.SetExpression(Property, value) ?? "";
            }
        }
    }

    public string Problem
    {
        get => ProblemValue;
        private set
        {
            if (SetField(ref ProblemValue, value))
            {
                OnPropertyChanged(nameof(HasProblem));
            }
        }
    }

    public bool HasProblem => Problem.Length > 0;
}
