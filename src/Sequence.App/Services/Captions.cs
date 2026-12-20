using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Sequence.App.Models;

namespace Sequence.App.Services;

public sealed record Cue(double Start, double End, string Text, IReadOnlyList<double>? Words = null);

public static partial class Captions
{
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".srt", ".vtt", ".ass", ".ssa" };

    public static List<Cue> Read(string FilePath)
    {
        string Text = File.ReadAllText(FilePath).Replace("\r\n", "\n").TrimStart('\uFEFF');
        return Path.GetExtension(FilePath).ToLowerInvariant() is ".ass" or ".ssa" ? ReadAss(Text) : ReadTimed(Text);
    }

    private static List<Cue> ReadTimed(string Text)
    {
        List<Cue> Cues = [];
        foreach (string Block in Text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string[] Lines = Block.Split('\n');
            int Timing = Array.FindIndex(Lines, Line => Line.Contains("-->", StringComparison.Ordinal));
            if (Timing < 0)
            {
                continue;
            }

            string[] Ends = Lines[Timing].Split("-->", StringSplitOptions.TrimEntries);
            if (Clock(Ends[0]) is not { } Start || Clock(Ends[1].Split(' ')[0]) is not { } End)
            {
                continue;
            }

            string Words = string.Join('\n', Lines[(Timing + 1)..]).Trim();
            Cues.Add(new Cue(Start, End, TagPattern().Replace(Words, "")));
        }

        return Cues;
    }

    private static List<Cue> ReadAss(string Text)
    {
        List<Cue> Cues = [];
        string[] Format = [];
        foreach (string Line in Text.Split('\n'))
        {
            if (Line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase) && Line.Contains("Start", StringComparison.Ordinal))
            {
                Format = Line[7..].Split(',', StringSplitOptions.TrimEntries);
                continue;
            }

            if (!Line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase) || Format.Length == 0)
            {
                continue;
            }

            string[] Parts = Line[9..].Split(',', Format.Length);
            int StartAt = Array.IndexOf(Format, "Start");
            int EndAt = Array.IndexOf(Format, "End");
            int TextAt = Array.IndexOf(Format, "Text");
            if (StartAt < 0 || EndAt < 0 || TextAt < 0 || Parts.Length <= TextAt || Clock(Parts[StartAt].Trim()) is not { } Start || Clock(Parts[EndAt].Trim()) is not { } End)
            {
                continue;
            }

            Cues.Add(new Cue(Start, End, AssTagPattern().Replace(Parts[TextAt], "").Replace("\\N", "\n").Replace("\\n", "\n").Trim()));
        }

        return Cues;
    }

    private static double? Clock(string Value)
    {
        string[] Parts = Value.Trim().Replace(',', '.').Split(':');
        if (Parts.Length is < 2 or > 3)
        {
            return null;
        }

        double Seconds = 0;
        foreach (string Part in Parts)
        {
            if (!double.TryParse(Part, NumberStyles.Float, CultureInfo.InvariantCulture, out double Number))
            {
                return null;
            }

            Seconds = Seconds * 60 + Number;
        }

        return Math.Round(Seconds, 3);
    }

    public static void Write(IReadOnlyList<Cue> Cues, string FilePath)
    {
        string Extension = Path.GetExtension(FilePath).ToLowerInvariant();
        StringBuilder Text = new();
        if (Extension == ".vtt")
        {
            Text.Append("WEBVTT\n\n");
            foreach (Cue Cue in Cues)
            {
                Text.Append($"{Stamp(Cue.Start, '.')} --> {Stamp(Cue.End, '.')}\n{Cue.Text}\n\n");
            }
        }
        else if (Extension is ".ass" or ".ssa")
        {
            Text.Append("[Script Info]\nScriptType: v4.00+\n\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, OutlineColour, BorderStyle, Outline, Alignment, MarginV\n");
            Text.Append("Style: Default,Segoe UI,48,&H00FFFFFF,&H00000000,1,2,2,40\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");
            foreach (Cue Cue in Cues)
            {
                Text.Append($"Dialogue: 0,{AssStamp(Cue.Start)},{AssStamp(Cue.End)},Default,,0,0,0,,{Cue.Text.Replace("\n", "\\N")}\n");
            }
        }
        else
        {
            for (int Index = 0; Index < Cues.Count; Index++)
            {
                Text.Append($"{Index + 1}\n{Stamp(Cues[Index].Start, ',')} --> {Stamp(Cues[Index].End, ',')}\n{Cues[Index].Text}\n\n");
            }
        }

        File.WriteAllText(FilePath, Text.ToString(), new UTF8Encoding(false));
    }

    private static string Stamp(double Seconds, char Separator)
    {
        long Total = (long)Math.Round(Seconds * 1000);
        return $"{Total / 3_600_000:00}:{Total / 60_000 % 60:00}:{Total / 1000 % 60:00}{Separator}{Total % 1000:000}";
    }

    private static string AssStamp(double Seconds)
    {
        long Total = (long)Math.Round(Seconds * 100);
        return $"{Total / 360_000}:{Total / 6000 % 60:00}:{Total / 100 % 60:00}.{Total % 100:00}";
    }

    public static List<Cue> From(ProjectState Project) => Project.Tracks
        .Where(Track => Track.IsCaptions && !Track.Mute)
        .SelectMany(Track => Track.Clips)
        .Where(Clip => Clip.Kind == MediaKind.Text)
        .OrderBy(Clip => Clip.Start)
        .Select(Clip => new Cue(Math.Round(Clip.Start, 3), Math.Round(Clip.End, 3), Clip.Text))
        .ToList();

    public static TimelineClip Clip(Cue Cue, bool Portrait) => new()
    {
        Kind = MediaKind.Text,
        Name = Cue.Text.ReplaceLineEndings(" "),
        Text = Cue.Text,
        Start = Cue.Start,
        OutPoint = Math.Max(Config.MinimumClipSeconds, Cue.End - Cue.Start),
        FontSize = 44,
        TextBold = false,
        Outline = false,
        TextBackground = true,
        TextBackgroundOpacity = 0.7,
        TextPadding = 12,
        PositionY = Portrait ? 0.74 : 0.88,
        WordTimes = Cue.Words?.Select(Time => Math.Max(0, Time - Cue.Start)).ToList() ?? []
    };

    public static ProjectState WithoutCaptions(ProjectState Project)
    {
        ProjectState Copy = ProjectService.Relink(ProjectService.Deserialize(ProjectService.Serialize(Project)));
        foreach (Track Track in Copy.Tracks.Where(Track => Track.IsCaptions))
        {
            Track.Mute = true;
        }

        return Copy;
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex AssTagPattern();
}
