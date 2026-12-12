using System.Windows;
using Sequence.App.Models;

namespace Sequence.App.Engine;

internal readonly record struct Layer(TimelineClip Clip, double SourceTime, Rect Destination, double Alpha, Rect? Backdrop, double Rotation = 0, double Scale = 1, double BlendTime = double.NaN, double BlendWeight = 0)
{
    public double Direction => Clip.Reverse ? -1 : 1;

    public Look? Look { get; init; }

    public double Local { get; init; }
}

internal sealed record EffectPass(ClipEffect Effect, float[] Values);

internal sealed record MaskShape(IReadOnlyList<(double X, double Y)> Line, double Feather, double Expansion, double Opacity, bool Invert, MaskMode Mode, bool ForEffects);

internal sealed class Look
{
    public required IReadOnlyList<EffectPass> Effects { get; init; }
    public required IReadOnlyList<MaskShape> Masks { get; init; }
    public BlendMode Blend { get; init; }
    public MatteMode Matte { get; init; }
    public IReadOnlyList<Layer> MatteLayers { get; set; } = [];
    public int Shape { get; init; }

    public bool NeedsSurface => Effects.Count > 0 || Masks.Count > 0 || Blend != BlendMode.Normal || Matte != MatteMode.None;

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

        foreach (Layer Item in MatteLayers)
        {
            Hash.Add(Item);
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
    public static List<Layer> At(ProjectState Project, double Time) => At(Project, Project.Tracks, Time, 0);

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
            List<TimelineClip> Clips = Track.Clips.OrderBy(Clip => Clip.Start).ToList();
            for (int Index = 0; Index < Clips.Count; Index++)
            {
                TimelineClip Clip = Clips[Index];
                double Local = Time - Clip.Start;
                if (Clip.Kind == MediaKind.Text)
                {
                    if (Local >= 0 && Time < Clip.End)
                    {
                        double Size = Clip.ValueAt("FontSize", Local, Clip.FontSize);
                        Rect Anchor = new(Clip.ValueAt("PositionX", Local, Clip.PositionX) * Width, Clip.ValueAt("PositionY", Local, Clip.PositionY) * Height, 0, 0);
                        double Alpha = Clip.FadeLevelAt(Local, TransitionFade(Clip)) * Clip.ValueAt("TextOpacity", Local, Clip.TextOpacity);
                        Layers.Add(Dress(new Layer(Clip, Local, Anchor, Math.Clamp(Alpha, 0, 1), null, 0, Size / Math.Max(1, Clip.FontSize)) { Local = Local }));
                        WantsMatte |= Clip.Matte != MatteMode.None;
                    }

                    continue;
                }

                (double Tail, double FadeIn) = TransitionTiming(Clips, Index);
                double Length = Clip.Duration + Tail;
                if (Local < 0 || Local >= Length)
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
                        Layers.AddRange(At(Project, Inner, SourceTime, Depth + 1));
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

                double AlphaFadeIn = Clip.Transition is TransitionKind.SlideLeft or TransitionKind.SlideRight ? Clip.FadeInSeconds : FadeIn;
                double FadeOut = Tail > 0 ? 0 : Clip.FadeOutSeconds;
                double Fade = Math.Min(AlphaFadeIn > 0 ? Local / AlphaFadeIn : 1, FadeOut > 0 ? (Length - Local) / FadeOut : 1);
                double Opacity = Clip.ValueAt("Opacity", Local, Clip.Opacity);
                Rect Destination = Placement(Clip, Local, SourceTime, Width, Height);
                if (FadeIn > 0 && Clip.Transition is TransitionKind.SlideLeft or TransitionKind.SlideRight)
                {
                    double Progress = Math.Clamp(Local / FadeIn, 0, 1);
                    Destination.X = Clip.Transition == TransitionKind.SlideLeft
                        ? Destination.X + (1 - Progress) * Width
                        : Destination.X - (1 - Progress) * (Destination.X + Destination.Width);
                }

                Rect? Backdrop = Clip.Fit == FitMode.Blur && Clip.Kind != MediaKind.Shape ? Reframe.Backdrop(Clip, Width, Height) : null;
                Layer Layer = new(Clip, SourceTime, Destination, Math.Clamp(Fade * Opacity, 0, 1), Backdrop, Clip.ValueAt("Rotation", Local, Clip.Rotation)) { Local = Local };
                Layers.Add(Dress(Blend(Layer)));
                WantsMatte |= Clip.Matte != MatteMode.None;
            }

            Spans.Add((TrackStart, Layers.Count, WantsMatte));
        }

        return Spans.Any(Span => Span.WantsMatte) ? ApplyMattes(Layers, Spans) : Layers;
    }

    public static Rect Placement(TimelineClip Clip, double Local, double SourceTime, double Width, double Height)
    {
        double Zoom = Clip.ValueAt("Zoom", Local, Clip.Zoom);
        Rect Destination;
        if (Clip.Kind == MediaKind.Shape && Clip.Shape is { } Shape)
        {
            double ShapeWidth = Shape.Width * Zoom;
            double ShapeHeight = Shape.Height * Zoom;
            Destination = new Rect((Width - ShapeWidth) / 2, (Height - ShapeHeight) / 2, ShapeWidth, ShapeHeight);
        }
        else
        {
            (double FocalX, double FocalY) = Reframe.FocalAt(Clip, SourceTime);
            Destination = Reframe.Layout(Clip.Asset?.Width ?? 0, Clip.Asset?.Height ?? 0, Width, Height, Clip.Fit, Zoom, FocalX, FocalY);
        }

        Destination.X += Clip.ValueAt("OffsetX", Local, Clip.OffsetX) * Width;
        Destination.Y += Clip.ValueAt("OffsetY", Local, Clip.OffsetY) * Height;
        return Destination;
    }

    private static Layer Dress(Layer Layer)
    {
        TimelineClip Clip = Layer.Clip;
        if (!Clip.HasLook && Clip.Kind != MediaKind.Shape)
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

        List<MaskShape> Masks = Clip.Masks
            .Where(Mask => Mask.Points.Count > 2 || Mask.Keys.Count > 0)
            .Select(Mask => new MaskShape(
                Outline.Flatten(Mask.PointsAt(Local)),
                Math.Max(0, Clip.ValueAt(Mask.Key("Feather"), Local, Mask.Feather)),
                Clip.ValueAt(Mask.Key("Expansion"), Local, Mask.Expansion),
                Math.Clamp(Clip.ValueAt(Mask.Key("Opacity"), Local, Mask.Opacity), 0, 1),
                Mask.Invert,
                Mask.Mode,
                Mask.ForEffects))
            .ToList();
        return Layer with { Look = new Look { Effects = Effects, Masks = Masks, Blend = Clip.Blend, Matte = Clip.Matte, Shape = ShapeHash(Clip.Shape) } };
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
            .Where(Clip => Clip.Kind == MediaKind.Video && Clip.Start > Time && Clip.Start <= Time + Within);
    }

    public static (double Tail, double FadeIn) TransitionTiming(IReadOnlyList<TimelineClip> Clips, int Index)
    {
        TimelineClip Clip = Clips[Index];
        TimelineClip? Previous = Index > 0 ? Clips[Index - 1] : null;
        TimelineClip? Following = Index + 1 < Clips.Count ? Clips[Index + 1] : null;
        double Tail = Following is not null && IsOverlapTransition(Following.Transition) && Math.Abs(Following.Start - Clip.End) < 0.001
            ? TransitionLength(Clip, Following)
            : 0;
        double FadeIn = Clip.Transition switch
        {
            TransitionKind.Fade => Clip.TransitionSeconds,
            TransitionKind.Dissolve or TransitionKind.SlideLeft or TransitionKind.SlideRight when Previous is not null && Math.Abs(Clip.Start - Previous.End) < 0.001 => TransitionLength(Previous, Clip),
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
            Layer Moved = Item with
            {
                Destination = Move(Item.Destination, Text),
                Backdrop = Item.Backdrop is { } Backdrop ? Move(Backdrop, false) : null,
                Rotation = Item.Rotation + Turn,
                Scale = Text ? Item.Scale * Zoom : Item.Scale
            };
            if (Item.Look is { MatteLayers.Count: > 0 } Look)
            {
                Transform Self = this;
                Look.MatteLayers = Look.MatteLayers.Select(Self.Apply).ToList();
            }

            return Moved;
        }
    }

    private static Layer Blend(Layer Layer)
    {
        TimelineClip Clip = Layer.Clip;
        if (!Clip.FrameBlend || !Clip.IsRetimed || Clip.IsFrozen || Clip.Kind != MediaKind.Video || Clip.Asset is not { FramesPerSecond: > 0 } Asset)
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

    private static bool IsOverlapTransition(TransitionKind Transition) => Transition is TransitionKind.Dissolve or TransitionKind.SlideLeft or TransitionKind.SlideRight;

    private static double TransitionLength(TimelineClip Outgoing, TimelineClip Incoming) => Math.Min(Incoming.TransitionSeconds, Math.Min(Outgoing.Duration, Incoming.Duration) / 2);
}
