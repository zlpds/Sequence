using System.Collections.ObjectModel;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.ViewModels;

public sealed partial class MainViewModel
{
    public ObservableCollection<EffectView> EffectViews { get; } = [];
    public ObservableCollection<MaskView> MaskViews { get; } = [];
    public IReadOnlyList<EffectDefinition> EffectChoices => EffectCatalog.All.Where(Definition => Definition.IsAudio == (SelectedClip?.Kind == MediaKind.Audio)).ToList();
    public IReadOnlyList<BlendMode> BlendModes { get; } = Enum.GetValues<BlendMode>();
    public IReadOnlyList<MatteMode> MatteModes { get; } = Enum.GetValues<MatteMode>();
    public IReadOnlyList<MaskMode> MaskModes { get; } = Enum.GetValues<MaskMode>();
    public IReadOnlyList<PathOperation> PathOperations { get; } = Enum.GetValues<PathOperation>();
    public IReadOnlyList<TextReveal> TextReveals { get; } = Enum.GetValues<TextReveal>();
    public IReadOnlyList<TextUnit> TextUnits { get; } = Enum.GetValues<TextUnit>();
    public bool IsShapeSelected => SelectedClip?.Kind == MediaKind.Shape;
    public bool IsFramedSelected => SelectedClip?.Kind is MediaKind.Video or MediaKind.Image;
    public bool CanHaveLook => SelectedClip is { } Clip && (Clip.IsVisual || Clip.Kind == MediaKind.Text);
    public bool CanHaveEffects => CanHaveLook || SelectedClip?.Kind == MediaKind.Audio;
    public bool HasEffects => EffectViews.Count > 0;
    public bool HasMasks => MaskViews.Count > 0;

    internal void RebuildLook()
    {
        EffectViews.Clear();
        MaskViews.Clear();
        if (SelectedClip is { } Clip)
        {
            foreach (ClipEffect Effect in Clip.Effects)
            {
                int Linked = LinkedCount(Effect);
                EffectViews.Add(new EffectView(this, Clip, Effect) { SharedLabel = Linked == 0 ? "" : $"Shared with {Linked} other clip{(Linked == 1 ? "" : "s")}" });
            }

            foreach (ClipMask Mask in Clip.Masks)
            {
                MaskViews.Add(new MaskView(this, Mask));
            }
        }

        OnPropertyChanged(nameof(HasEffects));
        OnPropertyChanged(nameof(HasMasks));
        OnPropertyChanged(nameof(IsShapeSelected));
        OnPropertyChanged(nameof(IsFramedSelected));
        OnPropertyChanged(nameof(CanHaveLook));
        OnPropertyChanged(nameof(CanHaveEffects));
        OnPropertyChanged(nameof(EffectChoices));
    }

    public void NotifyEffectChoices()
    {
        OnPropertyChanged(nameof(EffectChoices));
        OnPropertyChanged(nameof(AudioEffectChoices));
    }

    private void RefreshLookValues()
    {
        foreach (EffectView Effect in EffectViews)
        {
            Effect.Refresh();
        }

        foreach (MaskView Mask in MaskViews)
        {
            Mask.Refresh();
        }
    }

    private void EditLook(TimelineClip Clip, Action Edit)
    {
        Checkpoint(() =>
        {
            Edit();
            Clip.NotifyLook();
        });
        RebuildLook();
    }

    public void AddEffect(string Kind)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip) || EffectCatalog.Find(Kind) is not { } Definition)
        {
            return;
        }

        if (Definition.IsAudio != (Clip.Kind == MediaKind.Audio))
        {
            Status = Definition.IsAudio ? $"{Definition.Name} works on audio clips" : $"{Definition.Name} works on pictures and titles";
            return;
        }

        EditLook(Clip, () => Clip.Effects.Add(new ClipEffect { Kind = Kind }));
        Status = $"Added {Definition.Name.ToLowerInvariant()} to {Clip.Name}";
    }

    public void ApplyTextMotion(TextReveal Motion, bool Exit, IReadOnlyCollection<TimelineClip> Clips)
    {
        List<TimelineClip> Titles = Clips.Where(Clip => Clip.Kind == MediaKind.Text && CanEdit(Clip)).ToList();
        if (Titles.Count == 0)
        {
            Status = "Text animations work on titles";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Title in Titles)
            {
                if (Exit)
                {
                    Title.TextExit = Motion;
                }
                else
                {
                    Title.TextReveal = Motion;
                }

                if (Motion is TextReveal.Typewriter or TextReveal.Flicker)
                {
                    Title.TextRevealUnit = TextUnit.Character;
                }
            }
        });
        string Name = $"{Controls.EnumLabelConverter.Words(Motion).ToLowerInvariant()} {(Exit ? "out" : "in")}";
        Status = Titles.Count == 1 ? $"Added {Name} to {Titles[0].Name}" : $"Added {Name} to {Titles.Count} titles";
    }

    public void ApplyEffect(string Kind, IReadOnlyCollection<TimelineClip> Clips)
    {
        if (EffectCatalog.Find(Kind) is not { } Definition)
        {
            return;
        }

        List<TimelineClip> Fits = Clips.Where(Clip => CanEdit(Clip) && Definition.IsAudio == (Clip.Kind == MediaKind.Audio) && (Clip.IsVisual || Clip.Kind is MediaKind.Text or MediaKind.Audio)).ToList();
        if (Fits.Count == 0)
        {
            Status = Clips.Count == 0 ? "Select a clip or drop the effect onto one" : Definition.IsAudio ? $"{Definition.Name} works on audio clips" : $"{Definition.Name} works on pictures and titles";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Fits)
            {
                Clip.Effects.Add(new ClipEffect { Kind = Kind });
                Clip.NotifyLook();
            }
        });
        RebuildLook();
        Status = Fits.Count == 1 ? $"Added {Definition.Name.ToLowerInvariant()} to {Fits[0].Name}" : $"Added {Definition.Name.ToLowerInvariant()} to {Fits.Count} clips";
    }

    public void RemoveEffect(ClipEffect Effect)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return;
        }

        EditLook(Clip, () =>
        {
            Clip.Effects.Remove(Effect);
            foreach (PropertyKeyframe Key in Clip.Animation.Where(Key => Key.Property.Contains(Effect.Id.ToString("N"), StringComparison.Ordinal)).ToList())
            {
                Clip.Animation.Remove(Key);
            }
        });
    }

    public void MoveEffect(ClipEffect Effect, int Step)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return;
        }

        int Index = Clip.Effects.IndexOf(Effect);
        int Target = Index + Step;
        if (Index < 0 || Target < 0 || Target >= Clip.Effects.Count)
        {
            return;
        }

        EditLook(Clip, () => Clip.Effects.Move(Index, Target));
    }

    public void SetEffectFlag(ClipEffect Effect, Action<ClipEffect> Change)
    {
        if (SelectedClip is { } Clip && CanEdit(Clip))
        {
            Checkpoint(() =>
            {
                Change(Effect);
                Clip.NotifyLook();
                Propagate(Effect);
            });
        }
    }

    public void SetCurve(ClipEffect Effect, string Channel, List<CurvePoint> Points)
    {
        if (SelectedClip is { } Clip && CanEdit(Clip))
        {
            Effect.Curves[Channel] = Points;
            Clip.NotifyLook();
            Propagate(Effect);
        }
    }

    internal void Propagate(ClipEffect Source)
    {
        if (Source.LinkId == Guid.Empty)
        {
            return;
        }

        foreach (TimelineClip Other in Project.EveryClip.Where(CanEdit))
        {
            foreach (ClipEffect Twin in Other.Effects.Where(Effect => Effect.LinkId == Source.LinkId && Effect != Source))
            {
                Twin.Follow(Source);
                Other.NotifyLook();
            }
        }
    }

    internal void PropagateScoped(string Property)
    {
        if (TimelineClip.IsScoped(Property) && Property.StartsWith("fx:", StringComparison.Ordinal) && SelectedClip?.Effects.FirstOrDefault(Effect => Property.Contains(Effect.Id.ToString("N"), StringComparison.Ordinal)) is { } Effect)
        {
            Propagate(Effect);
        }
    }

    public int LinkedCount(ClipEffect Effect) => Effect.LinkId == Guid.Empty ? 0 : Project.EveryClip.Sum(Clip => Clip.Effects.Count(Other => Other.LinkId == Effect.LinkId && Other != Effect));

    public void ShareEffect(ClipEffect Effect)
    {
        List<TimelineClip> Others = SelectionSet.Where(Clip => Clip != SelectedClip && (Clip.IsVisual || Clip.Kind == MediaKind.Text) && CanEdit(Clip)).ToList();
        if (Others.Count == 0)
        {
            Status = "Select the other clips too, then share the effect with them";
            return;
        }

        Checkpoint(() =>
        {
            if (Effect.LinkId == Guid.Empty)
            {
                Effect.LinkId = Guid.NewGuid();
            }

            foreach (TimelineClip Other in Others)
            {
                ClipEffect Copy = Effect.Copy();
                Copy.Id = Guid.NewGuid();
                Other.Effects.Add(Copy);
                Other.NotifyLook();
            }
        });
        RebuildLook();
        Status = $"Shared {Effect.Definition?.Name ?? Effect.Kind} with {Others.Count} clip{(Others.Count == 1 ? "" : "s")}. Changing it on one changes them all.";
    }

    public void UnlinkEffect(ClipEffect Effect)
    {
        SetEffectFlag(Effect, Item => Item.LinkId = Guid.Empty);
        RebuildLook();
    }

    private static string EffectPresetFolder => Path.Combine(Config.DataFolder, "Presets", "Effects");

    public IReadOnlyList<string> EffectPresets => Directory.Exists(EffectPresetFolder)
        ? Directory.GetFiles(EffectPresetFolder, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order().ToList()
        : [];

    public static string EffectPresetDirectory()
    {
        Directory.CreateDirectory(EffectPresetFolder);
        return EffectPresetFolder;
    }

    public void SaveEffectPreset(string FilePath)
    {
        if (SelectedClip is not { Effects.Count: > 0 } Clip)
        {
            Status = "Add effects to this clip before saving them as a preset";
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(Clip.Effects.Select(Effect => Effect.Copy()).ToList()));
        Status = $"Saved {Clip.Effects.Count} effect{(Clip.Effects.Count == 1 ? "" : "s")} as {Path.GetFileNameWithoutExtension(FilePath)}";
    }

    public void ApplyEffectPreset(string Name)
    {
        List<ClipEffect>? Saved;
        try
        {
            Saved = System.Text.Json.JsonSerializer.Deserialize<List<ClipEffect>>(File.ReadAllText(Path.Combine(EffectPresetFolder, $"{Name}.json")));
        }
        catch (Exception Error) when (Error is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Status = $"The preset {Name} couldn't be read: {Error.Message}";
            return;
        }

        List<TimelineClip> Targets = SelectionSet.Where(Clip => (Clip.IsVisual || Clip.Kind == MediaKind.Text) && CanEdit(Clip)).ToList();
        if (Saved is null || Targets.Count == 0)
        {
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Target in Targets)
            {
                foreach (ClipEffect Effect in Saved)
                {
                    ClipEffect Copy = Effect.Copy();
                    Copy.Id = Guid.NewGuid();
                    Copy.LinkId = Guid.Empty;
                    Target.Effects.Add(Copy);
                }

                Target.NotifyLook();
            }
        });
        RebuildLook();
        Status = $"Applied {Name} to {Targets.Count} clip{(Targets.Count == 1 ? "" : "s")}";
    }

    public void SetLut(ClipEffect Effect, string FilePath)
    {
        if (CubeLut.Load(FilePath) is null)
        {
            Status = $"{Path.GetFileName(FilePath)} isn't a 3D .cube LUT Sequence can read";
            return;
        }

        SetEffectFlag(Effect, Item => Item.Path = FilePath);
        RebuildLook();
        Status = $"Using {Path.GetFileName(FilePath)}";
    }

    public void SetPlugin(ClipEffect Effect, string PluginPath)
    {
        SetEffectFlag(Effect, Item => Item.Path = PluginPath);
        RebuildLook();
        Status = $"Using {Path.GetFileNameWithoutExtension(PluginPath)}. It runs in its own process, so if it crashes Sequence carries on without it.";
    }

    public void SaveLut(ClipEffect Effect, string FilePath)
    {
        if (SelectedClip is not { } Clip)
        {
            return;
        }

        List<ClipEffect> Grades = Clip.Effects.TakeWhile(Item => Item != Effect).Append(Effect).Where(Item => Item.Kind is "Color" or "Lut").ToList();
        CubeLut.Bake(Grades).Save(FilePath, Clip.Name);
        Status = $"Saved the grade as {Path.GetFileName(FilePath)}";
    }

    public void AddMask(ShapeKind Kind)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return;
        }

        EditLook(Clip, () => Clip.Masks.Add(new ClipMask
        {
            Name = $"Mask {Clip.Masks.Count + 1}",
            Points = Kind == ShapeKind.Ellipse ? ClipMask.Ellipse(0.5, 0.5, 0.3, 0.3) : ClipMask.Rectangle(0.2, 0.2, 0.8, 0.8)
        }));
        Status = "Added a mask. Drag its points in the viewer.";
    }

    public void RemoveMask(ClipMask Mask)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return;
        }

        EditLook(Clip, () =>
        {
            Clip.Masks.Remove(Mask);
            foreach (PropertyKeyframe Key in Clip.Animation.Where(Key => Key.Property.Contains(Mask.Id.ToString("N"), StringComparison.Ordinal)).ToList())
            {
                Clip.Animation.Remove(Key);
            }
        });
    }

    public void SetMask(ClipMask Mask, Action<ClipMask> Change)
    {
        if (SelectedClip is { } Clip && CanEdit(Clip))
        {
            Checkpoint(() =>
            {
                Change(Mask);
                Clip.NotifyLook();
            });
        }
    }

    public void KeyMaskPath(ClipMask Mask)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip))
        {
            return;
        }

        double Local = Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        SetMask(Mask, Item =>
        {
            List<PathPoint> Current = Item.PointsAt(Local);
            Item.Keys.RemoveAll(Key => Math.Abs(Key.Time - Local) < FrameSeconds / 2);
            Item.Keys.Add(new PathKey(Local, [.. Current]));
            Item.Points = [.. Current];
        });
        RebuildLook();
        Status = $"Keyed the shape of {Mask.Name}";
    }

    public void MoveMaskPoint(ClipMask Mask, int Index, PathPoint Point)
    {
        if (SelectedClip is not { } Clip || Index < 0)
        {
            return;
        }

        double Local = Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        if (Mask.Keys.Count > 0)
        {
            List<PathPoint> Current = [.. Mask.PointsAt(Local)];
            if (Index >= Current.Count)
            {
                return;
            }

            Current[Index] = Point;
            Mask.Keys.RemoveAll(Key => Math.Abs(Key.Time - Local) < FrameSeconds / 2);
            Mask.Keys.Add(new PathKey(Local, Current));
        }
        else if (Index < Mask.Points.Count)
        {
            Mask.Points[Index] = Point;
        }

        Clip.NotifyLook();
    }

    public void AddShape()
    {
        TimelineClip Shape = new()
        {
            Kind = MediaKind.Shape,
            Name = "Shape",
            OutPoint = Config.DefaultTextSeconds,
            Shape = new ShapeStyle { Fill = Config.TextColors[1] }
        };
        PlaceGraphic(Shape);
        Status = "Added a shape";
    }

    public void AddShapePath(ShapeKind Kind)
    {
        if (SelectedClip is not { Shape: { } Style } Clip || !CanEdit(Clip))
        {
            return;
        }

        EditLook(Clip, () => Style.Paths.Add(new ShapePath
        {
            Kind = Kind,
            Operation = PathOperation.Subtract,
            Points = Kind == ShapeKind.Ellipse ? ClipMask.Ellipse(0.5, 0.5, 0.25, 0.25) : ClipMask.Rectangle(0.3, 0.3, 0.7, 0.7)
        }));
    }

    public void RemoveShapePath(ShapePath Path)
    {
        if (SelectedClip is { Shape: { Paths.Count: > 1 } Style } Clip && CanEdit(Clip))
        {
            EditLook(Clip, () => Style.Paths.Remove(Path));
        }
    }

    public void SetShape(Action<ShapeStyle> Change)
    {
        if (SelectedClip is { Shape: { } Style } Clip && CanEdit(Clip))
        {
            Checkpoint(() =>
            {
                Change(Style);
                Clip.NotifyLook();
            });
            OnPropertyChanged(nameof(SelectedClip));
        }
    }

    public async Task TrackMaskAsync(ClipMask Mask)
    {
        if (SelectedClip is not { Kind: MediaKind.Video } Clip || !CanEdit(Clip) || Clip.IsRetimed)
        {
            Status = "Tracking works on video clips at normal speed";
            return;
        }

        double Local = Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        Status = $"Tracking {Mask.Name}…";
        MotionTracker.Frames Frames = await MotionTracker.ReadAsync(Clip.FilePath, Clip.SourceTimeAt(Local), Clip.Duration - Local, Project.FramesPerSecond, CancellationToken.None);
        List<PathPoint> Shape = Mask.PointsAt(Local);
        List<PathKey> Keys = await Task.Run(() => MotionTracker.TrackMask(Frames, Shape, Local, Project.FramesPerSecond));
        SetMask(Mask, Item =>
        {
            Item.Keys.RemoveAll(Key => Key.Time >= Local - FrameSeconds / 2);
            Item.Keys.AddRange(Keys);
        });
        RebuildLook();
        Status = Keys.Count < Frames.Pictures.Count
            ? $"Tracked {Keys.Count} of {Frames.Pictures.Count} frames before losing the subject"
            : $"Tracked {Mask.Name} across {Keys.Count} frames";
    }

    public async Task StabilizeAsync()
    {
        if (SelectedClip is not { Kind: MediaKind.Video, Asset: { } Asset } Clip || !CanEdit(Clip) || Clip.IsRetimed)
        {
            Status = "Select a video clip at normal speed to stabilize it";
            return;
        }

        Status = $"Analysing {Clip.Name} for shake…";
        MotionTracker.Frames Frames = await MotionTracker.ReadAsync(Clip.FilePath, Clip.InPoint, Clip.Duration, Project.FramesPerSecond, CancellationToken.None);
        List<(double Local, double X, double Y, double Turn)> Corrections = await Task.Run(() => MotionTracker.Steady(Frames, 0, Project.FramesPerSecond));
        if (Corrections.Count < 2)
        {
            Status = "The clip is too short to stabilize";
            return;
        }

        double Reach = Corrections.Max(Item => Math.Max(Math.Abs(Item.X), Math.Abs(Item.Y)));
        double Zoom = Math.Min(Config.MaximumZoom, Clip.Zoom * (1 + 2 * Reach + 0.02));
        System.Windows.Rect Frame = Reframe.Layout(Asset.Width, Asset.Height, Project.CanvasWidth, Project.CanvasHeight, Clip.Fit, Zoom, Clip.FocalX, Clip.FocalY);
        Checkpoint(() =>
        {
            foreach (PropertyKeyframe Key in Clip.Animation.Where(Key => Key.Property is "OffsetX" or "OffsetY" or "Rotation").ToList())
            {
                Clip.Animation.Remove(Key);
            }

            Clip.Zoom = Zoom;
            foreach ((double Local, double X, double Y, double Turn) in Corrections)
            {
                Clip.Animation.Add(new PropertyKeyframe("OffsetX", Local, Clip.OffsetX + X * Frame.Width / Project.CanvasWidth, KeyEasing.Linear));
                Clip.Animation.Add(new PropertyKeyframe("OffsetY", Local, Clip.OffsetY + Y * Frame.Height / Project.CanvasHeight, KeyEasing.Linear));
                Clip.Animation.Add(new PropertyKeyframe("Rotation", Local, Clip.Rotation + Turn, KeyEasing.Linear));
            }
        });
        OnPropertyChanged(nameof(SelectedAnimation));
        Status = $"Stabilized {Clip.Name}, zoomed to {Zoom:0.00}× to hide the edges";
    }

    public async Task DeflickerAsync()
    {
        if (SelectedClip is not { Kind: MediaKind.Video } Clip || !CanEdit(Clip) || Clip.IsRetimed)
        {
            Status = "Select a video clip at normal speed to deflicker it";
            return;
        }

        Status = $"Measuring the brightness of {Clip.Name}…";
        MotionTracker.Frames Frames = await MotionTracker.ReadAsync(Clip.FilePath, Clip.InPoint, Clip.Duration, Project.FramesPerSecond, CancellationToken.None);
        double[] Gains = await Task.Run(() => SteadyGains([.. Frames.Pictures.Select(Picture => Picture.Average(Value => (double)Value))], (int)Math.Ceiling(Project.FramesPerSecond / 2)));
        if (Gains.Length < 3)
        {
            Status = "The clip is too short to deflicker";
            return;
        }

        EditLook(Clip, () =>
        {
            ClipEffect Effect = Clip.Effects.FirstOrDefault(Item => Item.Kind == "Deflicker") ?? new ClipEffect { Kind = "Deflicker" };
            if (!Clip.Effects.Contains(Effect))
            {
                Clip.Effects.Add(Effect);
            }

            string Property = $"fx:{Effect.Id:N}:Gain";
            foreach (PropertyKeyframe Key in Clip.Animation.Where(Key => Key.Property == Property).ToList())
            {
                Clip.Animation.Remove(Key);
            }

            for (int Index = 0; Index < Gains.Length; Index++)
            {
                Clip.Animation.Add(new PropertyKeyframe(Property, Index / Project.FramesPerSecond, Gains[Index], KeyEasing.Linear));
            }
        });
        OnPropertyChanged(nameof(SelectedAnimation));
        Status = $"Deflickered {Clip.Name}: the biggest correction is {Gains.Max(Gain => Math.Abs(Gain - 1)) * 100:0}%";
    }

    internal static double[] SteadyGains(double[] Brightness, int Reach)
    {
        double[] Gains = new double[Brightness.Length];
        for (int Index = 0; Index < Brightness.Length; Index++)
        {
            int From = Math.Max(0, Index - Reach);
            int To = Math.Min(Brightness.Length - 1, Index + Reach);
            double Steady = Brightness[From..(To + 1)].Average();
            Gains[Index] = Brightness[Index] < 1 ? 1 : Math.Clamp(Steady / Brightness[Index], 0.5, 2);
        }

        return Gains;
    }

    internal static double ScopedDefault(TimelineClip Clip, string Property)
    {
        string[] Parts = Property.Split(':');
        if (Parts[0] == "fx")
        {
            return Clip.Effects.FirstOrDefault(Effect => Effect.Id.ToString("N") == Parts[1])?.Definition?.Parameter(Parts[2])?.Default ?? 0;
        }

        return Parts[2] switch
        {
            "Feather" => 8,
            "Opacity" => 1,
            _ => 0
        };
    }
}

public sealed class ParameterView(MainViewModel Owner, string Key, EffectParameter Parameter) : ObservableObject
{
    public string Key { get; } = Key;
    public string Label => Parameter.Label;
    public double Minimum => Parameter.Minimum;
    public double Maximum => Parameter.Maximum;
    public bool IsToggle => Parameter.Format == "0" && Parameter.Minimum == 0 && Parameter.Maximum == 1;
    public bool IsSlider => !IsToggle;

    public double Value
    {
        get => Owner.AnimatedGet(Key);
        set => Owner.AnimatedSet(Key, value);
    }

    public bool IsOn
    {
        get => Value > 0.5;
        set
        {
            Owner.Checkpoint(() => Owner.AnimatedSet(Key, value ? 1 : 0));
            Owner.RebuildLook();
        }
    }

    public string Text => Value.ToString(Parameter.Format, System.Globalization.CultureInfo.InvariantCulture);

    public bool IsAnimated => Owner.IsAnimated(Key);

    public void Refresh()
    {
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(IsAnimated));
    }
}

public sealed class EffectView : ObservableObject
{
    private static readonly HashSet<string> Wheels = ["Lift", "LiftRed", "LiftGreen", "LiftBlue", "Gamma", "GammaRed", "GammaGreen", "GammaBlue", "Gain", "GainRed", "GainGreen", "GainBlue"];
    private static readonly HashSet<string> Qualifiers = ["HueCentre", "HueWidth", "SaturationLow", "SaturationHigh", "LumaLow", "LumaHigh", "Softness", "ShowKey"];
    private readonly MainViewModel Owner;

    public EffectView(MainViewModel Owner, TimelineClip Clip, ClipEffect Effect)
    {
        this.Owner = Owner;
        this.Effect = Effect;
        List<ParameterView> All = Effect.Definition?.Parameters.Select(Parameter => new ParameterView(Owner, Effect.Key(Parameter.Name), Parameter)).ToList() ?? [];
        string Name(ParameterView View) => View.Key.Split(':')[^1];
        Basic = All.Where(View => !Wheels.Contains(Name(View)) && !Qualifiers.Contains(Name(View))).ToList();
        Balance = All.Where(View => Wheels.Contains(Name(View))).ToList();
        Qualifier = All.Where(View => Qualifiers.Contains(Name(View))).ToList();
        CanLimit = Clip.Masks.Any(Mask => Mask.ForEffects);
    }

    public ClipEffect Effect { get; }
    public string Name => Effect.Definition?.Name ?? $"{Effect.Kind} (missing)";
    public string Description => Effect.Definition?.Description ?? "This effect's plugin isn't loaded";
    public IReadOnlyList<ParameterView> Basic { get; }
    public IReadOnlyList<ParameterView> Balance { get; }
    public IReadOnlyList<ParameterView> Qualifier { get; }

    public string CurveChannel
    {
        get;
        set => SetField(ref field, value);
    } = "Master";

    public bool IsColor => Effect.Kind == "Color";
    public bool IsLut => Effect.Kind == "Lut";
    public bool IsPlugin => Effect.Kind == "Vst3";
    public string PluginName => Effect.Path.Length == 0 ? "No plugin chosen" : System.IO.Path.GetFileNameWithoutExtension(Effect.Path);
    public bool CanLimit { get; }
    public string SharedLabel { get; init; } = "";
    public bool IsShared => SharedLabel.Length > 0;
    public bool ShowQualifier => IsColor && Effect.Value("Qualify") > 0.5;
    public string LutName => Effect.Path.Length == 0 ? "No LUT chosen" : System.IO.Path.GetFileName(Effect.Path);

    public bool Enabled
    {
        get => Effect.Enabled;
        set => Owner.SetEffectFlag(Effect, Item => Item.Enabled = value);
    }

    public bool LimitToMask
    {
        get => Effect.LimitToMask;
        set => Owner.SetEffectFlag(Effect, Item => Item.LimitToMask = value);
    }

    public void Refresh()
    {
        foreach (ParameterView View in Basic.Concat(Balance).Concat(Qualifier))
        {
            View.Refresh();
        }
    }
}

public sealed class MaskView : ObservableObject
{
    private readonly MainViewModel Owner;

    public MaskView(MainViewModel Owner, ClipMask Mask)
    {
        this.Owner = Owner;
        this.Mask = Mask;
        Parameters =
        [
            new ParameterView(Owner, Mask.Key("Feather"), new EffectParameter("Feather", "Feather", 0, 200, 8, "0 px")),
            .. Mask.IsModel ? Array.Empty<ParameterView>() : [new ParameterView(Owner, Mask.Key("Expansion"), new EffectParameter("Expansion", "Expand", -100, 100, 0, "0 px"))],
            new ParameterView(Owner, Mask.Key("Opacity"), new EffectParameter("Opacity", "Opacity", 0, 1, 1, "0%"))
        ];
    }

    public ClipMask Mask { get; }
    public bool IsModel => Mask.IsModel;
    public bool IsShape => !Mask.IsModel;
    public string Progress { get; private set; } = "";
    public bool HasProgress => Progress.Length > 0;

    public double Tolerance
    {
        get => Mask.Tolerance;
        set => Owner.SetMask(Mask, Item => Item.Tolerance = Math.Clamp(value, 0.02, 1));
    }

    public void Report(string Text)
    {
        Progress = Text;
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(HasProgress));
    }
    public IReadOnlyList<ParameterView> Parameters { get; }
    public string Name => Mask.Name;
    public string KeyLabel => Mask.Keys.Count == 0 ? "Fixed shape" : $"{Mask.Keys.Count} shape key{(Mask.Keys.Count == 1 ? "" : "s")}";

    public MaskMode Mode
    {
        get => Mask.Mode;
        set => Owner.SetMask(Mask, Item => Item.Mode = value);
    }

    public bool Invert
    {
        get => Mask.Invert;
        set => Owner.SetMask(Mask, Item => Item.Invert = value);
    }

    public bool ForEffects
    {
        get => Mask.ForEffects;
        set
        {
            Owner.SetMask(Mask, Item => Item.ForEffects = value);
            Owner.RebuildLook();
        }
    }

    public void Refresh()
    {
        foreach (ParameterView View in Parameters)
        {
            View.Refresh();
        }

        OnPropertyChanged(nameof(KeyLabel));
    }
}
