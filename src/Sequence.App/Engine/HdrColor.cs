using System.Numerics;

namespace Sequence.App.Engine;

internal static class HdrColor
{
    private const double M1 = 0.1593017578125;
    private const double M2 = 78.84375;
    private const double C1 = 0.8359375;
    private const double C2 = 18.8515625;
    private const double C3 = 18.6875;

    public static Vector3 Encode(Vector3 Sdr, int Output)
    {
        Vector3 Linear = new((float)Math.Pow(Math.Clamp(Sdr.X, 0, 1), 2.4), (float)Math.Pow(Math.Clamp(Sdr.Y, 0, 1), 2.4), (float)Math.Pow(Math.Clamp(Sdr.Z, 0, 1), 2.4));
        Vector3 Wide = new(
            0.6274f * Linear.X + 0.3293f * Linear.Y + 0.0433f * Linear.Z,
            0.0691f * Linear.X + 0.9195f * Linear.Y + 0.0114f * Linear.Z,
            0.0164f * Linear.X + 0.0880f * Linear.Y + 0.8956f * Linear.Z);
        return new Vector3((float)Channel(Wide.X * 203, Output), (float)Channel(Wide.Y * 203, Output), (float)Channel(Wide.Z * 203, Output));
    }

    private static double Channel(double Nits, int Output)
    {
        if (Output == 1)
        {
            double Level = Math.Pow(Math.Clamp(Nits / 10000, 0, 1), M1);
            return Math.Pow((C1 + C2 * Level) / (1 + C3 * Level), M2);
        }

        double Scene = Math.Pow(Math.Clamp(Nits / 1000, 0, 1), 1 / 1.2);
        return Scene <= 1.0 / 12 ? Math.Sqrt(3 * Scene) : 0.17883277 * Math.Log(12 * Scene - 0.28466892) + 0.55991073;
    }
}
