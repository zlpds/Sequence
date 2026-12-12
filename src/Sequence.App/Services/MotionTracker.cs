using System.Diagnostics;
using System.Globalization;
using Sequence.App.Models;

namespace Sequence.App.Services;

public static class MotionTracker
{
    private const int WorkingWidth = 480;
    private const int Patch = 15;
    private const int Search = 28;

    public sealed record Frames(int Width, int Height, IReadOnlyList<byte[]> Pictures);

    public static async Task<Frames> ReadAsync(string FilePath, double SourceStart, double SourceLength, double FramesPerSecond, CancellationToken Cancellation)
    {
        string Ffmpeg = FfmpegExportService.FindFfmpeg() ?? throw new FileNotFoundException("FFmpeg wasn't found, so tracking can't read the clip.");
        (int Width, int Height) = await SizeAsync(Ffmpeg, FilePath, Cancellation);
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in new[] { "-v", "error", "-ss", Number(SourceStart), "-t", Number(SourceLength), "-i", FilePath,
            "-vf", $"fps={Number(FramesPerSecond)},scale={Width}:{Height},format=gray", "-f", "rawvideo", "-" })
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Process = Process.Start(Start)!;
        _ = Process.StandardError.ReadToEndAsync(Cancellation);
        List<byte[]> Pictures = [];
        Stream Output = Process.StandardOutput.BaseStream;
        while (true)
        {
            byte[] Picture = new byte[Width * Height];
            int Read = 0;
            while (Read < Picture.Length)
            {
                int Got = await Output.ReadAsync(Picture.AsMemory(Read), Cancellation);
                if (Got == 0)
                {
                    break;
                }

                Read += Got;
            }

            if (Read < Picture.Length)
            {
                break;
            }

            Pictures.Add(Picture);
        }

        await Process.WaitForExitAsync(Cancellation);
        return new Frames(Width, Height, Pictures);
    }

    private static async Task<(int Width, int Height)> SizeAsync(string Ffmpeg, string FilePath, CancellationToken Cancellation)
    {
        MediaAsset Probe = new() { FilePath = FilePath, Kind = MediaKind.Video };
        await MediaImportService.ProbeAsync(Probe);
        double Aspect = Probe.Width > 0 && Probe.Height > 0 ? Probe.Height / (double)Probe.Width : 9 / 16.0;
        int Width = Math.Min(WorkingWidth, Math.Max(16, Probe.Width));
        return (Width & ~1, Math.Max(2, (int)Math.Round(Width * Aspect / 2) * 2));
    }

    public static List<(double X, double Y)?> Follow(Frames Clip, double StartX, double StartY)
    {
        List<(double X, double Y)?> Path = [(StartX, StartY)];
        double X = StartX * Clip.Width;
        double Y = StartY * Clip.Height;
        (double X, double Y) Velocity = (0, 0);
        (byte[] Picture, double X, double Y) Reference = (Clip.Pictures[0], X, Y);
        for (int Index = 1; Index < Clip.Pictures.Count; Index++)
        {
            double GuessX = X + Velocity.X;
            double GuessY = Y + Velocity.Y;
            (double X, double Y, double Score)? Found = Match(Reference.Picture, Reference.X, Reference.Y, Clip.Pictures[Index], Clip.Width, Clip.Height, GuessX, GuessY);
            if (Found is not { Score: >= 0.8 } && Reference.Picture != Clip.Pictures[Index - 1])
            {
                Reference = (Clip.Pictures[Index - 1], X, Y);
                Found = Match(Reference.Picture, Reference.X, Reference.Y, Clip.Pictures[Index], Clip.Width, Clip.Height, GuessX, GuessY);
            }

            if (Found is not { Score: >= 0.5 } Hit)
            {
                for (int Rest = Index; Rest < Clip.Pictures.Count; Rest++)
                {
                    Path.Add(null);
                }

                break;
            }

            Velocity = (Hit.X - X, Hit.Y - Y);
            (X, Y) = (Hit.X, Hit.Y);
            Path.Add((X / Clip.Width, Y / Clip.Height));
        }

        return Path;
    }

    private static (double X, double Y, double Score)? Match(byte[] Reference, double ReferenceX, double ReferenceY, byte[] After, int Width, int Height, double GuessX, double GuessY)
    {
        int FromX = (int)Math.Round(ReferenceX);
        int FromY = (int)Math.Round(ReferenceY);
        int CentreX = (int)Math.Round(GuessX);
        int CentreY = (int)Math.Round(GuessY);
        if (!Inside(FromX, FromY, Width, Height) || !Inside(CentreX, CentreY, Width, Height))
        {
            return null;
        }

        double Best = double.NegativeInfinity;
        (int X, int Y) Where = (CentreX, CentreY);
        double[,] Scores = new double[Search * 2 + 1, Search * 2 + 1];
        for (int OffsetY = -Search; OffsetY <= Search; OffsetY++)
        {
            for (int OffsetX = -Search; OffsetX <= Search; OffsetX++)
            {
                int CandidateX = CentreX + OffsetX;
                int CandidateY = CentreY + OffsetY;
                double Score = Inside(CandidateX, CandidateY, Width, Height)
                    ? Correlation(Reference, After, Width, FromX, FromY, CandidateX, CandidateY)
                    : double.NegativeInfinity;
                Scores[OffsetY + Search, OffsetX + Search] = Score;
                Score -= 0.002 * Math.Sqrt(OffsetX * OffsetX + OffsetY * OffsetY);
                if (Score > Best)
                {
                    Best = Score;
                    Where = (CandidateX, CandidateY);
                }
            }
        }

        int GridX = Where.X - CentreX + Search;
        int GridY = Where.Y - CentreY + Search;
        double Peak = Scores[GridY, GridX];
        double FineX = Refine(GridX > 0 ? Scores[GridY, GridX - 1] : Peak, Peak, GridX < Search * 2 ? Scores[GridY, GridX + 1] : Peak);
        double FineY = Refine(GridY > 0 ? Scores[GridY - 1, GridX] : Peak, Peak, GridY < Search * 2 ? Scores[GridY + 1, GridX] : Peak);
        return (Where.X + FineX + (ReferenceX - FromX), Where.Y + FineY + (ReferenceY - FromY), Peak);
    }

    private static bool Inside(int X, int Y, int Width, int Height) => X >= Patch && Y >= Patch && X < Width - Patch && Y < Height - Patch;

    private static double Refine(double Left, double Middle, double Right)
    {
        double Bend = Left - 2 * Middle + Right;
        return double.IsFinite(Bend) && Bend < 0 ? Math.Clamp(0.5 * (Left - Right) / Bend, -0.5, 0.5) : 0;
    }

    private static double Correlation(byte[] Before, byte[] After, int Width, int FromX, int FromY, int ToX, int ToY)
    {
        double SumA = 0, SumB = 0, SumAA = 0, SumBB = 0, SumAB = 0;
        int Count = 0;
        for (int Row = -Patch; Row <= Patch; Row++)
        {
            int A = (FromY + Row) * Width + FromX;
            int B = (ToY + Row) * Width + ToX;
            for (int Column = -Patch; Column <= Patch; Column++)
            {
                double Left = Before[A + Column];
                double Right = After[B + Column];
                SumA += Left;
                SumB += Right;
                SumAA += Left * Left;
                SumBB += Right * Right;
                SumAB += Left * Right;
                Count++;
            }
        }

        double Covariance = SumAB - SumA * SumB / Count;
        double Spread = Math.Sqrt(Math.Max(1e-9, (SumAA - SumA * SumA / Count) * (SumBB - SumB * SumB / Count)));
        return Spread < 1 ? 0 : Covariance / Spread;
    }

    public readonly record struct Similarity(double Scale, double Turn, double ShiftX, double ShiftY, double PivotX, double PivotY)
    {
        public (double X, double Y) Map(double X, double Y, double Aspect)
        {
            (double TurnedX, double TurnedY) = Rotate(X - PivotX, Y - PivotY, Aspect);
            return (PivotX + TurnedX + ShiftX, PivotY + TurnedY + ShiftY);
        }

        public (double X, double Y) Rotate(double X, double Y, double Aspect)
        {
            double Cos = Math.Cos(Turn) * Scale;
            double Sin = Math.Sin(Turn) * Scale;
            double Across = X * Aspect;
            return ((Across * Cos - Y * Sin) / Aspect, Across * Sin + Y * Cos);
        }
    }

    public static Similarity Fit(IReadOnlyList<(double X, double Y)> From, IReadOnlyList<(double X, double Y)> To, double Aspect)
    {
        double CentreFromX = From.Average(Point => Point.X);
        double CentreFromY = From.Average(Point => Point.Y);
        double CentreToX = To.Average(Point => Point.X);
        double CentreToY = To.Average(Point => Point.Y);
        double Dot = 0, Cross = 0, Norm = 0;
        for (int Index = 0; Index < From.Count; Index++)
        {
            double AX = (From[Index].X - CentreFromX) * Aspect;
            double AY = From[Index].Y - CentreFromY;
            double BX = (To[Index].X - CentreToX) * Aspect;
            double BY = To[Index].Y - CentreToY;
            Dot += AX * BX + AY * BY;
            Cross += AX * BY - AY * BX;
            Norm += AX * AX + AY * AY;
        }

        double Scale = Norm < 1e-12 ? 1 : Math.Sqrt(Dot * Dot + Cross * Cross) / Norm;
        return new Similarity(Scale, Norm < 1e-12 ? 0 : Math.Atan2(Cross, Dot), CentreToX - CentreFromX, CentreToY - CentreFromY, CentreFromX, CentreFromY);
    }

    public static List<PathKey> TrackMask(Frames Clip, IReadOnlyList<PathPoint> Shape, double StartLocal, double FramesPerSecond)
    {
        double Left = Shape.Min(Point => Point.X), Right = Shape.Max(Point => Point.X);
        double Top = Shape.Min(Point => Point.Y), Bottom = Shape.Max(Point => Point.Y);
        double InsetX = (Right - Left) * 0.25, InsetY = (Bottom - Top) * 0.25;
        (double X, double Y)[] Anchors =
        [
            ((Left + Right) / 2, (Top + Bottom) / 2), (Left + InsetX, Top + InsetY), (Right - InsetX, Top + InsetY), (Right - InsetX, Bottom - InsetY), (Left + InsetX, Bottom - InsetY)
        ];
        List<List<(double X, double Y)?>> Paths = Anchors.Select(Anchor => Follow(Clip, Anchor.X, Anchor.Y)).ToList();
        double Aspect = Clip.Width / (double)Clip.Height;
        List<PathKey> Keys = [new(StartLocal, [.. Shape])];
        for (int Index = 1; Index < Clip.Pictures.Count; Index++)
        {
            List<int> Alive = Enumerable.Range(0, Anchors.Length).Where(Anchor => Paths[Anchor][Index] is not null).ToList();
            if (Alive.Count == 0)
            {
                break;
            }

            List<(double X, double Y)> From = Alive.Select(Anchor => Anchors[Anchor]).ToList();
            List<(double X, double Y)> To = Alive.Select(Anchor => Paths[Anchor][Index]!.Value).ToList();
            Similarity Step = Alive.Count >= 3 ? Fit(From, To, Aspect) : new Similarity(1, 0, To[0].X - From[0].X, To[0].Y - From[0].Y, From[0].X, From[0].Y);
            List<PathPoint> Moved = Shape.Select(Point =>
            {
                (double X, double Y) = Step.Map(Point.X, Point.Y, Aspect);
                (double InX, double InY) = Step.Rotate(Point.InX, Point.InY, Aspect);
                (double OutX, double OutY) = Step.Rotate(Point.OutX, Point.OutY, Aspect);
                return new PathPoint(X, Y, InX, InY, OutX, OutY);
            }).ToList();
            Keys.Add(new PathKey(StartLocal + Index / FramesPerSecond, Moved));
        }

        return Keys;
    }

    public static List<(double Local, double X, double Y, double Turn)> Steady(Frames Clip, double StartLocal, double FramesPerSecond, double CentreX = 0.5, double CentreY = 0.5)
    {
        (double X, double Y)[] Anchors = [(CentreX - 0.2, CentreY - 0.2), (CentreX + 0.2, CentreY - 0.2), (CentreX + 0.2, CentreY + 0.2), (CentreX - 0.2, CentreY + 0.2), (CentreX, CentreY)];
        List<List<(double X, double Y)?>> Paths = Anchors.Select(Anchor => Follow(Clip, Anchor.X, Anchor.Y)).ToList();
        double Aspect = Clip.Width / (double)Clip.Height;
        List<(double X, double Y, double Turn)> Motion = [(0, 0, 0)];
        for (int Index = 1; Index < Clip.Pictures.Count; Index++)
        {
            List<int> Alive = Enumerable.Range(0, Anchors.Length).Where(Anchor => Paths[Anchor][Index] is not null).ToList();
            if (Alive.Count < 2)
            {
                Motion.Add(Motion[^1]);
                continue;
            }

            Similarity Fitted = Fit(Alive.Select(Anchor => Anchors[Anchor]).ToList(), Alive.Select(Anchor => Paths[Anchor][Index]!.Value).ToList(), Aspect);
            Motion.Add((Fitted.ShiftX, Fitted.ShiftY, Fitted.Turn));
        }

        const int Window = 15;
        List<(double Local, double X, double Y, double Turn)> Corrections = [];
        for (int Index = 0; Index < Motion.Count; Index++)
        {
            int From = Math.Max(0, Index - Window);
            int To = Math.Min(Motion.Count - 1, Index + Window);
            double SmoothX = 0, SmoothY = 0, SmoothTurn = 0;
            for (int Near = From; Near <= To; Near++)
            {
                SmoothX += Motion[Near].X;
                SmoothY += Motion[Near].Y;
                SmoothTurn += Motion[Near].Turn;
            }

            int Count = To - From + 1;
            Corrections.Add((StartLocal + Index / FramesPerSecond, SmoothX / Count - Motion[Index].X, SmoothY / Count - Motion[Index].Y, (SmoothTurn / Count - Motion[Index].Turn) * 180 / Math.PI));
        }

        return Corrections;
    }

    private static string Number(double Value) => Value.ToString("0.####", CultureInfo.InvariantCulture);
}
