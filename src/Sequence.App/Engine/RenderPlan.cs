using System.Windows;
using Sequence.App.Models;

namespace Sequence.App.Engine;

internal readonly record struct Layer(TimelineClip Clip, double SourceTime, Rect Destination, double Alpha, Rect? Backdrop, double Rotation = 0, double Scale = 1, double BlendTime = double.NaN, double BlendWeight = 0)
{
    public double Direction => Clip.Reverse ? -1 : 1;

    public Look? Look { get; init; }

    public double Local { get; init; }

    public Point? Pivot { get; init; }
}

internal sealed record EffectPass(ClipEffect Effect, float[] Values);

internal sealed record MaskShape(IReadOnlyList<(double X, double Y)> Line, double Feather, double Expansion, double Opacity, bool Invert, MaskMode Mode, bool ForEffects);

internal sealed record ModelMask(string Key, int Index, Services.MaskFile File, double Feather, double Opacity, bool Invert, bool ForEffects);

internal sealed class Look
{
    public required IReadOnlyList<EffectPass> Effects { get; init; }
    public required IReadOnlyList<MaskShape> Masks { get; init; }
    public IReadOnlyList<ModelMask> Models { get; init; } = [];
    public BlendMode Blend { get; init; }
    public MatteMode Matte { get; init; }
    public IReadOnlyList<Layer> MatteLayers { get; set; } = [];
    public IReadOnlyList<Layer> Smear { get; set; } = [];
    public int Shape { get; init; }

    public bool NeedsSurface => Effects.Count > 0 || Masks.Count > 0 || Models.Count > 0 || Blend != BlendMode.Normal || Matte != MatteMode.None || Smear.Count > 0;

    public override int GetHashCode()
    {
        HashCode Hash = new();
        Hash.Add(Blend);
        Hash.Add(Matte);
        Hash.Add(Shape);
        foreach (EffectPass Pass in Effects)
        {
            Hash.Add(Pass.Effect.Kind);
            Hash.Add(Pass.Effect.Path);
            Hash.Add(Pass.Effect.LimitToMask);
            Hash.Add(CurveHash(Pass.Effect));
            foreach (float Value in Pass.Values)
            {
                Hash.Add(Value);
            }
        }

        foreach (MaskShape Mask in Masks)
        {
            Hash.Add((Mask.Feather, Mask.Expansion, Mask.Opacity, Mask.Invert, Mask.Mode, Mask.ForEffects));
            foreach ((double X, double Y) Point in Mask.Line)
            {
                Hash.Add(Point);
            }
        }

        foreach (ModelMask Mask in Models)
        {
            Hash.Add((Mask.Key, Mask.Index, Mask.Feather, Mask.Opacity, Mask.Invert, Mask.ForEffects));
        }

        foreach (Layer Item in MatteLayers.Concat(Smear))
        {
            Hash.Add(Item);
            Hash.Add(Item.Pivot);
        }

        return Hash.ToHashCode();
    }

    public override bool Equals(object? Other) => Other is Look Item && Item.GetHashCode() == GetHashCode();

    public static int CurveHash(ClipEffect Effect)
    {
        HashCode Hash = new();
        foreach ((string Channel, List<CurvePoint> Points) in Effect.Curves.OrderBy(Pair => Pair.Key))
        {
            Hash.Add(Channel);
            foreach (CurvePoint Point in Points)
            {
                Hash.Add(Point);
            }
        }

        return Hash.ToHashCode();
    }
}

internal static class RenderPlan
{
    public static List<Layer> At(ProjectState Project, double Time)
    {
        using IDisposable Scope = Formula.Within(Project);
        return At(Project, Project.Tracks, Time, 0);
    }

    private static List<Layer> At(ProjectState Project, IEnumerable<Track> Tracks, double Time, int Depth)
    {
        double Width = Project.CanvasWidth;
        double Height = Project.CanvasHeight;
        List<Layer> Layers = [];
        List<(int From, int To, bool WantsMatte)> Spans = [];
        foreach (Track Track in Tracks.Where(Track => Track.Kind == TrackKind.Video && !Track.Mute).Reverse())
        {
            int TrackStart = Layers.Count;
            bool WantsMatte = false;
            TrackOrder Order = Track.Order();
            TimelineClip[] Clips = Order.Clips;
            for (int Index = Order.FirstActive(Time); Index < Clips.Length; Index++)
            {
                TimelineClip Clip = Clips[Index];
                double Local = Time - Clip.Start;
                if (Local < 0)
                {
                    break;
                }

                if (Clip.Kind == MediaKind.Text)
                {
                    if (Local >= 0 && Time < Clip.End)
                    {
                        double Size = Clip.ValueAt("FontSize", Local, Clip.FontSize);
                        Rect Anchor = new(Clip.ValueAt("PositionX", Local, Clip.PositionX) * Width, Clip.ValueAt("PositionY", Local, Clip.PositionY) * Height, 0, 0);
                        double Alpha = Clip.FadeLevelAt(Local, TransitionFade(Clip)) * Clip.ValueAt("TextOpacity", Local, Clip.TextOpacity);
                        Layers.Add(Dress(Adopt(Project, Clip, Time, new Layer(Clip, Local, Anchor, Math.Clamp(Alpha, 0, 1), null, Clip.ValueAt("Rotation", Local, Clip.Rotation), Size / Math.Max(1, Clip.FontSize)) { Local = Local })));
                        WantsMatte |= Clip.Matte != MatteMode.None;
                    }

                    continue;
                }

                (double Tail, double FadeIn) = TransitionTiming(Clips, Index);
                double Length = Clip.Duration + Tail;
                if (Local < 0 || Local >= Length || Clip.Kind == MediaKind.Null)
                {
                    continue;
                }

                double SourceTime = Clip.SourceTimeAt(Local);
                if (Clip.Kind is MediaKind.Sequence or MediaKind.Adjustment)
                {
                    double Strength = Math.Min(FadeIn > 0 ? Local / FadeIn : 1, Tail == 0 && Clip.FadeOutSeconds > 0 ? (Length - Local) / Clip.FadeOutSeconds : 1)
                        * Clip.ValueAt("Opacity", Local, Clip.Opacity);
                    int From = Layers.Count;
                    if (Clip.Kind == MediaKind.Sequence && Depth < Config.MaximumNesting && Project.TracksOf(Clip.SequenceId) is { } Inner)
                    {
                        Layers.AddRange(At(Project, Project.Multicams.Count > 0 && Project.Multicams.Contains(Clip.SequenceId) ? Angle(Inner, Clip.Angle) : Inner, SourceTime, Depth + 1));
                    }
                    else
                    {
                        From = 0;
                    }

                    if (Clip.Kind == MediaKind.Adjustment && Clip.Effects.Any(Effect => Effect.Enabled))
                    {
                        Layers.Add(Dress(new Layer(Clip, Local, new Rect(0, 0, Width, Height), Math.Clamp(Strength, 0, 1), null) { Local = Local }));
                        continue;
                    }

                    Group(Layers, From, Clip, Local, Math.Clamp(Strength, 0, 1), Width, Height);
                    continue;
                }

                TransitionKind Leaving = Tail > 0 && Local >= Clip.Duration ? Clips[Index + 1].Transition : TransitionKind.None;
                Layer Layer = Adopt(Project, Clip, Time, Blend(Visual(Clip, Local, SourceTime, Tail, FadeIn, Length, Width, Height, Leaving)));
                List<Layer> Smear = [];
                if (Clip.MotionBlur)
                {
                    double Shutter = Clip.Shutter / 360 / Math.Max(1, Project.FramesPerSecond);
                    for (int Sample = 0; Sample < Config.MotionBlurSamples; Sample++)
                    {
                        double Shift = ((Sample + 0.5) / Config.MotionBlurSamples - 0.5) * Shutter;
                        Smear.Add(Adopt(Project, Clip, Time + Shift, Visual(Clip, Math.Clamp(Local + Shift, 0, Length), Layer.SourceTime, Tail, FadeIn, Length, Width, Height, Leaving) with { SourceTime = Layer.SourceTime }));
                    }

                    if (Smear.All(Item => Item.Destination == Layer.Destination && Item.Rotation == Layer.Rotation))
                    {
                        Smear.Clear();
                    }
                }

                Layers.Add(Dress(Layer, Smear, Passing(Clip, Local, Tail, FadeIn, Leaving, Width)));
                WantsMatte |= Clip.Matte != MatteMode.None;
            }

            Spans.Add((TrackStart, Layers.Count, WantsMatte));
        }

        return Spans.Any(Span => Span.WantsMatte) ? ApplyMattes(Layers, Spans) : Layers;
    }

    private static IEnumerable<Track> Angle(IEnumerable<Track> Inner, int Angle) =>
        Inner.Where(Track => Track.Kind == TrackKind.Video).Reverse().Skip(Angle).Take(1);

    private static List<EffectPass>? Passing(TimelineClip Clip, double Local, double Tail, double FadeIn, TransitionKind Leaving, double Width)
    {
        if (Leaving != TransitionKind.None)
        {
            return [.. Transitions.Passes(Leaving, (Local - Clip.Duration) / Tail, false, Width)];
        }

        return Transitions.Overlaps(Clip.Transition) && FadeIn > 0 && Local < FadeIn ? [.. Transitions.Passes(Clip.Transition, Local / FadeIn, true, Width)] : null;
    }

    private static Layer Visual(TimelineClip Clip, double Local, double SourceTime, double Tail, double FadeIn, double Length, double Width, double Height, TransitionKind Leaving = TransitionKind.None)
    {
        double AlphaFadeIn = Transitions.FadesAlpha(Clip.Transition) ? FadeIn : Clip.FadeInSeconds;
        double FadeOut = Tail > 0 ? 0 : Clip.FadeOutSeconds;
        double Fade = Math.Min(AlphaFadeIn > 0 ? Local / AlphaFadeIn : 1, FadeOut > 0 ? (Length - Local) / FadeOut : 1);
        double Opacity = Clip.ValueAt("Opacity", Local, Clip.Opacity);
        (Rect Destination, Point? Pivot) = Placement(Clip, Local, SourceTime, Width, Height);
        TransitionKind Moving = Leaving != TransitionKind.None ? Leaving : FadeIn > 0 && Local < FadeIn && Transitions.Overlaps(Clip.Transition) ? Clip.Transition : TransitionKind.None;
        if (Moving is not (TransitionKind.None or TransitionKind.Dissolve or TransitionKind.SlideLeft or TransitionKind.SlideRight))
        {
            bool Incoming = Leaving == TransitionKind.None;
            double Progress = Incoming ? Local / FadeIn : (Local - Clip.Duration) / Tail;
            Rect Before = Destination;
            Destination = Transitions.Move(Moving, Progress, Incoming, Destination, Width, Height);
            Opacity *= Incoming ? Transitions.Alpha(Moving, Progress) : 1;
            Pivot = Pivot is { } Point ? new Point(Destination.X + (Point.X - Before.X) * Destination.Width / Math.Max(1e-9, Before.Width), Destination.Y + (Point.Y - Before.Y) * Destination.Height / Math.Max(1e-9, Before.Height)) : null;
        }

        if (FadeIn > 0 && Clip.Transition is TransitionKind.SlideLeft or TransitionKind.SlideRight)
        {
            double Progress = Math.Clamp(Local / FadeIn, 0, 1);
            double Before = Destination.X;
            Destination.X = Clip.Transition == TransitionKind.SlideLeft
                ? Destination.X + (1 - Progress) * Width
                : Destination.X - (1 - Progress) * (Destination.X + Destination.Width);
            Pivot = Pivot is { } Point ? new Point(Point.X + Destination.X - Before, Point.Y) : null;
        }

        Rect? Backdrop = Clip.Fit == FitMode.Blur && Clip.Kind is MediaKind.Video or MediaKind.Image ? Reframe.Backdrop(Clip, Width, Height) : null;
        return new Layer(Clip, SourceTime, Destination, Math.Clamp(Fade * Opacity, 0, 1), Backdrop, Clip.ValueAt("Rotation", Local, Clip.Rotation)) { Local = Local, Pivot = Pivot };
    }

    public static (Rect Destination, Point? Pivot) Placement(TimelineClip Clip, double Local, double SourceTime, double Width, double Height, bool Rest = false)
    {
        double Zoom = Rest ? 1 : Clip.ValueAt("Zoom", Local, Clip.Zoom);
        Rect Destination = Frame(Clip, SourceTime, Width, Height, Clip.HasAnchor ? 1 : Zoom);
        Point? Pivot = null;
        if (Clip.HasAnchor)
        {
            Point Anchor = new(Destination.X + Clip.AnchorX * Destination.Width, Destination.Y + Clip.AnchorY * Destination.Height);
            Destination = new Rect(Anchor.X + (Destination.X - Anchor.X) * Zoom, Anchor.Y + (Destination.Y - Anchor.Y) * Zoom, Destination.Width * Zoom, Destination.Height * Zoom);
            Pivot = Anchor;
        }

        if (!Rest)
        {
            (double OffsetX, double OffsetY) = Clip.OffsetAt(Local);
            Destination.X += OffsetX * Width;
            Destination.Y += OffsetY * Height;
            Pivot = Pivot is { } Point ? new Point(Point.X + OffsetX * Width, Point.Y + OffsetY * Height) : null;
        }

        return (Destination, Pivot);
    }

    private static Rect Frame(TimelineClip Clip, double SourceTime, double Width, double Height, double Zoom)
    {
        if (Clip.Kind is MediaKind.Shape or MediaKind.Null)
        {
            double ShapeWidth = (Clip.Shape?.Width ?? Config.NullSize) * Zoom;
            double ShapeHeight = (Clip.Shape?.Height ?? Config.NullSize) * Zoom;
            return new Rect((Width - ShapeWidth) / 2, (Height - ShapeHeight) / 2, ShapeWidth, ShapeHeight);
        }

        (double FocalX, double FocalY) = Reframe.FocalAt(Clip, SourceTime);
        return Reframe.Layout(Clip.Asset?.Width ?? 0, Clip.Asset?.Height ?? 0, Width, Height, Clip.Fit, Zoom, FocalX, FocalY);
    }

    private static Layer Adopt(ProjectState Project, TimelineClip Clip, double Time, Layer Layer)
    {
        TimelineClip Current = Clip;
        for (int Depth = 0; Depth < Config.MaximumNesting && Current.ParentId != Guid.Empty; Depth++)
        {
            TimelineClip? Parent = Project.EveryClip.FirstOrDefault(Item => Item.Id == Current.ParentId);
            if (Parent is null || Parent == Clip)
            {
                break;
            }

            Layer = Holder(Parent, Time, Project.CanvasWidth, Project.CanvasHeight).Apply(Layer);
            Current = Parent;
        }

        return Layer;
    }

    public static Transform Holder(TimelineClip Parent, double Time, double Width, double Height)
    {
        double Local = Math.Clamp(Time - Parent.Start, 0, Parent.Duration);
        double Source = Parent.SourceTimeAt(Local);
        (Rect Rest, Point? Anchor) = Placement(Parent, Local, Source, Width, Height, true);
        (double OffsetX, double OffsetY) = Parent.OffsetAt(Local);
        Point Pivot = Anchor ?? new Point(Rest.X + Rest.Width / 2, Rest.Y + Rest.Height / 2);
        return new Transform(Pivot, Parent.ValueAt("Zoom", Local, Parent.Zoom), Parent.ValueAt("Rotation", Local, Parent.Rotation), OffsetX * Width, OffsetY * Height);
    }

    private static Layer Dress(Layer Layer, List<Layer>? Smear = null, List<EffectPass>? Passes = null)
    {
        TimelineClip Clip = Layer.Clip;
        if (!Clip.HasLook && Clip.Kind != MediaKind.Shape && Smear is not { Count: > 0 } && Passes is not { Count: > 0 })
        {
            return Layer;
        }

        double Local = Layer.Local;
        List<EffectPass> Effects = [];
        foreach (ClipEffect Effect in Clip.Effects.Where(Effect => Effect.Enabled))
        {
            if (Effect.Definition is not { } Definition)
            {
                continue;
            }

            float[] Values = Definition.Parameters.Select(Parameter => (float)Clip.ValueAt(Effect.Key(Parameter.Name), Local, Effect.Value(Parameter.Name))).ToArray();
            Effects.Add(new EffectPass(Effect, Values));
        }

        Effects.AddRange(Passes ?? []);
        List<MaskShape> Masks = Clip.Masks
            .Where(Mask => !Mask.IsModel && (Mask.Points.Count > 2 || Mask.Keys.Count > 0))
            .Select(Mask => new MaskShape(
                Outline.Flatten(Mask.PointsAt(Local)),
                Math.Max(0, Clip.ValueAt(Mask.Key("Feather"), Local, Mask.Feather)),
                Clip.ValueAt(Mask.Key("Expansion"), Local, Mask.Expansion),
                Math.Clamp(Clip.ValueAt(Mask.Key("Opacity"), Local, Mask.Opacity), 0, 1),
                Mask.Invert,
                Mask.Mode,
                Mask.ForEffects))
            .ToList();
        List<ModelMask> Models = [];
        foreach (ClipMask Mask in Clip.Masks)
        {
            if (Mask.IsModel && Services.MaskStore.Find(Clip, Mask) is { } File)
            {
                Models.Add(new ModelMask(Services.MaskStore.KeyOf(Clip, Mask), File.IndexAt(Layer.SourceTime), File, Math.Max(0, Clip.ValueAt(Mask.Key("Feather"), Local, Mask.Feather)),
                    Math.Clamp(Clip.ValueAt(Mask.Key("Opacity"), Local, Mask.Opacity), 0, 1), Mask.Invert, Mask.ForEffects));
            }
        }

        return Layer with { Look = new Look { Effects = Effects, Masks = Masks, Models = Models, Blend = Clip.Blend, Matte = Clip.Matte, Shape = ShapeHash(Clip.Shape), Smear = Smear ?? [] } };
    }

    private static int ShapeHash(ShapeStyle? Style)
    {
        if (Style is null)
        {
            return 0;
        }

        HashCode Hash = new();
        Hash.Add((Style.Width, Style.Height, Style.Fill, Style.FillOpacity, Style.Stroke, Style.StrokeWidth));
        foreach (ShapePath Path in Style.Paths)
        {
            Hash.Add((Path.Kind, Path.Corner, Path.Operation));
            foreach (PathPoint Point in Path.Points)
            {
                Hash.Add(Point);
            }
        }

        return Hash.ToHashCode();
    }

    private static List<Layer> ApplyMattes(List<Layer> Layers, List<(int From, int To, bool WantsMatte)> Spans)
    {
        HashSet<int> Hidden = [];
        for (int Span = 0; Span < Spans.Count; Span++)
        {
            if (!Spans[Span].WantsMatte)
            {
                continue;
            }

            List<Layer> Matte = Span + 1 < Spans.Count ? Layers.GetRange(Spans[Span + 1].From, Spans[Span + 1].To - Spans[Span + 1].From) : [];
            if (Span + 1 < Spans.Count)
            {
                for (int Index = Spans[Span + 1].From; Index < Spans[Span + 1].To; Index++)
                {
                    Hidden.Add(Index);
                }
            }

            for (int Index = Spans[Span].From; Index < Spans[Span].To; Index++)
            {
                if (Layers[Index].Look is { Matte: not MatteMode.None } Look)
                {
                    Look.MatteLayers = Matte;
                }
            }
        }

        return Layers.Where((_, Index) => !Hidden.Contains(Index)).ToList();
    }

    public static IEnumerable<Layer> Everything(IEnumerable<Layer> Layers) =>
        Layers.SelectMany(Layer => Layer.Look is { MatteLayers.Count: > 0 } Look ? Everything(Look.MatteLayers).Prepend(Layer) : [Layer]);

    public static IEnumerable<TimelineClip> Upcoming(ProjectState Project, double Time, double Within)
    {
        return Project.Tracks
            .Where(Track => Track.Kind == TrackKind.Video && !Track.Mute)
            .SelectMany(Track => Track.Clips)
            .Where(Clip => Clip.Kind is MediaKind.Video or MediaKind.Image or MediaKind.Text && Clip.Start > Time && Clip.Start <= Time + Within);
    }

    public static (double Tail, double FadeIn) TransitionTiming(IReadOnlyList<TimelineClip> Clips, int Index)
    {
        TimelineClip Clip = Clips[Index];
        TimelineClip? Previous = Index > 0 ? Clips[Index - 1] : null;
        TimelineClip? Following = Index + 1 < Clips.Count ? Clips[Index + 1] : null;
        double Tail = Following is not null && Transitions.Overlaps(Following.Transition) && Math.Abs(Following.Start - Clip.End) < 0.001
            ? TransitionLength(Clip, Following)
            : 0;
        double FadeIn = Clip.Transition switch
        {
            TransitionKind.Fade => Clip.TransitionSeconds,
            _ when Transitions.Overlaps(Clip.Transition) && Previous is not null && Math.Abs(Clip.Start - Previous.End) < 0.001 => TransitionLength(Previous, Clip),
            _ => 0
        };
        return (Tail, Math.Max(FadeIn, Clip.FadeInSeconds));
    }

    private static void Group(List<Layer> Layers, int From, TimelineClip Clip, double Local, double Alpha, double Width, double Height)
    {
        double Zoom = Clip.ValueAt("Zoom", Local, Clip.Zoom);
        double Turn = Clip.ValueAt("Rotation", Local, Clip.Rotation);
        double ShiftX = Clip.ValueAt("OffsetX", Local, Clip.OffsetX) * Width;
        double ShiftY = Clip.ValueAt("OffsetY", Local, Clip.OffsetY) * Height;
        if (Zoom == 1 && Turn == 0 && ShiftX == 0 && ShiftY == 0 && Alpha >= 1)
        {
            return;
        }

        Transform Move = new(new Point(Width / 2, Height / 2), Zoom, Turn, ShiftX, ShiftY);
        for (int Index = From; Index < Layers.Count; Index++)
        {
            Layers[Index] = Move.Apply(Layers[Index]) with { Alpha = Layers[Index].Alpha * Alpha };
        }
    }

    internal readonly record struct Transform(Point Pivot, double Zoom, double Turn, double ShiftX, double ShiftY)
    {
        public Point Map(Point At)
        {
            double Cos = Math.Cos(Turn * Math.PI / 180);
            double Sin = Math.Sin(Turn * Math.PI / 180);
            double X = (At.X - Pivot.X) * Zoom;
            double Y = (At.Y - Pivot.Y) * Zoom;
            return new Point(Pivot.X + X * Cos - Y * Sin + ShiftX, Pivot.Y + X * Sin + Y * Cos + ShiftY);
        }

        public Rect Move(Rect Area, bool Anchor)
        {
            Point Centre = Map(Anchor ? new Point(Area.X, Area.Y) : new Point(Area.X + Area.Width / 2, Area.Y + Area.Height / 2));
            return Anchor ? new Rect(Centre.X, Centre.Y, 0, 0) : new Rect(Centre.X - Area.Width * Zoom / 2, Centre.Y - Area.Height * Zoom / 2, Area.Width * Zoom, Area.Height * Zoom);
        }

        public Layer Apply(Layer Item)
        {
            bool Text = Item.Clip.Kind == MediaKind.Text;
            Rect Area = Item.Destination;
            Point Own = Item.Pivot ?? (Text ? new Point(Area.X, Area.Y) : new Point(Area.X + Area.Width / 2, Area.Y + Area.Height / 2));
            Point Moved = Map(Own);
            Layer Result = Item with
            {
                Destination = Text ? new Rect(Moved.X, Moved.Y, 0, 0) : new Rect(Moved.X + (Area.X - Own.X) * Zoom, Moved.Y + (Area.Y - Own.Y) * Zoom, Area.Width * Zoom, Area.Height * Zoom),
                Backdrop = Item.Backdrop is { } Backdrop ? Move(Backdrop, false) : null,
                Rotation = Item.Rotation + Turn,
                Scale = Text ? Item.Scale * Zoom : Item.Scale,
                Pivot = Item.Pivot is null ? null : Moved
            };
            if (Item.Look is { } Look && (Look.MatteLayers.Count > 0 || Look.Smear.Count > 0))
            {
                Transform Self = this;
                Look.MatteLayers = Look.MatteLayers.Select(Self.Apply).ToList();
                Look.Smear = Look.Smear.Select(Self.Apply).ToList();
            }

            return Result;
        }
    }

    private static Layer Blend(Layer Layer)
    {
        TimelineClip Clip = Layer.Clip;
        if (!Clip.FrameBlend && !Clip.OpticalFlow || !Clip.IsRetimed || Clip.IsFrozen || Clip.Kind != MediaKind.Video || Clip.Asset is not { FramesPerSecond: > 0 } Asset)
        {
            return Layer;
        }

        double Step = 1 / Asset.FramesPerSecond;
        double Position = Layer.SourceTime / Step;
        double Base = Math.Floor(Position + 1e-6);
        double Weight = Position - Base;
        return Weight < 0.02 || Weight > 0.98 ? Layer : Layer with { SourceTime = Base * Step + Step * 0.01, BlendTime = (Base + 1) * Step + Step * 0.01, BlendWeight = Weight };
    }

    private static double TransitionFade(TimelineClip Clip) => Clip.Transition is TransitionKind.Fade or TransitionKind.Dissolve ? Clip.TransitionSeconds : 0;

    private static double TransitionLength(TimelineClip Outgoing, TimelineClip Incoming) => Math.Min(Incoming.TransitionSeconds, Math.Min(Outgoing.Duration, Incoming.Duration) / 2);
}
