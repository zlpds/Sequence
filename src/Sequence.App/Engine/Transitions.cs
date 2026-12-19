using System.Windows;
using Sequence.App.Models;

namespace Sequence.App.Engine;

internal static class Transitions
{
    public static readonly IReadOnlyList<EffectDefinition> Definitions =
    [
        new("TransitionMask", "Transition mask", "", [new("Shape", "", 0, 6, 0), new("Progress", "", 0, 1, 0), new("Softness", "", 0, 1, 0.04)], """
            float4 Effect(float2 Uv, float4 Color)
            {
                float2 Aspect = float2(Info.x / Info.y, 1);
                float2 Offset = (Uv - 0.5) * Aspect;
                int Shape = (int)round(P(0));
                float Edge = Shape == 0 ? 1 - Uv.x : Shape == 1 ? Uv.x : Shape == 2 ? 1 - Uv.y : Shape == 3 ? Uv.y
                    : Shape == 4 ? length(Offset) / length(Aspect * 0.5)
                    : frac(atan2(Offset.x, -Offset.y) / 6.2831853 + 1);
                float Soft = max(0.001, P(2));
                return Color * (1 - smoothstep(P(1) * (1 + Soft) - Soft, P(1) * (1 + Soft), Edge));
            }
            """),
        new("TransitionDip", "Transition dip", "", [new("Amount", "", 0, 1, 0), new("White", "", 0, 1, 0)], """
            float4 Effect(float2 Uv, float4 Color)
            {
                return float4(lerp(Color.rgb, P(1) * Color.a, P(0)), Color.a);
            }
            """)
    ];

    private static readonly ClipEffect Mask = new() { Kind = "TransitionMask" };
    private static readonly ClipEffect Dip = new() { Kind = "TransitionDip" };
    private static readonly ClipEffect Whip = new() { Kind = "DirectionalBlur" };
    private static readonly ClipEffect Rush = new() { Kind = "ZoomBlur" };
    private static readonly ClipEffect Soften = new() { Kind = "Blur" };
    private static readonly ClipEffect Tear = new() { Kind = "Glitch" };

    public static bool Overlaps(TransitionKind Kind) => Kind is not (TransitionKind.None or TransitionKind.Fade);

    public static bool FadesAlpha(TransitionKind Kind) => Kind is TransitionKind.None or TransitionKind.Fade or TransitionKind.Dissolve or TransitionKind.BlurDissolve;

    private static double Ease(double Progress) => Progress * Progress * (3 - 2 * Progress);

    private static double Whipped(double Progress) => Progress < 0.5 ? 4 * Progress * Progress * Progress : 1 - Math.Pow(-2 * Progress + 2, 3) / 2;

    private static double Peak(double Progress) => Math.Sin(Math.PI * Math.Clamp(Progress, 0, 1));

    public static double Alpha(TransitionKind Kind, double Progress) => Kind switch
    {
        TransitionKind.ZoomIn => Math.Clamp((Progress - 0.45) / 0.1, 0, 1),
        TransitionKind.Glitch or TransitionKind.DipToBlack or TransitionKind.DipToWhite => Progress < 0.5 ? 0 : 1,
        _ => 1
    };

    public static Rect Move(TransitionKind Kind, double Progress, bool Incoming, Rect Area, double Width, double Height)
    {
        double Travel = Kind is TransitionKind.WhipLeft or TransitionKind.WhipRight ? Whipped(Progress) : Ease(Progress);
        double Left = Incoming ? 1 - Travel : -Travel;
        (double X, double Y) = Kind switch
        {
            TransitionKind.PushLeft or TransitionKind.WhipLeft => (Left * Width, 0),
            TransitionKind.PushRight or TransitionKind.WhipRight => (-Left * Width, 0),
            TransitionKind.PushUp => (0, Left * Height),
            TransitionKind.PushDown => (0, -Left * Height),
            _ => (0d, 0d)
        };
        Area.Offset(X, Y);
        if (Kind == TransitionKind.ZoomIn)
        {
            double Grow = Incoming ? 1 + 1.5 * (1 - Ease(Math.Clamp(Progress * 2 - 1, 0, 1))) : 1 + 1.5 * Ease(Math.Clamp(Progress * 2, 0, 1));
            Area = new Rect(Width / 2 + (Area.X - Width / 2) * Grow, Height / 2 + (Area.Y - Height / 2) * Grow, Area.Width * Grow, Area.Height * Grow);
        }

        return Area;
    }

    public static IEnumerable<EffectPass> Passes(TransitionKind Kind, double Progress, bool Incoming, double Width)
    {
        switch (Kind)
        {
            case TransitionKind.WipeLeft or TransitionKind.WipeRight or TransitionKind.WipeUp or TransitionKind.WipeDown or TransitionKind.Iris or TransitionKind.ClockWipe when Incoming:
                yield return new EffectPass(Mask, [Kind - TransitionKind.WipeLeft, (float)Progress, 0.04f]);
                break;
            case TransitionKind.WhipLeft or TransitionKind.WhipRight:
                yield return new EffectPass(Whip, [0, (float)(Peak(Progress) * Width * 0.18)]);
                break;
            case TransitionKind.ZoomIn:
                yield return new EffectPass(Rush, [(float)(Peak(Progress) * 0.7), 0.5f, 0.5f]);
                break;
            case TransitionKind.BlurDissolve:
                yield return new EffectPass(Soften, [(float)(Peak(Progress) * 40)]);
                break;
            case TransitionKind.Glitch:
                yield return new EffectPass(Tear, [(float)Peak(Progress), 30, 20]);
                break;
            case TransitionKind.DipToBlack or TransitionKind.DipToWhite:
                yield return new EffectPass(Dip, [(float)Math.Clamp(Incoming ? 2 - 2 * Progress : 2 * Progress, 0, 1), Kind == TransitionKind.DipToWhite ? 1 : 0]);
                break;
        }
    }
}
