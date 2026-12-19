using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Serialization;

namespace Sequence.App.Models;

public sealed class ClipEffect : ObservableObject
{
    private bool EnabledValue = true;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LinkId { get; set; }
    public string Kind { get; set; } = "";
    public Dictionary<string, double> Values { get; set; } = [];
    public string Path { get; set; } = "";
    public bool LimitToMask { get; set; }
    public Dictionary<string, List<CurvePoint>> Curves { get; set; } = [];

    public bool Enabled
    {
        get => EnabledValue;
        set => SetField(ref EnabledValue, value);
    }

    [JsonIgnore]
    public EffectDefinition? Definition => EffectCatalog.Find(Kind);

    public double Value(string Name) => Values.TryGetValue(Name, out double Stored) ? Stored : Definition?.Parameter(Name)?.Default ?? 0;

    public string Key(string Name) => $"fx:{Id:N}:{Name}";

    public void Follow(ClipEffect Source)
    {
        Enabled = Source.Enabled;
        Values = new Dictionary<string, double>(Source.Values);
        Path = Source.Path;
        LimitToMask = Source.LimitToMask;
        Curves = Source.Curves.ToDictionary(Pair => Pair.Key, Pair => Pair.Value.ToList());
    }

    public ClipEffect Copy() => new()
    {
        Id = Id,
        LinkId = LinkId,
        Kind = Kind,
        Enabled = Enabled,
        Values = new Dictionary<string, double>(Values),
        Path = Path,
        LimitToMask = LimitToMask,
        Curves = Curves.ToDictionary(Pair => Pair.Key, Pair => Pair.Value.ToList())
    };
}

public readonly record struct CurvePoint(double X, double Y);

public sealed class GradeStill
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string ImagePath { get; set; } = "";
    public List<ClipEffect> Grade { get; set; } = [];
}

public readonly record struct PathPoint(double X, double Y, double InX = 0, double InY = 0, double OutX = 0, double OutY = 0)
{
    [JsonIgnore]
    public bool IsCorner => InX == 0 && InY == 0 && OutX == 0 && OutY == 0;
}

public sealed record PathKey(double Time, List<PathPoint> Points);

public sealed class ClipMask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Mask";
    public List<PathPoint> Points { get; set; } = [];
    public List<PathKey> Keys { get; set; } = [];
    public double Feather { get; set; } = 8;
    public double Expansion { get; set; }
    public double Opacity { get; set; } = 1;
    public bool Invert { get; set; }
    public MaskMode Mode { get; set; }
    public bool ForEffects { get; set; }
    public string Model { get; set; } = "";
    public double HintX { get; set; } = 0.5;
    public double HintY { get; set; } = 0.5;
    public double HintTime { get; set; }
    public double Tolerance { get; set; } = 0.25;

    [JsonIgnore]
    public bool IsModel => Model.Length > 0;

    public string Key(string Name) => $"mask:{Id:N}:{Name}";

    public List<PathPoint> PointsAt(double Local)
    {
        if (Keys.Count == 0)
        {
            return Points;
        }

        List<PathKey> Ordered = Keys.OrderBy(Key => Key.Time).ToList();
        if (Local <= Ordered[0].Time)
        {
            return Ordered[0].Points;
        }

        for (int Index = 1; Index < Ordered.Count; Index++)
        {
            PathKey To = Ordered[Index];
            if (Local < To.Time)
            {
                PathKey From = Ordered[Index - 1];
                if (From.Points.Count != To.Points.Count)
                {
                    return From.Points;
                }

                double Progress = Curves.Shape(KeyEasing.Linear, (Local - From.Time) / Math.Max(1e-9, To.Time - From.Time));
                return From.Points.Zip(To.Points, (A, B) => new PathPoint(
                    A.X + (B.X - A.X) * Progress, A.Y + (B.Y - A.Y) * Progress,
                    A.InX + (B.InX - A.InX) * Progress, A.InY + (B.InY - A.InY) * Progress,
                    A.OutX + (B.OutX - A.OutX) * Progress, A.OutY + (B.OutY - A.OutY) * Progress)).ToList();
            }
        }

        return Ordered[^1].Points;
    }

    public ClipMask Copy() => new()
    {
        Id = Id,
        Name = Name,
        Points = [.. Points],
        Keys = Keys.Select(Key => Key with { Points = [.. Key.Points] }).ToList(),
        Feather = Feather,
        Expansion = Expansion,
        Opacity = Opacity,
        Invert = Invert,
        Mode = Mode,
        ForEffects = ForEffects,
        Model = Model,
        HintX = HintX,
        HintY = HintY,
        HintTime = HintTime,
        Tolerance = Tolerance
    };

    public static List<PathPoint> Rectangle(double Left, double Top, double Right, double Bottom) =>
        [new(Left, Top), new(Right, Top), new(Right, Bottom), new(Left, Bottom)];

    public static List<PathPoint> Ellipse(double CentreX, double CentreY, double RadiusX, double RadiusY)
    {
        const double Handle = 0.5523;
        return
        [
            new(CentreX, CentreY - RadiusY, -RadiusX * Handle, 0, RadiusX * Handle, 0),
            new(CentreX + RadiusX, CentreY, 0, -RadiusY * Handle, 0, RadiusY * Handle),
            new(CentreX, CentreY + RadiusY, RadiusX * Handle, 0, -RadiusX * Handle, 0),
            new(CentreX - RadiusX, CentreY, 0, RadiusY * Handle, 0, -RadiusY * Handle)
        ];
    }
}

public sealed class ShapePath
{
    public ShapeKind Kind { get; set; }
    public List<PathPoint> Points { get; set; } = [];
    public double Corner { get; set; }
    public PathOperation Operation { get; set; }

    public ShapePath Copy() => new() { Kind = Kind, Points = [.. Points], Corner = Corner, Operation = Operation };
}

public sealed class ShapeStyle : ObservableObject
{
    private double WidthValue = 480;
    private double HeightValue = 270;
    private string FillValue = "#FFFFFF";
    private double FillOpacityValue = 1;
    private string StrokeValue = "#111111";
    private double StrokeWidthValue;

    public List<ShapePath> Paths { get; set; } = [new() { Kind = ShapeKind.Rectangle, Points = ClipMask.Rectangle(0, 0, 1, 1) }];

    public double Width
    {
        get => WidthValue;
        set => SetField(ref WidthValue, Math.Max(1, value));
    }

    public double Height
    {
        get => HeightValue;
        set => SetField(ref HeightValue, Math.Max(1, value));
    }

    public string Fill
    {
        get => FillValue;
        set => SetField(ref FillValue, value);
    }

    public double FillOpacity
    {
        get => FillOpacityValue;
        set => SetField(ref FillOpacityValue, Math.Clamp(value, 0, 1));
    }

    public string Stroke
    {
        get => StrokeValue;
        set => SetField(ref StrokeValue, value);
    }

    public double StrokeWidth
    {
        get => StrokeWidthValue;
        set => SetField(ref StrokeWidthValue, Math.Max(0, value));
    }

    public ShapeStyle Copy() => new()
    {
        Paths = Paths.Select(Path => Path.Copy()).ToList(),
        Width = Width,
        Height = Height,
        Fill = Fill,
        FillOpacity = FillOpacity,
        Stroke = Stroke,
        StrokeWidth = StrokeWidth
    };
}

public static class Outline
{
    public static List<(double X, double Y)> Flatten(IReadOnlyList<PathPoint> Points, int Steps = 12)
    {
        List<(double X, double Y)> Line = [];
        for (int Index = 0; Index < Points.Count; Index++)
        {
            PathPoint From = Points[Index];
            PathPoint To = Points[(Index + 1) % Points.Count];
            if (From.OutX == 0 && From.OutY == 0 && To.InX == 0 && To.InY == 0)
            {
                Line.Add((From.X, From.Y));
                continue;
            }

            for (int Step = 0; Step < Steps; Step++)
            {
                double T = Step / (double)Steps;
                double U = 1 - T;
                double X = U * U * U * From.X + 3 * U * U * T * (From.X + From.OutX) + 3 * U * T * T * (To.X + To.InX) + T * T * T * To.X;
                double Y = U * U * U * From.Y + 3 * U * U * T * (From.Y + From.OutY) + 3 * U * T * T * (To.Y + To.InY) + T * T * T * To.Y;
                Line.Add((X, Y));
            }
        }

        return Line;
    }

    public static List<(double X, double Y)> Rounded(double Corner, double Width, double Height, int Steps = 6)
    {
        double RadiusX = Math.Min(0.5, Corner / Math.Max(1, Width));
        double RadiusY = Math.Min(0.5, Corner / Math.Max(1, Height));
        List<(double X, double Y)> Line = [];
        (double X, double Y, double Start)[] Centres = [(1 - RadiusX, RadiusY, -90), (1 - RadiusX, 1 - RadiusY, 0), (RadiusX, 1 - RadiusY, 90), (RadiusX, RadiusY, 180)];
        foreach ((double X, double Y, double Start) in Centres)
        {
            for (int Step = 0; Step <= Steps; Step++)
            {
                double Angle = (Start + Step * 90.0 / Steps) * Math.PI / 180;
                Line.Add((X + Math.Cos(Angle) * RadiusX, Y + Math.Sin(Angle) * RadiusY));
            }
        }

        return Line;
    }
}

public static class CurveMath
{
    public static double[] Table(IReadOnlyList<CurvePoint>? Points, int Size = 256)
    {
        double[] Result = new double[Size];
        List<CurvePoint> Sorted = (Points ?? []).OrderBy(Point => Point.X).ToList();
        if (Sorted.Count < 2)
        {
            for (int Index = 0; Index < Size; Index++)
            {
                Result[Index] = Index / (double)(Size - 1);
            }

            return Result;
        }

        int Count = Sorted.Count;
        double[] Slopes = new double[Count];
        double[] Secants = new double[Count - 1];
        for (int Index = 0; Index < Count - 1; Index++)
        {
            Secants[Index] = (Sorted[Index + 1].Y - Sorted[Index].Y) / Math.Max(1e-6, Sorted[Index + 1].X - Sorted[Index].X);
        }

        Slopes[0] = Secants[0];
        Slopes[^1] = Secants[^1];
        for (int Index = 1; Index < Count - 1; Index++)
        {
            Slopes[Index] = Secants[Index - 1] * Secants[Index] <= 0 ? 0 : (Secants[Index - 1] + Secants[Index]) / 2;
        }

        for (int Index = 0; Index < Count - 1; Index++)
        {
            if (Secants[Index] == 0)
            {
                Slopes[Index] = Slopes[Index + 1] = 0;
                continue;
            }

            double A = Slopes[Index] / Secants[Index];
            double B = Slopes[Index + 1] / Secants[Index];
            double Length = A * A + B * B;
            if (Length > 9)
            {
                double Scale = 3 / Math.Sqrt(Length);
                Slopes[Index] = Scale * A * Secants[Index];
                Slopes[Index + 1] = Scale * B * Secants[Index];
            }
        }

        for (int Sample = 0; Sample < Size; Sample++)
        {
            double X = Sample / (double)(Size - 1);
            int Segment = 0;
            while (Segment < Count - 2 && X > Sorted[Segment + 1].X)
            {
                Segment++;
            }

            CurvePoint From = Sorted[Segment];
            CurvePoint To = Sorted[Segment + 1];
            double Span = Math.Max(1e-6, To.X - From.X);
            double T = Math.Clamp((X - From.X) / Span, 0, 1);
            double T2 = T * T;
            double T3 = T2 * T;
            double Value = X <= From.X ? From.Y : X >= To.X && Segment == Count - 2 ? To.Y
                : (2 * T3 - 3 * T2 + 1) * From.Y + (T3 - 2 * T2 + T) * Span * Slopes[Segment] + (-2 * T3 + 3 * T2) * To.Y + (T3 - T2) * Span * Slopes[Segment + 1];
            Result[Sample] = Math.Clamp(Value, 0, 1);
        }

        return Result;
    }
}

public sealed record EffectParameter(string Name, string Label, double Minimum, double Maximum, double Default, string Format = "0.00");

public sealed record EffectDefinition(string Kind, string Name, string Description, IReadOnlyList<EffectParameter> Parameters, string? Shader = null, int Sound = 0, PluginSdk.IAudioEffect? Processor = null, string Group = "")
{
    public bool IsAudio => Sound > 0;

    public EffectParameter? Parameter(string Name) => Parameters.FirstOrDefault(Item => Item.Name == Name);

    public string Label(string Name, double Value)
    {
        EffectParameter? Item = Parameter(Name);
        return Value.ToString(Item?.Format ?? "0.00", CultureInfo.InvariantCulture);
    }
}

public static class EffectCatalog
{
    private static readonly List<EffectDefinition> Registered = [];

    public static readonly IReadOnlyList<EffectDefinition> BuiltIn =
    [
        new("Color", "Color", "Exposure, white balance, lift, gamma and gain, curves, and an optional qualifier",
        [
            new("Exposure", "Exposure", -4, 4, 0, "+0.00;-0.00;0.00"),
            new("Temperature", "Warmth", -1, 1, 0),
            new("Tint", "Tint", -1, 1, 0),
            new("Contrast", "Contrast", -1, 1, 0),
            new("Saturation", "Saturation", 0, 2, 1, "0%"),
            new("Lift", "Lift", -0.5, 0.5, 0),
            new("LiftRed", "Lift red", -0.5, 0.5, 0),
            new("LiftGreen", "Lift green", -0.5, 0.5, 0),
            new("LiftBlue", "Lift blue", -0.5, 0.5, 0),
            new("Gamma", "Gamma", -0.5, 0.5, 0),
            new("GammaRed", "Gamma red", -0.5, 0.5, 0),
            new("GammaGreen", "Gamma green", -0.5, 0.5, 0),
            new("GammaBlue", "Gamma blue", -0.5, 0.5, 0),
            new("Gain", "Gain", -0.5, 0.5, 0),
            new("GainRed", "Gain red", -0.5, 0.5, 0),
            new("GainGreen", "Gain green", -0.5, 0.5, 0),
            new("GainBlue", "Gain blue", -0.5, 0.5, 0),
            new("Qualify", "Qualifier", 0, 1, 0, "0"),
            new("HueCentre", "Hue", 0, 360, 120, "0°"),
            new("HueWidth", "Hue range", 0, 180, 40, "0°"),
            new("SaturationLow", "Saturation from", 0, 1, 0.15, "0%"),
            new("SaturationHigh", "Saturation to", 0, 1, 1, "0%"),
            new("LumaLow", "Luma from", 0, 1, 0, "0%"),
            new("LumaHigh", "Luma to", 0, 1, 1, "0%"),
            new("Softness", "Softness", 0, 1, 0.1, "0%"),
            new("ShowKey", "Show qualifier", 0, 1, 0, "0")
        ], Group: "Color"),
        new("Lut", "LUT", "Apply a .cube look-up table", [new("Intensity", "Intensity", 0, 1, 1, "0%")], Group: "Color"),
        new("Blur", "Blur", "Gaussian blur", [new("Radius", "Radius", 0, 200, 12, "0 px")], Group: "Blur and sharpen"),
        new("Glow", "Glow", "Blooms the bright parts of the picture",
            [new("Threshold", "Threshold", 0, 1, 0.7, "0%"), new("Radius", "Radius", 0, 200, 24, "0 px"), new("Intensity", "Intensity", 0, 3, 1)], Group: "Blur and sharpen"),
        new("Sharpen", "Sharpen", "Unsharp mask", [new("Amount", "Amount", 0, 3, 0.8), new("Radius", "Radius", 0.5, 10, 1.5, "0.0 px")], Group: "Blur and sharpen"),
        new("Grain", "Film grain", "Moving grain, different on every frame", [new("Amount", "Amount", 0, 1, 0.15, "0%"), new("Size", "Size", 1, 4, 1.5, "0.0")], Group: "Stylize"),
        new("Vignette", "Vignette", "Darkens the edges of the frame",
            [new("Amount", "Amount", 0, 1, 0.5, "0%"), new("Size", "Size", 0, 1, 0.6, "0%"), new("Softness", "Softness", 0.01, 1, 0.5, "0%")], Group: "Stylize"),
        new("Distort", "Distort", "Lens bulge and wave",
            [new("Bulge", "Bulge", -1, 1, 0.3), new("Wave", "Wave", 0, 60, 0, "0 px"), new("Wavelength", "Wavelength", 10, 800, 160, "0 px"), new("WaveSpeed", "Wave speed", 0, 10, 1, "0.0")], Group: "Distort"),
        new("Chromatic", "Chromatic aberration", "Splits red and blue towards the edges", [new("Amount", "Amount", 0, 40, 4, "0.0 px")], Group: "Stylize"),
        new("Key", "Chroma key", "Removes a colour, usually a green or blue screen",
            [new("Hue", "Key hue", 0, 360, 120, "0°"), new("Tolerance", "Tolerance", 0, 1, 0.3, "0%"), new("Softness", "Softness", 0, 1, 0.12, "0%"), new("Spill", "Spill", 0, 1, 0.6, "0%")], Group: "Color"),
        new("AudioEq", "Three-band EQ", "Low, mid and high shelves of the old equalizer",
            [new("Low", "Low", -24, 24, 0, "+0.0 dB;-0.0 dB;0 dB"), new("Mid", "Mid", -24, 24, 0, "+0.0 dB;-0.0 dB;0 dB"), new("High", "High", -24, 24, 0, "+0.0 dB;-0.0 dB;0 dB")], Sound: 1),
        new("AudioHighPass", "High-pass", "Cuts rumble below a frequency", [new("Frequency", "Frequency", 20, 2000, 80, "0 Hz")], Sound: 2),
        new("AudioLowPass", "Low-pass", "Cuts hiss above a frequency", [new("Frequency", "Frequency", 500, 20000, 12000, "0 Hz")], Sound: 3),
        new("AudioGate", "Noise gate", "Mutes the quiet parts between words", [new("Threshold", "Threshold", -80, -1, -45, "0 dB")], Sound: 4),
        new("AudioCompressor", "Compressor", "Evens out loud and quiet parts",
            [new("Threshold", "Threshold", -60, 0, -18, "0 dB"), new("Ratio", "Ratio", 1, 20, 4, "0.0:1"), new("Attack", "Attack", 0.1, 200, 20, "0.0 ms"), new("Release", "Release", 5, 2000, 250, "0 ms"), new("Makeup", "Makeup", 0, 24, 0, "0.0 dB")], Sound: 5),
        new("AudioLimiter", "Limiter", "Stops peaks going over a ceiling", [new("Ceiling", "Ceiling", -20, 0, -1, "0.0 dB")], Sound: 6),
        new("AudioReverb", "Reverb", "A small room around the sound", [new("Amount", "Amount", 0, 1, 0.3, "0%")], Sound: 7),
        new("ParametricEq", "Parametric EQ", "Four bands: a low shelf, two bells and a high shelf",
        [
            new("LowFrequency", "Low freq", 20, 1000, 100, "0 Hz"), new("LowGain", "Low gain", -24, 24, 0, "+0.0 dB;-0.0 dB;0 dB"), new("LowQ", "Low Q", 0.3, 4, 0.7, "0.00"),
            new("MidFrequency", "Mid freq", 100, 8000, 500, "0 Hz"), new("MidGain", "Mid gain", -24, 24, 0, "+0.0 dB;-0.0 dB;0 dB"), new("MidQ", "Mid Q", 0.3, 8, 1, "0.00"),
            new("PresenceFrequency", "Presence freq", 500, 16000, 3000, "0 Hz"), new("PresenceGain", "Presence gain", -24, 24, 0, "+0.0 dB;-0.0 dB;0 dB"), new("PresenceQ", "Presence Q", 0.3, 8, 1, "0.00"),
            new("HighFrequency", "High freq", 2000, 20000, 10000, "0 Hz"), new("HighGain", "High gain", -24, 24, 0, "+0.0 dB;-0.0 dB;0 dB"), new("HighQ", "High Q", 0.3, 4, 0.7, "0.00")
        ], Sound: 8),
        new("DeEsser", "De-esser", "Softens sharp s sounds", [new("Frequency", "Frequency", 3000, 12000, 6500, "0 Hz"), new("Threshold", "Threshold", -60, 0, -30, "0 dB"), new("Amount", "Most cut", 0, 24, 8, "0 dB")], Sound: 9),
        new("NoiseReduction", "Noise reduction", "Learns the steady hiss under the sound and turns it down",
            [new("Reduction", "Reduction", 0, 40, 12, "0 dB"), new("Sensitivity", "Sensitivity", 0, 20, 6, "0 dB")], Sound: 10),
        new("Vst3", "VST3 plugin", "Runs a VST3 effect in its own process so a crash can't take Sequence down", [new("Mix", "Mix", 0, 1, 1, "0%")], Sound: 11),
        .. ShaderEffects.All
    ];

    public static IEnumerable<EffectDefinition> All => BuiltIn.Concat(Registered);

    public static EffectDefinition? Find(string Kind) => All.FirstOrDefault(Definition => Definition.Kind == Kind) ?? Engine.Transitions.Definitions.FirstOrDefault(Definition => Definition.Kind == Kind);

    public static void Register(EffectDefinition Definition)
    {
        lock (Registered)
        {
            Registered.RemoveAll(Item => Item.Kind == Definition.Kind);
            Registered.Add(Definition);
        }
    }

    public static void Unregister(string Kind)
    {
        lock (Registered)
        {
            Registered.RemoveAll(Item => Item.Kind == Kind);
        }
    }
}

public enum BlendMode
{
    Normal,
    Add,
    Multiply,
    Screen,
    Overlay,
    SoftLight,
    Darken,
    Lighten,
    Difference
}

public enum MatteMode
{
    None,
    Alpha,
    AlphaInverted,
    Luma,
    LumaInverted
}

public enum MaskMode
{
    Add,
    Subtract,
    Intersect
}

public enum ShapeKind
{
    Rectangle,
    Ellipse,
    Pen
}

public enum PathOperation
{
    Union,
    Subtract,
    Intersect,
    Exclude
}
