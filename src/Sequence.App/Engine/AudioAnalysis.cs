namespace Sequence.App.Engine;

internal static class AudioAnalysis
{
    private const int Hop = AudioCache.Rate / 100;

    private static double[] Levels(PcmSource Source, double From, double To)
    {
        long First = Math.Max(0, (long)(From * AudioCache.Rate));
        long Last = Math.Min(Source.Frames, (long)(To * AudioCache.Rate));
        double[] Result = new double[Math.Max(0, (int)((Last - First) / Hop))];
        for (int Index = 0; Index < Result.Length; Index++)
        {
            double Sum = 0;
            for (long Frame = First + (long)Index * Hop, End = Frame + Hop; Frame < End; Frame++)
            {
                float Left = Source.At(Frame, 0);
                float Right = Source.At(Frame, 1);
                Sum += (Left * Left + Right * Right) / 2;
            }

            Result[Index] = Sum / Hop;
        }

        return Result;
    }

    private static double Decibels(double Power) => 10 * Math.Log10(Math.Max(Power, 1e-8));

    public static List<(double From, double To)> Silences(PcmSource Source, double From, double To, double Shortest)
    {
        double[] Power = Levels(Source, From, To);
        if (Power.Length == 0)
        {
            return [];
        }

        double[] Sorted = [.. Power.Select(Decibels).Order()];
        double Floor = Sorted[(int)(Sorted.Length * 0.1)];
        double Loud = Sorted[(int)(Sorted.Length * 0.95)];
        double Threshold = Math.Min(Loud - Config.SilenceBelowLoudDb, Floor + Config.SilenceAboveFloorDb);
        List<(double From, double To)> Quiet = [];
        int? Began = null;
        for (int Index = 0; Index <= Power.Length; Index++)
        {
            bool Silent = Index < Power.Length && Decibels(Power[Index]) < Threshold;
            if (Silent)
            {
                Began ??= Index;
            }
            else if (Began is { } Start)
            {
                if ((Index - Start) / 100.0 >= Shortest)
                {
                    Quiet.Add((From + Start / 100.0, From + Index / 100.0));
                }

                Began = null;
            }
        }

        return Quiet;
    }

    public static List<double> Beats(PcmSource Source, double From, double To)
    {
        double[] Power = Levels(Source, From, To);
        if (Power.Length < 400)
        {
            return [];
        }

        double[] Onset = new double[Power.Length];
        for (int Index = 1; Index < Power.Length; Index++)
        {
            Onset[Index] = Math.Max(0, Decibels(Power[Index]) - Decibels(Power[Index - 1]));
        }

        double Mean = Onset.Average();
        double Best = 0;
        int Period = 0;
        for (int Lag = 100 * 60 / Config.FastestBeatsPerMinute; Lag <= 100 * 60 / Config.SlowestBeatsPerMinute; Lag++)
        {
            double Sum = 0;
            for (int Index = Lag; Index < Onset.Length; Index++)
            {
                Sum += (Onset[Index] - Mean) * (Onset[Index - Lag] - Mean);
            }

            double Tempo = 6000.0 / Lag;
            double Score = Sum / (Onset.Length - Lag) * Math.Exp(-0.5 * Math.Pow(Math.Log2(Tempo / 120), 2));
            if (Score > Best)
            {
                (Best, Period) = (Score, Lag);
            }
        }

        if (Period == 0)
        {
            return [];
        }

        int Phase = Enumerable.Range(0, Period).MaxBy(Start =>
        {
            double Sum = 0;
            for (int Index = Start; Index < Onset.Length; Index += Period)
            {
                Sum += Onset[Index];
            }

            return Sum;
        });
        List<double> Found = [];
        int Reach = Math.Max(1, Period / 10);
        for (double Expected = Phase; Expected < Onset.Length; Expected += Period)
        {
            int Centre = (int)Math.Round(Expected);
            int Peak = Enumerable.Range(Math.Max(0, Centre - Reach), Math.Min(Onset.Length, Centre + Reach + 1) - Math.Max(0, Centre - Reach)).MaxBy(Index => Onset[Index]);
            if (Onset[Peak] > Mean * 2)
            {
                Expected = Peak;
            }

            Found.Add(From + Expected / 100);
        }

        return Found;
    }
}
