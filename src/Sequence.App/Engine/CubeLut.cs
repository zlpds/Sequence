using System.Globalization;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sequence.App.Models;

namespace Sequence.App.Engine;

internal sealed record CubeLut(int Size, float[] Values)
{
    public static CubeLut? Load(string FilePath)
    {
        try
        {
            int Size = 0;
            List<float> Values = [];
            foreach (string Raw in File.ReadLines(FilePath))
            {
                string Line = Raw.Trim();
                if (Line.Length == 0 || Line[0] == '#')
                {
                    continue;
                }

                if (Line.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
                {
                    Size = int.Parse(Line[11..].Trim(), CultureInfo.InvariantCulture);
                    continue;
                }

                if (!char.IsDigit(Line[0]) && Line[0] is not '-' and not '.')
                {
                    continue;
                }

                string[] Parts = Line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (Parts.Length >= 3)
                {
                    Values.Add(float.Parse(Parts[0], CultureInfo.InvariantCulture));
                    Values.Add(float.Parse(Parts[1], CultureInfo.InvariantCulture));
                    Values.Add(float.Parse(Parts[2], CultureInfo.InvariantCulture));
                }
            }

            return Size is >= 2 and <= 256 && Values.Count == Size * Size * Size * 3 ? new CubeLut(Size, [.. Values]) : null;
        }
        catch (Exception Error) when (Error is IOException or FormatException or UnauthorizedAccessException or OverflowException)
        {
            return null;
        }
    }

    public static CubeLut Bake(IEnumerable<ClipEffect> Effects, int Size = 33)
    {
        const int Block = 4;
        int Width = Size * Size * Block;
        int Height = Size * Block;
        byte[] Pixels = new byte[Width * Height * 4];
        for (int Row = 0; Row < Height; Row++)
        {
            for (int Column = 0; Column < Width; Column++)
            {
                int Cell = Column / Block;
                int Offset = (Row * Width + Column) * 4;
                Pixels[Offset] = Level(Row / Block, Size);
                Pixels[Offset + 1] = Level(Cell / Size, Size);
                Pixels[Offset + 2] = Level(Cell % Size, Size);
                Pixels[Offset + 3] = 255;
            }
        }

        string Lattice = Path.Combine(Path.GetTempPath(), $"SequenceLattice-{Guid.NewGuid():N}.png");
        try
        {
            using (FileStream Output = File.Create(Lattice))
            {
                PngBitmapEncoder Encoder = new();
                Encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, Pixels, Width * 4)));
                Encoder.Save(Output);
            }

            ProjectState Project = new() { CanvasWidth = Width, CanvasHeight = Height };
            MediaAsset Asset = new() { FilePath = Lattice, Kind = MediaKind.Image, Width = Width, Height = Height };
            TimelineClip Clip = new() { Asset = Asset, FilePath = Lattice, Kind = MediaKind.Image, OutPoint = 1, Fit = FitMode.Fit };
            foreach (ClipEffect Effect in Effects.Where(Effect => Effect.Enabled && Effect.Kind is "Color" or "Lut"))
            {
                Clip.Effects.Add(Effect.Copy());
            }

            Project.Tracks[0].Clips.Add(Clip);
            using OffscreenRenderer Renderer = new(Project, new Dictionary<TimelineClip, GpuFrame?>());
            byte[] Graded = Renderer.RenderOne(0);
            float[] Values = new float[Size * Size * Size * 3];
            for (int Blue = 0; Blue < Size; Blue++)
            {
                for (int Green = 0; Green < Size; Green++)
                {
                    for (int Red = 0; Red < Size; Red++)
                    {
                        int Offset = ((Blue * Block + 1) * Renderer.Width + (Green * Size + Red) * Block + 1) * 4;
                        int Index = ((Blue * Size + Green) * Size + Red) * 3;
                        Values[Index] = Graded[Offset + 2] / 255f;
                        Values[Index + 1] = Graded[Offset + 1] / 255f;
                        Values[Index + 2] = Graded[Offset] / 255f;
                    }
                }
            }

            return new CubeLut(Size, Values);
        }
        finally
        {
            File.Delete(Lattice);
        }
    }

    private static byte Level(int Index, int Size) => (byte)Math.Round(Index * 255.0 / (Size - 1));

    public void Save(string FilePath, string Title)
    {
        StringBuilder Text = new();
        Text.AppendLine($"TITLE \"{Title.Replace('"', '\'')}\"");
        Text.AppendLine($"LUT_3D_SIZE {Size}");
        for (int Index = 0; Index < Size * Size * Size; Index++)
        {
            Text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{Values[Index * 3]:0.000000} {Values[Index * 3 + 1]:0.000000} {Values[Index * 3 + 2]:0.000000}"));
        }

        File.WriteAllText(FilePath, Text.ToString());
    }
}
