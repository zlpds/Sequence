using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.PluginSdk;

namespace Sequence.App.Services;

internal static class Footage
{
    private static readonly Regex FrameChange = new(@"lavfi\.scd\.mafd=([0-9.]+)", RegexOptions.Compiled);

    public static async Task<byte[]> SheetAsync(ProjectState Scene, IReadOnlyList<double> Times, CancellationToken Cancellation)
    {
        Dictionary<TimelineClip, GpuFrame?> Texts = await FfmpegExportService.TextImagesAsync(Scene);
        try
        {
            return await Task.Factory.StartNew(() =>
            {
                try
                {
                    return Draw(Scene, Texts, Times, Cancellation);
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            }, Cancellation, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        finally
        {
            foreach (GpuFrame? Text in Texts.Values)
            {
                Text?.Dispose();
            }
        }
    }

    internal static (int Columns, int Width, int Height) Grid(int Count, double Aspect)
    {
        (int Columns, double Width) Best = Enumerable.Range(1, Count)
            .Select(Columns => (Columns, Width: Math.Min(Config.SheetPixels / (double)Columns, Config.SheetPixels / Math.Ceiling(Count / (double)Columns) * Aspect)))
            .MaxBy(Choice => Choice.Width);
        return (Best.Columns, Math.Max(2, (int)Best.Width & ~1), Math.Max(2, (int)(Best.Width / Aspect) & ~1));
    }

    private static byte[] Draw(ProjectState Scene, Dictionary<TimelineClip, GpuFrame?> Texts, IReadOnlyList<double> Times, CancellationToken Cancellation)
    {
        using OffscreenRenderer Renderer = new(Scene, Texts);
        (int Columns, int Width, int Height) = Grid(Times.Count, Renderer.Width / (double)Renderer.Height);
        DrawingVisual Sheet = new();
        using (DrawingContext Context = Sheet.RenderOpen())
        {
            for (int Index = 0; Index < Times.Count; Index++)
            {
                BitmapSource Frame = BitmapSource.Create(Renderer.Width, Renderer.Height, 96, 96, PixelFormats.Bgr32, null, Renderer.RenderOne(Times[Index], Cancellation), Renderer.Width * 4);
                Context.DrawImage(Shrink(Frame, Width, Height), new Rect(Index % Columns * Width, Index / Columns * Height, Width, Height));
                FormattedText Label = new($"{Times[Index].ToString("0.00", CultureInfo.InvariantCulture)}s", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), 16, Brushes.White, 1);
                Point Corner = new(Index % Columns * Width + 4, Index / Columns * Height + 4);
                Context.DrawRectangle(Brushes.Black, null, new Rect(Corner, new Size(Label.Width + 8, Label.Height)));
                Context.DrawText(Label, Corner + new Vector(4, 0));
            }
        }

        JpegBitmapEncoder Encoder = new() { QualityLevel = 80 };
        Encoder.Frames.Add(BitmapFrame.Create(Flatten(Sheet, Columns * Width, (int)Math.Ceiling(Times.Count / (double)Columns) * Height)));
        using MemoryStream Output = new();
        Encoder.Save(Output);
        return Output.ToArray();
    }

    private static RenderTargetBitmap Shrink(BitmapSource Frame, int Width, int Height)
    {
        DrawingVisual Small = new();
        RenderOptions.SetBitmapScalingMode(Small, BitmapScalingMode.HighQuality);
        using (DrawingContext Context = Small.RenderOpen())
        {
            Context.DrawImage(Frame, new Rect(0, 0, Width, Height));
        }

        return Flatten(Small, Width, Height);
    }

    private static RenderTargetBitmap Flatten(Visual Drawn, int Width, int Height)
    {
        RenderTargetBitmap Bitmap = new(Width, Height, 96, 96, PixelFormats.Pbgra32);
        Bitmap.Render(Drawn);
        Bitmap.Freeze();
        return Bitmap;
    }

    public static async Task<IReadOnlyList<Moment>> MomentsAsync(MediaAsset Asset, double From, double To, int Count, CancellationToken Cancellation)
    {
        List<Moment> Found = [];
        if (Asset.Peaks is { } Peaks)
        {
            int Wide = (int)(Config.PeaksPerSecond * Config.MomentStepSeconds);
            List<double> Levels = Peaks.Skip((int)(From * Config.PeaksPerSecond)).Take((int)((To - From) * Config.PeaksPerSecond)).Chunk(Wide).Select(Part => (double)Part.Max()).ToList();
            Found.AddRange(Rises(Levels, Count).Select(Hit => new Moment(From + Hit.Index * Config.MomentStepSeconds, "sound", Hit.Strength)));
        }

        if (Asset.Kind == MediaKind.Video && FfmpegExportService.FindFfmpeg() is { } Ffmpeg)
        {
            List<double> Changes = await ChangesAsync(Ffmpeg, Asset.FilePath, From, To - From, Cancellation);
            Found.AddRange(Rises(Changes, Count).Select(Hit => new Moment(From + Hit.Index * Config.MomentStepSeconds, "picture", Hit.Strength)));
        }

        return [.. Found.OrderBy(Hit => Hit.Time)];
    }

    internal static List<(int Index, double Strength)> Rises(IReadOnlyList<double> Levels, int Count)
    {
        int Second = (int)(1 / Config.MomentStepSeconds);
        List<(int Index, double Strength)> Kept = [];
        foreach ((int Index, double Strength) in Levels
            .Select((Level, Index) => (Index, Strength: Level - Levels.Skip(Index - Second).Take(Math.Min(Index, Second)).DefaultIfEmpty(Level).Average()))
            .Where(Rise => Rise.Strength > 0)
            .OrderByDescending(Rise => Rise.Strength))
        {
            if (Kept.Count == Count)
            {
                break;
            }

            if (Kept.All(Other => Math.Abs(Other.Index - Index) >= Second))
            {
                Kept.Add((Index, Strength));
            }
        }

        return Kept.Select(Hit => (Hit.Index, Math.Round(Hit.Strength / Kept[0].Strength, 2))).ToList();
    }

    private static async Task<List<double>> ChangesAsync(string Ffmpeg, string FilePath, double From, double Length, CancellationToken Cancellation)
    {
        ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string Argument in new[] { "-hide_banner", "-nostats", "-ss", From.ToString("0.###", CultureInfo.InvariantCulture), "-t", Length.ToString("0.###", CultureInfo.InvariantCulture),
            "-i", FilePath, "-an", "-vf", $"fps={(1 / Config.MomentStepSeconds).ToString(CultureInfo.InvariantCulture)},scale=160:-2,scdet,metadata=print", "-f", "null", "-" })
        {
            Start.ArgumentList.Add(Argument);
        }

        using Process Running = Process.Start(Start)!;
        Scheduler.Lower(Running, ProcessPriorityClass.BelowNormal);
        using CancellationTokenRegistration Stop = Cancellation.Register(() => Running.Kill());
        string Log = await Running.StandardError.ReadToEndAsync(Cancellation);
        return FrameChange.Matches(Log).Select(Match => double.Parse(Match.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
    }
}
