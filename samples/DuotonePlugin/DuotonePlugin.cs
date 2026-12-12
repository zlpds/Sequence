using Sequence.PluginSdk;

namespace DuotonePlugin;

public sealed class DuotonePlugin : ISequencePlugin
{
    public string Id => "sample.duotone";
    public string Name => "Duotone";
    public Version Version => new(1, 0);
    public string Author => "Sequence samples";
    public string Description => "A shader effect that maps the picture's brightness between two colours.";
    public Version MinimumApiVersion => new(1, 4);

    public void Initialize(IPluginHost Host) => Host.RegisterEffect(new Duotone());
}

public sealed class Duotone : IShaderEffect
{
    public string Id => "sample.duotone";
    public string DisplayName => "Duotone";
    public EffectTarget Target => EffectTarget.Video;
    public string Category => "Stylize";

    public IReadOnlyList<EffectParameter> Parameters { get; } =
    [
        new("Mix", "Mix", 0, 1, 1),
        new("Hue", "Highlight hue", 0, 360, 40),
        new("Contrast", "Contrast", 0.2, 3, 1.2)
    ];

    public string Shader => """
        float3 FromHue(float Hue)
        {
            float3 Turn = abs(frac(Hue / 360 + float3(0, 2.0 / 3, 1.0 / 3)) * 6 - 3) - 1;
            return saturate(Turn);
        }

        float4 Effect(float2 Uv, float4 Color)
        {
            if (Color.a <= 0) return Color;
            float3 Plain = Color.rgb / Color.a;
            float Level = saturate((dot(Plain, float3(0.2126, 0.7152, 0.0722)) - 0.5) * Parameter(2) + 0.5);
            float3 Shadow = float3(0.08, 0.06, 0.2);
            float3 Toned = lerp(Shadow, FromHue(Parameter(1)), Level);
            return float4(lerp(Plain, Toned, Parameter(0)) * Color.a, Color.a);
        }
        """;
}
