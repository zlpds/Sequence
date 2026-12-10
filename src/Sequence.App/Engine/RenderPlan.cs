using System.Windows;
using Sequence.App.Models;

namespace Sequence.App.Engine;

internal readonly record struct Layer(TimelineClip Clip, double SourceTime, Rect Destination, double Alpha, Rect? Backdrop);

internal static class RenderPlan
{
    public static List<Layer> At(ProjectState Project, double Time)
    {
        double Width = Project.CanvasWidth;
        double Height = Project.CanvasHeight;
        List<Layer> Layers = [];
        foreach (Track Track in Project.Tracks.Where(Track => Track.Kind == TrackKind.Video && !Track.Mute).Reverse())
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
                        Layers.Add(new Layer(Clip, Local, default, Clip.FadeLevelAt(Local, TransitionFade(Clip)), null));
                    }

                    continue;
                }

                (double Tail, double FadeIn) = TransitionTiming(Clips, Index);
                double Length = Clip.Duration + Tail;
                if (Local < 0 || Local >= Length)
                {
                    continue;
                }

                double SourceTime = Clip.InPoint + Local;
                double AlphaFadeIn = Clip.Transition is TransitionKind.SlideLeft or TransitionKind.SlideRight ? Clip.FadeInSeconds : FadeIn;
                double FadeOut = Tail > 0 ? 0 : Clip.FadeOutSeconds;
                double Alpha = Math.Min(AlphaFadeIn > 0 ? Local / AlphaFadeIn : 1, FadeOut > 0 ? (Length - Local) / FadeOut : 1);
                Rect Destination = Reframe.Layout(Clip, Width, Height, SourceTime);
                if (FadeIn > 0 && Clip.Transition is TransitionKind.SlideLeft or TransitionKind.SlideRight)
                {
                    double Progress = Math.Clamp(Local / FadeIn, 0, 1);
                    Destination.X = Clip.Transition == TransitionKind.SlideLeft
                        ? Destination.X + (1 - Progress) * Width
                        : Destination.X - (1 - Progress) * (Destination.X + Destination.Width);
                }

                Rect? Backdrop = Clip.Fit == FitMode.Blur ? Reframe.Backdrop(Clip, Width, Height) : null;
                Layers.Add(new Layer(Clip, SourceTime, Destination, Math.Clamp(Alpha, 0, 1), Backdrop));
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

    private static double TransitionFade(TimelineClip Clip) => Clip.Transition is TransitionKind.Fade or TransitionKind.Dissolve ? Clip.TransitionSeconds : 0;

    private static bool IsOverlapTransition(TransitionKind Transition) => Transition is TransitionKind.Dissolve or TransitionKind.SlideLeft or TransitionKind.SlideRight;

    private static double TransitionLength(TimelineClip Outgoing, TimelineClip Incoming) => Math.Min(Incoming.TransitionSeconds, Math.Min(Outgoing.Duration, Incoming.Duration) / 2);
}
