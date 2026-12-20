namespace Sequence.App.Models;

public static class ShaderEffects
{
    private const string Shared = """
        float Noise(float2 At) { return frac(sin(dot(At, float2(12.9898, 78.233))) * 43758.5453); }
        float4 Take(float2 Uv) { return Plane0.SampleLevel(Linear, Uv, 0); }
        float2 Turn(float2 At, float Angle) { float S = sin(Angle), C = cos(Angle); return float2(At.x * C - At.y * S, At.x * S + At.y * C); }

        """;

    public static readonly IReadOnlyList<EffectDefinition> All =
    [
        new("DirectionalBlur", "Directional blur", "Smears the picture along one direction, like fast motion",
            [new("Angle", "Angle", 0, 360, 0, "0°"), new("Length", "Length", 0, 300, 40, "0 px")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float2 Step = float2(cos(radians(P(0))), sin(radians(P(0)))) * P(1) * PixelScale() * PixelSize();
                float4 Sum = 0;
                [unroll] for (int Tap = 0; Tap < 25; Tap++) Sum += Take(Uv + Step * (Tap / 24.0 - 0.5));
                return Sum / 25;
            }
            """, Group: "Blur and sharpen"),
        new("ZoomBlur", "Zoom blur", "Rushes the picture out from a point, good for punch-ins and transitions",
            [new("Amount", "Amount", 0, 1, 0.25, "0%"), new("CentreX", "Centre across", 0, 1, 0.5, "0%"), new("CentreY", "Centre down", 0, 1, 0.5, "0%")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float2 Centre = float2(P(1), P(2));
                float4 Sum = 0;
                [unroll] for (int Tap = 0; Tap < 32; Tap++) Sum += Take(Centre + (Uv - Centre) * (1 - P(0) * 0.5 * Tap / 31.0));
                return Sum / 32;
            }
            """, Group: "Blur and sharpen"),
        new("Twirl", "Twirl", "Twists the middle of the picture around a point",
            [new("Angle", "Angle", -720, 720, 180, "0°"), new("Radius", "Radius", 0.01, 1.5, 0.5, "0%"), new("CentreX", "Centre across", 0, 1, 0.5, "0%"), new("CentreY", "Centre down", 0, 1, 0.5, "0%")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float2 Aspect = float2(Info.x / Info.y, 1);
                float2 Centre = float2(P(2), P(3));
                float2 Offset = (Uv - Centre) * Aspect;
                float Fall = saturate(1 - length(Offset) / P(1));
                return Take(Centre + Turn(Offset, radians(P(0)) * Fall * Fall) / Aspect);
            }
            """, Group: "Distort"),
        new("Mirror", "Mirror", "Reflects one half of the picture onto the other",
            [new("Across", "Left to right", 0, 1, 1, "0"), new("Down", "Top to bottom", 0, 1, 0, "0"), new("CentreX", "Line across", 0, 1, 0.5, "0%"), new("CentreY", "Line down", 0, 1, 0.5, "0%")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                if (P(0) > 0.5 && Uv.x > P(2)) Uv.x = 2 * P(2) - Uv.x;
                if (P(1) > 0.5 && Uv.y > P(3)) Uv.y = 2 * P(3) - Uv.y;
                return Take(Uv);
            }
            """, Group: "Distort"),
        new("Kaleidoscope", "Kaleidoscope", "Repeats a wedge of the picture around the centre",
            [new("Segments", "Segments", 2, 16, 6, "0"), new("Angle", "Angle", 0, 360, 0, "0°"), new("Zoom", "Zoom", 0.25, 4, 1, "0.00×")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float2 Aspect = float2(Info.x / Info.y, 1);
                float2 Offset = (Uv - 0.5) * Aspect / P(2);
                float Wedge = 6.2831853 / round(max(2, P(0)));
                float Angle = atan2(Offset.y, Offset.x) - radians(P(1)) + Wedge * 64;
                Angle = abs(fmod(Angle, Wedge) - Wedge / 2) + radians(P(1));
                return Take(float2(cos(Angle), sin(Angle)) * length(Offset) / Aspect + 0.5);
            }
            """, Group: "Distort"),
        new("Tiles", "Tiles", "Repeats the picture in a grid",
            [new("Count", "Tiles across", 1, 12, 2, "0"), new("Flip", "Mirror alternate tiles", 0, 1, 1, "0")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float2 Cell = Uv * round(max(1, P(0)));
                float2 Inside = frac(Cell);
                float2 Odd = fmod(floor(Cell), 2);
                if (P(1) > 0.5) Inside = lerp(Inside, 1 - Inside, Odd);
                return Take(Inside);
            }
            """, Group: "Distort"),
        new("Pixelate", "Pixelate", "Turns the picture into big square blocks",
            [new("Size", "Block size", 2, 200, 20, "0 px")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float2 Cell = max(1, P(0) * PixelScale()) * PixelSize();
                return Take((floor(Uv / Cell) + 0.5) * Cell);
            }
            """, Group: "Distort"),
        new("Shake", "Camera shake", "Handheld wobble that moves on its own, zoomed in just enough to hide the edges",
            [new("Amount", "Amount", 0, 200, 20, "0 px"), new("Speed", "Speed", 0, 30, 8, "0.0"), new("Rotation", "Rotation", 0, 15, 1.5, "0.0°")],
            Shared + """
            float Wander(float T, float Seed) { return (sin(T * 1.31 + Seed) + 0.6 * sin(T * 2.73 + Seed * 2.1) + 0.3 * sin(T * 5.17 + Seed * 3.7)) / 1.9; }

            float4 Effect(float2 Uv, float4 Color)
            {
                float T = Time() * P(1);
                float2 Aspect = float2(Info.x / Info.y, 1);
                float Reach = P(0) * PixelScale() / Info.y;
                float Angle = radians(P(2));
                float Grow = 1 + 2 * Reach + 2 * sin(Angle) * Aspect.x;
                float2 Offset = Turn((Uv - 0.5) * Aspect / Grow, Angle * Wander(T, 4.2));
                return Take(Offset / Aspect + 0.5 + float2(Wander(T, 0), Wander(T, 1.7)) * Reach / Aspect);
            }
            """, Group: "Distort"),
        new("Glitch", "Glitch", "Tears rows sideways and splits the colours, changing several times a second",
            [new("Amount", "Amount", 0, 1, 0.5, "0%"), new("Rows", "Row height", 2, 200, 36, "0 px"), new("Speed", "Changes a second", 0, 30, 8, "0")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float Beat = floor(Time() * P(2));
                float Row = floor(Uv.y * Info.y / max(1, P(1) * PixelScale()));
                float Torn = Noise(float2(Row, Beat)) > 1 - P(0) * 0.6 ? (Noise(float2(Beat, Row)) - 0.5) * 0.25 * P(0) : 0;
                float Split = P(0) * 16 * PixelScale() / Info.x * (Noise(float2(Beat, 3.7)) * 2 - 1);
                float2 At = Uv + float2(Torn, 0);
                float4 Red = Take(At + float2(Split, 0));
                float4 Middle = Take(At);
                float4 Blue = Take(At - float2(Split, 0));
                return float4(Red.r, Middle.g, Blue.b, max(Middle.a, max(Red.a, Blue.a)));
            }
            """, Group: "Stylize"),
        new("Vhs", "VHS", "Tape wobble, colour bleed, scan lines and noise",
            [new("Amount", "Amount", 0, 1, 0.6, "0%")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float T = Time();
                float Line = Uv.y * Info.y / max(1, PixelScale());
                float Wobble = (sin(Uv.y * 30 + T * 2.5) * 0.6 + Noise(float2(floor(Line / 3), floor(T * 24))) - 0.5) * P(0) * 3 * PixelScale() / Info.x;
                float Bleed = P(0) * 5 * PixelScale() / Info.x;
                float4 Middle = Take(Uv + float2(Wobble, 0));
                float3 Picture = float3(Take(Uv + float2(Wobble + Bleed, 0)).r, Middle.g, Take(Uv + float2(Wobble - Bleed, 0)).b);
                float Band = smoothstep(0.04, 0, abs(frac(Uv.y - T * 0.07) - 0.5)) * P(0);
                Picture *= 1 - P(0) * 0.3 * (0.5 + 0.5 * sin(Line * 3.14159));
                Picture += (Noise(float2(Uv.x * Info.x, Line + floor(T * 24) * 7.1)) - 0.5) * (0.06 + Band * 0.5) * P(0) * Middle.a;
                Picture = lerp(LumaOf(Picture).xxx, Picture, 1 - 0.35 * P(0));
                return float4(clamp(Picture, 0, Middle.a), Middle.a);
            }
            """, Group: "Stylize"),
        new("Halftone", "Halftone", "Prints the picture as dots, like a comic or a newspaper",
            [new("Size", "Dot size", 3, 80, 12, "0 px"), new("Angle", "Angle", 0, 90, 45, "0°"), new("Mix", "Mix", 0, 1, 1, "0%")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float Size = max(3, P(0) * PixelScale());
                float Angle = radians(P(1));
                float2 Spot = Turn(Uv * Info.xy, Angle);
                float2 Cell = (floor(Spot / Size) + 0.5) * Size;
                float4 Under = Take(Turn(Cell, -Angle) / Info.xy);
                float3 Tone = Under.a > 0 ? Under.rgb / Under.a : 0;
                float Radius = sqrt(saturate(1 - LumaOf(Tone))) * Size * 0.7071;
                float Dot = 1 - smoothstep(Radius - 1, Radius + 1, length(Spot - Cell));
                float3 Printed = lerp(1, Tone, Dot);
                return float4(lerp(Color.a > 0 ? Color.rgb / Color.a : 0, Printed, P(2)) * Color.a, Color.a);
            }
            """, Group: "Stylize"),
        new("Edges", "Edges", "Finds the outlines in the picture and lights them up",
            [new("Strength", "Strength", 0, 5, 1.5, "0.00"), new("Keep", "Keep picture", 0, 1, 0, "0%")],
            Shared + """
            float Level(float2 Uv) { return LumaOf(Take(Uv).rgb); }

            float4 Effect(float2 Uv, float4 Color)
            {
                float2 Px = PixelSize() * max(1, PixelScale());
                float TopLeft = Level(Uv + Px * float2(-1, -1)), Top = Level(Uv + Px * float2(0, -1)), TopRight = Level(Uv + Px * float2(1, -1));
                float Left = Level(Uv + Px * float2(-1, 0)), Right = Level(Uv + Px * float2(1, 0));
                float BottomLeft = Level(Uv + Px * float2(-1, 1)), Bottom = Level(Uv + Px * float2(0, 1)), BottomRight = Level(Uv + Px * float2(1, 1));
                float Across = TopRight + 2 * Right + BottomRight - TopLeft - 2 * Left - BottomLeft;
                float Down = BottomLeft + 2 * Bottom + BottomRight - TopLeft - 2 * Top - TopRight;
                float Edge = saturate(length(float2(Across, Down)) * P(0));
                float3 Plain = Color.a > 0 ? Color.rgb / Color.a : 0;
                float3 Lit = saturate(Plain * 0.5 + 0.5) * Edge;
                return float4(lerp(Lit, max(Lit, Plain), P(1)) * Color.a, Color.a);
            }
            """, Group: "Stylize"),
        new("LightLeak", "Light leak", "Warm light drifting in from the edges, like an old film camera",
            [new("Amount", "Amount", 0, 1, 0.6, "0%"), new("Hue", "Hue", 0, 360, 25, "0°"), new("Speed", "Speed", 0, 5, 0.6, "0.0")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float T = Time() * P(2);
                float2 First = float2(0.5 + 0.7 * sin(T * 0.71), 0.5 + 0.6 * cos(T * 0.53));
                float2 Second = float2(0.5 + 0.8 * cos(T * 0.37 + 1), 0.5 + 0.7 * sin(T * 0.61 + 2));
                float Glow = saturate(exp(-length(Uv - First) * 2.6) + 0.7 * exp(-length(Uv - Second) * 3.4)) * P(0);
                float3 Tint = saturate(abs(frac(P(1) / 360 + float3(0, 2.0 / 3, 1.0 / 3)) * 6 - 3) - 1) * 0.6 + 0.4;
                float3 Plain = Color.a > 0 ? Color.rgb / Color.a : 0;
                return float4((1 - (1 - Plain) * (1 - Tint * Glow)) * Color.a, Color.a);
            }
            """, Group: "Stylize"),
        new("Letterbox", "Letterbox", "Black bars for a wider (or taller) frame",
            [new("Aspect", "Aspect", 0.5, 3, 2.39, "0.00:1"), new("Offset", "Offset", -1, 1, 0, "0.00")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float Canvas = Info.x / Info.y;
                float2 Keep = Canvas > P(0) ? float2(P(0) / Canvas, 1) : float2(1, Canvas / P(0));
                float2 Centre = 0.5 + float2(Canvas > P(0) ? P(1) : 0, Canvas > P(0) ? 0 : P(1)) * (1 - Keep) * 0.5;
                return all(abs(Uv - Centre) * 2 <= Keep) ? Color : float4(0, 0, 0, 1);
            }
            """, Group: "Stylize"),
        new("Posterize", "Posterize", "Cuts the picture down to a few flat tones per colour",
            [new("Levels", "Levels", 2, 32, 5, "0")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                if (Color.a <= 0) return Color;
                float Steps = round(max(2, P(0))) - 1;
                return float4(round(saturate(Color.rgb / Color.a) * Steps) / Steps * Color.a, Color.a);
            }
            """, Group: "Color"),
        new("Invert", "Invert", "Turns the picture into its negative",
            [new("Amount", "Amount", 0, 1, 1, "0%")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                if (Color.a <= 0) return Color;
                float3 Tone = saturate(Color.rgb / Color.a);
                return float4(lerp(Tone, 1 - Tone, P(0)) * Color.a, Color.a);
            }
            """, Group: "Color"),
        new("Denoise", "Denoise", "Smooths grain and sensor noise while keeping edges sharp",
            [new("Strength", "Strength", 0, 1, 0.35, "0%"), new("Radius", "Radius", 0.5, 3, 1, "0.0 px")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                float2 Pixel = PixelSize() * PixelScale() * P(1);
                float Range = max(0.004, P(0) * 0.2);
                float4 Sum = 0;
                float Weight = 0;
                [unroll] for (int Y = -3; Y <= 3; Y++)
                [unroll] for (int X = -3; X <= 3; X++)
                {
                    float4 Tap = Take(Uv + float2(X, Y) * Pixel);
                    float3 Difference = Tap.rgb - Color.rgb;
                    float Near = exp(-dot(Difference, Difference) / (2 * Range * Range) - (X * X + Y * Y) / 18.0);
                    Sum += Tap * Near;
                    Weight += Near;
                }

                return Sum / Weight;
            }
            """, Group: "Repair"),
        new("Deflicker", "Deflicker", "Evens out brightness that jumps from frame to frame. Use Deflicker in the inspector to measure the clip and set it for you.",
            [new("Gain", "Brightness", 0.5, 2, 1, "0.00×")],
            Shared + """
            float4 Effect(float2 Uv, float4 Color)
            {
                return float4(min(Color.rgb * P(0), Color.a), Color.a);
            }
            """, Group: "Repair")
    ];
}
