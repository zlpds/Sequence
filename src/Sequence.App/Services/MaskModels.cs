using System.Collections.Concurrent;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;
using Sequence.App.Models;
using Sequence.PluginSdk;

namespace Sequence.App.Services;

internal sealed class SimilarColour : IMaskModel
{
    public string Id => "similar-colour";
    public string DisplayName => "Similar colour";
    public string Description => "Grows from the point you pick over everything of a similar colour, and follows it from frame to frame";

    public Task<byte[]> SegmentAsync(MaskRequest Request, CancellationToken CancellationToken) => Task.Run(() => Segment(Request), CancellationToken);

    private static (float Y, float Cb, float Cr) Colour(byte[] Bgra, int Index)
    {
        float B = Bgra[Index * 4] / 255f;
        float G = Bgra[Index * 4 + 1] / 255f;
        float R = Bgra[Index * 4 + 2] / 255f;
        float Y = 0.2126f * R + 0.7152f * G + 0.0722f * B;
        return (Y, (B - Y) * 0.539f, (R - Y) * 0.635f);
    }

    private static byte[] Segment(MaskRequest Request)
    {
        int Width = Request.Width;
        int Height = Request.Height;
        int Seed = Math.Clamp((int)(Request.HintY * Height), 0, Height - 1) * Width + Math.Clamp((int)(Request.HintX * Width), 0, Width - 1);
        (float Y, float Cb, float Cr) Reference = Colour(Request.Bgra, Seed);
        if (Request.Previous is { } Previous && Previous.Count(Value => Value > 127) > 16)
        {
            (double Sum, double X, double Y, double Cb, double Cr) = (0, 0, 0, 0, 0);
            for (int Index = 0; Index < Previous.Length; Index++)
            {
                if (Previous[Index] > 127)
                {
                    (_, float PCb, float PCr) = Colour(Request.Bgra, Index);
                    (X, Y, Cb, Cr, Sum) = (X + Index % Width, Y + Index / Width, Cb + PCb, Cr + PCr, Sum + 1);
                }
            }

            int Centre = (int)(Y / Sum) * Width + (int)(X / Sum);
            Seed = Previous[Centre] > 127 ? Centre : Array.FindIndex(Previous, Value => Value > 127);
            Reference = (Colour(Request.Bgra, Seed).Y, (float)(Cb / Sum), (float)(Cr / Sum));
        }

        float Limit = (float)Math.Max(0.01, Request.Tolerance) * 0.5f;
        bool[] Taken = new bool[Width * Height];
        Queue<int> Waiting = new([Seed]);
        Taken[Seed] = true;
        while (Waiting.TryDequeue(out int At))
        {
            int X = At % Width;
            foreach (int Next in new[] { X > 0 ? At - 1 : -1, X < Width - 1 ? At + 1 : -1, At - Width, At + Width })
            {
                if (Next < 0 || Next >= Taken.Length || Taken[Next])
                {
                    continue;
                }

                (float Y, float Cb, float Cr) = Colour(Request.Bgra, Next);
                float Distance = MathF.Sqrt((Y - Reference.Y) * (Y - Reference.Y) * 0.25f + (Cb - Reference.Cb) * (Cb - Reference.Cb) + (Cr - Reference.Cr) * (Cr - Reference.Cr));
                float Allowed = Request.Previous is { } Earlier && Earlier[Next] > 127 ? Limit * 1.5f : Limit;
                if (Distance < Allowed)
                {
                    Taken[Next] = true;
                    Waiting.Enqueue(Next);
                }
            }
        }

        byte[] Mask = new byte[Width * Height];
        for (int Y = 0; Y < Height; Y++)
        {
            for (int X = 0; X < Width; X++)
            {
                int Count = 0;
                int Total = 0;
                for (int DY = -2; DY <= 2; DY++)
                {
                    for (int DX = -2; DX <= 2; DX++)
                    {
                        int SX = X + DX;
                        int SY = Y + DY;
                        if (SX >= 0 && SX < Width && SY >= 0 && SY < Height)
                        {
                            Total++;
                            Count += Taken[SY * Width + SX] ? 1 : 0;
                        }
                    }
                }

                Mask[Y * Width + X] = (byte)Math.Clamp((Count / (double)Total - 0.25) * 2 * 255, 0, 255);
            }
        }

        return Mask;
    }
}

internal sealed unsafe class MaskFile : IDisposable
{
    private const int Header = 32;
    private readonly MemoryMappedFile Mapped;
    private readonly MemoryMappedViewAccessor View;
    private byte* Pointer;

    public MaskFile(string FilePath)
    {
        Mapped = MemoryMappedFile.CreateFromFile(FilePath, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        View = Mapped.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        View.SafeMemoryMappedViewHandle.AcquirePointer(ref Pointer);
        Pointer += View.PointerOffset;
        Width = ((int*)Pointer)[0];
        Height = ((int*)Pointer)[1];
        Count = ((int*)Pointer)[2];
        Rate = ((double*)Pointer)[2];
        Start = ((double*)Pointer)[3];
    }

    public int Width { get; }
    public int Height { get; }
    public int Count { get; }
    public double Rate { get; }
    public double Start { get; }

    public int IndexAt(double SourceTime) => Math.Clamp((int)Math.Round((SourceTime - Start) * Rate), 0, Count - 1);

    public ReadOnlySpan<byte> Frame(int Index) => new(Pointer + Header + (long)Index * Width * Height, Width * Height);

    public static void Write(string FilePath, int Width, int Height, double Rate, double Start, IReadOnlyList<byte[]> Frames)
    {
        using FileStream Output = File.Create(FilePath);
        using BinaryWriter Writer = new(Output);
        Writer.Write(Width);
        Writer.Write(Height);
        Writer.Write(Frames.Count);
        Writer.Write(0);
        Writer.Write(Rate);
        Writer.Write(Start);
        foreach (byte[] Frame in Frames)
        {
            Writer.Write(Frame);
        }
    }

    public void Dispose()
    {
        View.SafeMemoryMappedViewHandle.ReleasePointer();
        View.Dispose();
        Mapped.Dispose();
    }
}

internal static class MaskStore
{
    public static readonly IMaskModel BuiltIn = new SimilarColour();
    private static readonly ConcurrentDictionary<string, string> Keys = new();
    private static readonly ConcurrentDictionary<string, MaskFile?> Open = new();

    public static string Folder => Path.Combine(Config.DataFolder, "Masks");

    public static IReadOnlyList<IMaskModel> Models => [BuiltIn, .. PluginService.MaskModels];

    public static string KeyOf(TimelineClip Clip, ClipMask Mask)
    {
        string Inputs = $"{Clip.FilePath}|{Mask.Model}|{Mask.HintX:0.0000}|{Mask.HintY:0.0000}|{Mask.HintTime:0.000}|{Mask.Tolerance:0.000}";
        return Keys.GetOrAdd(Inputs, Text => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Text)))[..32]);
    }

    public static MaskFile? Find(TimelineClip Clip, ClipMask Mask) => Find(KeyOf(Clip, Mask));

    public static MaskFile? Find(string Key)
    {
        if (Open.TryGetValue(Key, out MaskFile? Known))
        {
            return Known;
        }

        string FilePath = Path.Combine(Folder, $"{Key}.mask");
        if (!File.Exists(FilePath))
        {
            return null;
        }

        try
        {
            return Open[Key] = new MaskFile(FilePath);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task AnalyseAsync(TimelineClip Clip, ClipMask Mask, IProgress<double> Progress, CancellationToken Cancellation)
    {
        if (FfmpegExportService.FindFfmpeg() is not { } Ffmpeg || Clip.Asset is not { } Asset)
        {
            throw new InvalidOperationException("This clip has no picture to look at");
        }

        IMaskModel Model = Models.FirstOrDefault(Item => Item.Id == Mask.Model) ?? throw new InvalidOperationException("The model for this mask isn't installed");
        bool Still = Clip.Kind == MediaKind.Image;
        double From = Still ? 0 : Math.Min(Clip.InPoint, Clip.OutPoint);
        double Length = Still ? 0 : Math.Abs(Clip.OutPoint - Clip.InPoint);
        double Rate = Math.Clamp(Asset.FramesPerSecond > 0 ? Asset.FramesPerSecond : 30, 1, 30);
        int SourceWidth = Asset.Width > 0 ? Asset.Width : 640;
        int SourceHeight = Asset.Height > 0 ? Asset.Height : 360;
        int Width = Math.Max(16, Math.Min(384, SourceWidth) / 2 * 2);
        int Height = Math.Max(16, (int)Math.Round(Width * SourceHeight / (double)SourceWidth / 2) * 2);
        int Expected = Still ? 1 : Math.Clamp((int)Math.Ceiling(Length * Rate), 1, Config.MaskFrameLimit);
        Directory.CreateDirectory(Folder);
        string Raw = Path.Combine(Folder, $"{Guid.NewGuid():N}.raw");
        try
        {
            List<string> Arguments = ["-v", "error", "-y"];
            if (!Still)
            {
                Arguments.AddRange(["-ss", From.ToString("0.###", CultureInfo.InvariantCulture), "-t", Length.ToString("0.###", CultureInfo.InvariantCulture)]);
            }

            Arguments.AddRange(["-i", Clip.FilePath, "-an", "-vf", $"fps={Rate.ToString(CultureInfo.InvariantCulture)},scale={Width}:{Height}", "-frames:v", $"{Expected}", "-f", "rawvideo", "-pix_fmt", "bgra", Raw]);
            await MediaImportService.RunAsync(Ffmpeg, Arguments);
            int Size = Width * Height * 4;
            int Count = File.Exists(Raw) ? (int)Math.Min(Expected, new FileInfo(Raw).Length / Size) : 0;
            if (Count == 0)
            {
                throw new InvalidOperationException("Couldn't read any frames from this clip");
            }

            byte[]?[] Frames = new byte[Count][];
            int Seed = Math.Clamp((int)Math.Round((Mask.HintTime - From) * Rate), 0, Count - 1);
            using (FileStream Reading = File.OpenRead(Raw))
            {
                byte[] Picture = new byte[Size];
                async Task Segment(int Index, byte[]? Previous)
                {
                    Reading.Position = (long)Index * Size;
                    await Reading.ReadExactlyAsync(Picture, Cancellation);
                    byte[] Coverage = await Model.SegmentAsync(new MaskRequest([.. Picture], Width, Height, Mask.HintX, Mask.HintY, Mask.Tolerance, Previous), Cancellation);
                    Frames[Index] = Coverage.Length == Width * Height ? Coverage : throw new InvalidOperationException($"{Model.DisplayName} gave back a mask of the wrong size");
                    Progress.Report(Frames.Count(Frame => Frame is not null) / (double)Count);
                }

                for (int Index = Seed; Index < Count; Index++)
                {
                    await Segment(Index, Index == Seed ? null : Frames[Index - 1]);
                }

                for (int Index = Seed - 1; Index >= 0; Index--)
                {
                    await Segment(Index, Frames[Index + 1]);
                }
            }

            string Key = KeyOf(Clip, Mask);
            if (Open.TryRemove(Key, out MaskFile? Old))
            {
                Old?.Dispose();
            }

            string Target = Path.Combine(Folder, $"{Key}.mask");
            MaskFile.Write($"{Target}.part", Width, Height, Rate, From, Frames!);
            File.Move($"{Target}.part", Target, true);
        }
        finally
        {
            File.Delete(Raw);
        }
    }
}
