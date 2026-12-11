using System.Windows;
using Sequence.App.Models;

namespace Sequence.App.Engine;

internal readonly record struct Layer(TimelineClip Clip, double SourceTime, Rect Destination, double Alpha, Rect? Backdrop, double Rotation = 0, double Scale = 1, double BlendTime = double.NaN, double BlendWeight = 0)
{
    public double Direction => Clip.Reverse ? -1 : 1;
}

internal static class RenderPlan
{
    public static List<Layer> At(ProjectState Project, double Time) => At(Project, Project.Tracks, Time, 0);

    private static List<Layer> At(ProjectState Project, IEnumerable<Track> Tracks, double Time, int Depth)
    {
        double Width = Project.CanvasWidth;
        double Height = Project.CanvasHeight;
        List<Layer> Layers = [];
        foreach (Track Track in Tracks.Where(Track => Track.Kind == TrackKind.Video && !Track.Mute).Reverse())
        {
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
                        Layers.Add(new Layer(Clip, Local, Anchor, Math.Clamp(Alpha, 0, 1), null, 0, Size / Math.Max(1, Clip.FontSize)));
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

                    Group(Layers, From, Clip, Local, Math.Clamp(Strength, 0, 1), Width, Height);
                    continue;
                }

                double AlphaFadeIn = Clip.Transition is TransitionKind.SlideLeft or TransitionKind.SlideRight ? Clip.FadeInSeconds : FadeIn;
                double FadeOut = Tail > 0 ? 0 : Clip.FadeOutSeconds;
                double Fade = Math.Min(AlphaFadeIn > 0 ? Local / AlphaFadeIn : 1, FadeOut > 0 ? (Length - Local) / FadeOut : 1);
                double Opacity = Clip.ValueAt("Opacity", Local, Clip.Opacity);
                (double FocalX, double FocalY) = Reframe.FocalAt(Clip, SourceTime);
                Rect Destination = Reframe.Layout(Clip.Asset?.Width ?? 0, Clip.Asset?.Height ?? 0, Width, Height, Clip.Fit, Clip.ValueAt("Zoom", Local, Clip.Zoom), FocalX, FocalY);
                Destination.X += Clip.ValueAt("OffsetX", Local, Clip.OffsetX) * Width;
                Destination.Y += Clip.ValueAt("OffsetY", Local, Clip.OffsetY) * Height;
                if (FadeIn > 0 && Clip.Transition is TransitionKind.SlideLeft or TransitionKind.SlideRight)
                {
                    double Progress = Math.Clamp(Local / FadeIn, 0, 1);
                    Destination.X = Clip.Transition == TransitionKind.SlideLeft
                        ? Destination.X + (1 - Progress) * Width
                        : Destination.X - (1 - Progress) * (Destination.X + Destination.Width);
                }

                Rect? Backdrop = Clip.Fit == FitMode.Blur ? Reframe.Backdrop(Clip, Width, Height) : null;
                Layer Layer = new(Clip, SourceTime, Destination, Math.Clamp(Fade * Opacity, 0, 1), Backdrop, Clip.ValueAt("Rotation", Local, Clip.Rotation));
                Layers.Add(Blend(Layer));
            }
        }

        return Layers;
    }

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

        double Cos = Math.Cos(Turn * Math.PI / 180);
        double Sin = Math.Sin(Turn * Math.PI / 180);
        Point Middle = new(Width / 2, Height / 2);
        Rect Move(Rect Area, bool Anchor)
        {
            Point Centre = Anchor ? new(Area.X, Area.Y) : new(Area.X + Area.Width / 2, Area.Y + Area.Height / 2);
            double X = (Centre.X - Middle.X) * Zoom;
            double Y = (Centre.Y - Middle.Y) * Zoom;
            Point Placed = new(Middle.X + X * Cos - Y * Sin + ShiftX, Middle.Y + X * Sin + Y * Cos + ShiftY);
            return Anchor ? new Rect(Placed.X, Placed.Y, 0, 0) : new Rect(Placed.X - Area.Width * Zoom / 2, Placed.Y - Area.Height * Zoom / 2, Area.Width * Zoom, Area.Height * Zoom);
        }

        for (int Index = From; Index < Layers.Count; Index++)
        {
            Layer Item = Layers[Index];
            bool Text = Item.Clip.Kind == MediaKind.Text;
            Layers[Index] = Item with
            {
                Destination = Move(Item.Destination, Text),
                Backdrop = Item.Backdrop is { } Backdrop ? Move(Backdrop, false) : null,
                Rotation = Item.Rotation + Turn,
                Scale = Text ? Item.Scale * Zoom : Item.Scale,
                Alpha = Item.Alpha * Alpha
            };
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
