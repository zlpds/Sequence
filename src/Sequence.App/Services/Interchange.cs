using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Sequence.App.Models;

namespace Sequence.App.Services;

public sealed record InterchangeResult(ProjectState Project, int Skipped);

public static partial class Interchange
{
    public const string OpenFilter = "Timelines from other editors|*.xml;*.fcpxml;*.edl;*.otio|Premiere Pro or Final Cut 7 XML|*.xml|Final Cut Pro XML|*.fcpxml|EDL|*.edl|OpenTimelineIO|*.otio";
    public const string SaveFilter = "Premiere Pro, Resolve or Final Cut 7 XML|*.xml|OpenTimelineIO|*.otio|EDL (first video track and two audio tracks)|*.edl";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private sealed class Builder(string Folder, string Name)
    {
        private readonly Dictionary<string, MediaAsset> Assets = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Track> Video = [];
        private readonly List<Track> Audio = [];

        public int Skipped { get; set; }

        public Track Lane(TrackKind Kind, int Index)
        {
            List<Track> Lanes = Kind == TrackKind.Video ? Video : Audio;
            while (Lanes.Count <= Index)
            {
                Lanes.Add(new Track { Name = $"{(Kind == TrackKind.Video ? 'V' : 'A')}{Lanes.Count + 1}", Kind = Kind });
            }

            return Lanes[Index];
        }

        public MediaAsset Asset(string Location, string Label, MediaKind? Kind, double Length)
        {
            string FilePath = Resolve(Location, Label, Folder);
            if (!Assets.TryGetValue(FilePath, out MediaAsset? Found))
            {
                Found = MediaImportService.CreateAssets([FilePath]).FirstOrDefault() ?? new MediaAsset { FilePath = FilePath, Name = Path.GetFileNameWithoutExtension(FilePath), Kind = Kind ?? MediaKind.Video };
                Found.Name = Label.Length > 0 ? Path.GetFileNameWithoutExtension(Label) : Found.Name;
                Found.HasAudio |= Kind == MediaKind.Audio;
                Assets[FilePath] = Found;
            }

            if (Length > 0 && Found.Kind != MediaKind.Image)
            {
                Found.Duration = Length;
            }

            return Found;
        }

        public TimelineClip Place(TrackKind Kind, int Lane, MediaAsset Source, double Start, double In, double Out, double Length)
        {
            Source.Duration = Math.Max(Source.Duration, Out);
            if (Kind == TrackKind.Audio && Source.Kind == MediaKind.Video)
            {
                Source.HasAudio = true;
            }

            TimelineClip Clip = new()
            {
                Kind = Kind == TrackKind.Audio ? MediaKind.Audio : Source.Kind == MediaKind.Audio ? MediaKind.Video : Source.Kind,
                Name = Source.Name,
                Asset = Source,
                AssetId = Source.Id,
                FilePath = Source.FilePath,
                InPoint = In,
                OutPoint = Math.Max(In + 0.001, Out)
            };
            if (Length > 0 && Math.Abs(Length - (Out - In)) > 0.002)
            {
                Clip.Speed = (Out - In) / Length;
            }

            Clip.Start = Math.Max(0, Start);
            this.Lane(Kind, Lane).Clips.Add(Clip);
            return Clip;
        }

        public InterchangeResult Finish(double FramesPerSecond, int Width, int Height)
        {
            if (Video.Count == 0)
            {
                Lane(TrackKind.Video, 0);
            }

            if (Audio.Count == 0)
            {
                Lane(TrackKind.Audio, 0);
            }

            ProjectState Project = new() { ProjectName = Name, OpenSequenceId = Guid.NewGuid() };
            if (FramesPerSecond > 0)
            {
                Project.FramesPerSecond = FramesPerSecond;
            }

            if (Width > 0 && Height > 0)
            {
                (Project.CanvasWidth, Project.CanvasHeight) = (Width, Height);
            }

            Project.Tracks = [.. Enumerable.Reverse(Video), .. Audio];
            Project.Assets = [.. Assets.Values];
            return new InterchangeResult(Project, Skipped);
        }
    }

    public static InterchangeResult Read(string FilePath, double FramesPerSecond)
    {
        string Text = File.ReadAllText(FilePath);
        string Folder = Path.GetDirectoryName(FilePath) ?? "";
        string Name = Path.GetFileNameWithoutExtension(FilePath);
        string Extension = Path.GetExtension(FilePath).ToLowerInvariant();
        if (Extension == ".edl")
        {
            return ReadEdl(Text, Folder, Name, FramesPerSecond);
        }

        if (Extension == ".otio" || Text.TrimStart().StartsWith('{'))
        {
            return ReadOtio(Text, Folder, Name);
        }

        XDocument Document = XDocument.Parse(Text);
        return Document.Root?.Name.LocalName switch
        {
            "xmeml" => ReadXmeml(Document.Root, Folder, Name),
            "fcpxml" => ReadFcpxml(Document.Root, Folder, Name),
            _ => throw new InvalidDataException("This XML isn't a Final Cut or Premiere timeline.")
        };
    }

    private static string Resolve(string Location, string Label, string Folder)
    {
        string Local = Location;
        if (Location.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            Local = Uri.UnescapeDataString(Regex.Replace(Location, "^file:(//(localhost)?)?", "", RegexOptions.IgnoreCase));
            if (Regex.IsMatch(Local, "^/[A-Za-z]:"))
            {
                Local = Local[1..];
            }

            Local = Local.Replace('/', Path.DirectorySeparatorChar);
        }

        if (Local.Length > 0 && !Path.IsPathRooted(Local))
        {
            Local = Path.GetFullPath(Path.Combine(Folder, Local));
        }

        if (Local.Length > 0 && File.Exists(Local))
        {
            return Local;
        }

        string Nearby = Path.Combine(Folder, Path.GetFileName(Local.Length > 0 ? Local : Label));
        return File.Exists(Nearby) ? Nearby : Local.Length > 0 ? Local : Nearby;
    }

    private static double Number(XElement? Element, double Fallback = 0) =>
        double.TryParse(Element?.Value, NumberStyles.Float, Invariant, out double Value) ? Value : Fallback;

    private static double RateOf(XElement? Rate, double Fallback)
    {
        double Base = Number(Rate?.Element("timebase"), Fallback);
        return string.Equals(Rate?.Element("ntsc")?.Value, "TRUE", StringComparison.OrdinalIgnoreCase) ? Base * 1000 / 1001 : Base;
    }

    private static InterchangeResult ReadXmeml(XElement Root, string Folder, string Name)
    {
        XElement Sequence = Root.Descendants("sequence").FirstOrDefault(Item => Item.Element("media") is not null)
            ?? throw new InvalidDataException("There's no sequence in this XML.");
        double Rate = RateOf(Sequence.Element("rate"), 30);
        Builder Build = new(Folder, Sequence.Element("name")?.Value ?? Name);
        Dictionary<string, XElement> Files = Root.Descendants("file").Where(File => File.Attribute("id") is not null && File.Element("pathurl") is not null)
            .GroupBy(File => File.Attribute("id")!.Value).ToDictionary(Group => Group.Key, Group => Group.First());
        Dictionary<string, TimelineClip> Made = [];
        Dictionary<string, Guid> Links = [];
        foreach ((TrackKind Kind, XElement? Media) in new[] { (TrackKind.Video, Sequence.Element("media")?.Element("video")), (TrackKind.Audio, Sequence.Element("media")?.Element("audio")) })
        {
            int Index = 0;
            foreach (XElement Lane in Media?.Elements("track") ?? [])
            {
                List<XElement> Items = [.. Lane.Elements()];
                for (int Position = 0; Position < Items.Count; Position++)
                {
                    XElement Item = Items[Position];
                    if (Item.Name.LocalName != "clipitem")
                    {
                        continue;
                    }

                    XElement? Reference = Item.Element("file");
                    string? Id = Reference?.Attribute("id")?.Value;
                    XElement? Described = Id is not null && Files.TryGetValue(Id, out XElement? Full) ? Full : Reference?.Element("pathurl") is not null ? Reference : null;
                    if (Described is null || string.Equals(Item.Element("enabled")?.Value, "FALSE", StringComparison.OrdinalIgnoreCase))
                    {
                        Build.Skipped++;
                        continue;
                    }

                    double ClipRate = RateOf(Item.Element("rate"), Rate);
                    double Start = Number(Item.Element("start"), -1);
                    double End = Number(Item.Element("end"), -1);
                    XElement? Before = Position > 0 && Items[Position - 1].Name.LocalName == "transitionitem" ? Items[Position - 1] : null;
                    XElement? After = Position + 1 < Items.Count && Items[Position + 1].Name.LocalName == "transitionitem" ? Items[Position + 1] : null;
                    Start = Start >= 0 ? Start : Before is not null ? (Number(Before.Element("start")) + Number(Before.Element("end"))) / 2 : 0;
                    End = End >= 0 ? End : After is not null ? (Number(After.Element("start")) + Number(After.Element("end"))) / 2 : Start;
                    double In = Number(Item.Element("in")) / ClipRate;
                    double Out = Number(Item.Element("out")) / ClipRate;
                    MediaAsset Source = Build.Asset(Described.Element("pathurl")!.Value, Described.Element("name")?.Value ?? Item.Element("name")?.Value ?? "",
                        Described.Element("media")?.Element("video") is null ? MediaKind.Audio : null, Number(Described.Element("duration")) / RateOf(Described.Element("rate"), ClipRate));
                    TimelineClip Clip = Build.Place(Kind, Index, Source, Start / Rate, In, Out, (End - Start) / Rate);
                    Clip.Name = Item.Element("name")?.Value ?? Clip.Name;
                    if (Before is not null && Kind == TrackKind.Video && Before.Descendants("name").Any(Effect => Effect.Value.Contains("Dissolve", StringComparison.OrdinalIgnoreCase)))
                    {
                        Clip.Transition = TransitionKind.Dissolve;
                        Clip.TransitionSeconds = (Number(Before.Element("end")) - Number(Before.Element("start"))) / Rate;
                    }

                    string Own = Item.Attribute("id")?.Value ?? Guid.NewGuid().ToString();
                    Made[Own] = Clip;
                    List<string> Group = [.. Item.Elements("link").Select(Link => Link.Element("linkclipref")?.Value).OfType<string>()];
                    if (Group.Count > 1)
                    {
                        Guid Shared = Group.Select(Member => Links.GetValueOrDefault(Member)).FirstOrDefault(Value => Value != Guid.Empty);
                        Shared = Shared == Guid.Empty ? Guid.NewGuid() : Shared;
                        foreach (string Member in Group)
                        {
                            Links[Member] = Shared;
                        }
                    }
                }

                Index++;
            }
        }

        foreach ((string Id, TimelineClip Clip) in Made)
        {
            if (Links.TryGetValue(Id, out Guid Link) && Made.Count(Pair => Links.GetValueOrDefault(Pair.Key) == Link) > 1)
            {
                Clip.LinkId = Link;
            }
        }

        XElement? Format = Sequence.Element("media")?.Element("video")?.Element("format")?.Element("samplecharacteristics");
        return Build.Finish(Rate, (int)Number(Format?.Element("width")), (int)Number(Format?.Element("height")));
    }

    private static double Seconds(string? Value)
    {
        if (string.IsNullOrEmpty(Value))
        {
            return 0;
        }

        string Clean = Value.TrimEnd('s');
        int Slash = Clean.IndexOf('/');
        return Slash < 0 ? double.Parse(Clean, Invariant) : double.Parse(Clean[..Slash], Invariant) / double.Parse(Clean[(Slash + 1)..], Invariant);
    }

    private static InterchangeResult ReadFcpxml(XElement Root, string Folder, string Name)
    {
        Dictionary<string, XElement> Resources = Root.Element("resources")?.Elements().Where(Item => Item.Attribute("id") is not null).ToDictionary(Item => Item.Attribute("id")!.Value) ?? [];
        XElement Sequence = Root.Descendants("sequence").FirstOrDefault() ?? throw new InvalidDataException("There's no project in this Final Cut XML.");
        XElement? Format = Sequence.Attribute("format") is { } FormatId ? Resources.GetValueOrDefault(FormatId.Value) : null;
        double Rate = Format?.Attribute("frameDuration") is { } Frame ? 1 / Seconds(Frame.Value) : 30;
        Builder Build = new(Folder, Sequence.Parent?.Attribute("name")?.Value ?? Name);
        if (Sequence.Element("spine") is { } Spine)
        {
            Walk(Build, Resources, Spine, 0, 0, 0);
        }

        return Build.Finish(Rate, (int)Number(Format?.Attribute("width") is { } Width ? new XElement("w", Width.Value) : null), (int)Number(Format?.Attribute("height") is { } Height ? new XElement("h", Height.Value) : null));
    }

    private static void Walk(Builder Build, Dictionary<string, XElement> Resources, XElement Container, double TimelineOrigin, double SourceOrigin, int Lane)
    {
        TimelineClip? Last = null;
        foreach (XElement Item in Container.Elements())
        {
            double Offset = Seconds(Item.Attribute("offset")?.Value);
            double Duration = Seconds(Item.Attribute("duration")?.Value);
            double Start = Seconds(Item.Attribute("start")?.Value);
            double At = TimelineOrigin + Offset - SourceOrigin;
            int Here = Item.Attribute("lane") is { } Value ? int.Parse(Value.Value, Invariant) : Lane;
            switch (Item.Name.LocalName)
            {
                case "asset-clip" or "clip" or "video" or "audio":
                {
                    XElement Media = Item.Name.LocalName == "clip" ? Item.Elements().FirstOrDefault(Child => Child.Name.LocalName is "video" or "audio" or "asset-clip") ?? Item : Item;
                    if (Media.Attribute("ref") is not { } Ref || !Resources.TryGetValue(Ref.Value, out XElement? Asset) || Asset.Name.LocalName != "asset")
                    {
                        Build.Skipped++;
                        break;
                    }

                    string Location = Asset.Element("media-rep")?.Attribute("src")?.Value ?? Asset.Attribute("src")?.Value ?? "";
                    bool HasVideo = Asset.Attribute("hasVideo")?.Value == "1";
                    bool HasAudio = Asset.Attribute("hasAudio")?.Value == "1";
                    MediaAsset Source = Build.Asset(Location, Asset.Attribute("name")?.Value ?? "", HasVideo ? null : MediaKind.Audio, Seconds(Asset.Attribute("duration")?.Value));
                    double In = Start - Seconds(Asset.Attribute("start")?.Value);
                    TimelineClip? Picture = null;
                    if (HasVideo && Here >= 0)
                    {
                        Picture = Build.Place(TrackKind.Video, Here, Source, At, In, In + Duration, 0);
                        Picture.Name = Item.Attribute("name")?.Value ?? Picture.Name;
                        if (Container.Elements().TakeWhile(Other => Other != Item).LastOrDefault()?.Name.LocalName == "transition" && Last is not null)
                        {
                            Picture.Transition = TransitionKind.Dissolve;
                            Picture.TransitionSeconds = Seconds(Container.Elements().TakeWhile(Other => Other != Item).Last().Attribute("duration")?.Value);
                        }
                    }

                    if (HasAudio)
                    {
                        TimelineClip Sound = Build.Place(TrackKind.Audio, Math.Abs(Math.Min(Here, 0)) + (Here > 0 ? Here : 0), Source, At, In, In + Duration, 0);
                        if (Picture is not null)
                        {
                            Picture.LinkId = Sound.LinkId = Guid.NewGuid();
                        }
                    }

                    Last = Picture;
                    Walk(Build, Resources, Item, At, Start, Here);
                    break;
                }
                case "gap":
                    Walk(Build, Resources, Item, At, Start, Here);
                    break;
                case "spine":
                    Walk(Build, Resources, Item, At, 0, Here);
                    break;
                case "transition":
                    break;
                case "title" or "ref-clip" or "sync-clip" or "mc-clip" or "audition":
                    Build.Skipped++;
                    break;
            }
        }
    }

    private static InterchangeResult ReadEdl(string Text, string Folder, string Name, double Rate)
    {
        Rate = Rate > 0 ? Rate : 30;
        Builder Build = new(Folder, Name);
        Regex Event = new(@"^(\d+)\s+(\S+)\s+(\S+)\s+(C|D|W\d*|K\S*)\s+(\d+\s+)?(\d{2}[:;]\d{2}[:;]\d{2}[:;]\d{2})\s+(\d{2}[:;]\d{2}[:;]\d{2}[:;]\d{2})\s+(\d{2}[:;]\d{2}[:;]\d{2}[:;]\d{2})\s+(\d{2}[:;]\d{2}[:;]\d{2}[:;]\d{2})");
        List<(string Number, string Track, string Kind, double Length, double SourceIn, double SourceOut, double RecordIn, double RecordOut, string Clip, string File)> Events = [];
        foreach (string Raw in Text.Split('\n'))
        {
            string Line = Raw.Trim();
            if (Event.Match(Line) is { Success: true } Found)
            {
                Events.Add((Found.Groups[1].Value, Found.Groups[3].Value.ToUpperInvariant(), Found.Groups[4].Value.ToUpperInvariant(),
                    Found.Groups[5].Success ? double.Parse(Found.Groups[5].Value, Invariant) / Rate : 0,
                    Clock(Found.Groups[6].Value, Rate), Clock(Found.Groups[7].Value, Rate), Clock(Found.Groups[8].Value, Rate), Clock(Found.Groups[9].Value, Rate), "", ""));
            }
            else if (Events.Count > 0 && Line.StartsWith("* FROM CLIP NAME:", StringComparison.OrdinalIgnoreCase))
            {
                Events[^1] = Events[^1] with { Clip = Line[17..].Trim() };
            }
            else if (Events.Count > 0 && Line.StartsWith("* SOURCE FILE:", StringComparison.OrdinalIgnoreCase))
            {
                Events[^1] = Events[^1] with { File = Line[14..].Trim() };
            }
        }

        if (Events.Count == 0)
        {
            throw new InvalidDataException("There are no events in this EDL.");
        }

        double Origin = Math.Floor(Events.Min(Item => Item.RecordIn) / 3600) * 3600;
        foreach (var Item in Events)
        {
            if (Item.RecordOut - Item.RecordIn < 0.001 || Item.Clip.Length == 0 && Item.File.Length == 0)
            {
                Build.Skipped += Item.RecordOut - Item.RecordIn < 0.001 ? 0 : 1;
                continue;
            }

            MediaAsset Source = Build.Asset(Item.File, Item.Clip, null, 0);
            bool Picture = Item.Track.StartsWith('V') || Item.Track == "B" || Item.Track.Contains("/V");
            IEnumerable<int> Channels = Item.Track switch
            {
                "AA" or "AA/V" => [0, 1],
                "B" or "A" or "A1" => [0],
                _ when Item.Track.StartsWith('A') && int.TryParse(Item.Track[1..].Split('/')[0], out int Channel) => [Channel - 1],
                _ => []
            };
            TimelineClip? Shown = Picture ? Build.Place(TrackKind.Video, 0, Source, Item.RecordIn - Origin, Item.SourceIn, Item.SourceOut, Item.RecordOut - Item.RecordIn) : null;
            if (Shown is not null && Item.Kind == "D")
            {
                Shown.Transition = TransitionKind.Dissolve;
                Shown.TransitionSeconds = Item.Length;
            }

            foreach (int Channel in Channels)
            {
                TimelineClip Sound = Build.Place(TrackKind.Audio, Channel, Source, Item.RecordIn - Origin, Item.SourceIn, Item.SourceOut, Item.RecordOut - Item.RecordIn);
                if (Shown is not null)
                {
                    Shown.LinkId = Shown.LinkId == Guid.Empty ? Guid.NewGuid() : Shown.LinkId;
                    Sound.LinkId = Shown.LinkId;
                }
            }
        }

        return Build.Finish(Rate, 0, 0);
    }

    private static double Clock(string Value, double Rate)
    {
        string[] Parts = Value.Split(':', ';');
        double Base = Math.Round(Rate);
        return (int.Parse(Parts[0], Invariant) * 3600 + int.Parse(Parts[1], Invariant) * 60 + int.Parse(Parts[2], Invariant)) * (Base / Rate) + int.Parse(Parts[3], Invariant) / Rate;
    }

    private static double Time(JsonNode? Node) => Node is null ? 0 : Node["value"]!.GetValue<double>() / Math.Max(1e-9, Node["rate"]!.GetValue<double>());

    private static InterchangeResult ReadOtio(string Text, string Folder, string Name)
    {
        JsonNode Root = JsonNode.Parse(Text) ?? throw new InvalidDataException("This OpenTimelineIO file is empty.");
        Builder Build = new(Folder, Root["name"]?.GetValue<string>() is { Length: > 0 } Title ? Title : Name);
        double Rate = 0;
        int Pictures = 0;
        int Sounds = 0;
        foreach (JsonNode? Lane in Root["tracks"]?["children"]?.AsArray() ?? [])
        {
            bool Audio = Lane?["kind"]?.GetValue<string>() == "Audio";
            int Index = Audio ? Sounds++ : Pictures++;
            double At = 0;
            TransitionKind Pending = TransitionKind.None;
            double PendingLength = 0;
            foreach (JsonNode? Item in Lane?["children"]?.AsArray() ?? [])
            {
                string Schema = Item?["OTIO_SCHEMA"]?.GetValue<string>() ?? "";
                JsonNode? Range = Item?["source_range"];
                double Length = Time(Range?["duration"]);
                if (Schema.StartsWith("Transition", StringComparison.Ordinal))
                {
                    Pending = TransitionKind.Dissolve;
                    PendingLength = Time(Item?["in_offset"]) + Time(Item?["out_offset"]);
                    continue;
                }

                if (Schema.StartsWith("Clip", StringComparison.Ordinal))
                {
                    JsonNode? Reference = Item?["media_references"]?[Item?["active_media_reference_key"]?.GetValue<string>() ?? "DEFAULT_MEDIA"] ?? Item?["media_reference"];
                    string Location = Reference?["target_url"]?.GetValue<string>() ?? "";
                    if (Location.Length == 0)
                    {
                        Build.Skipped++;
                    }
                    else
                    {
                        Rate = Rate > 0 ? Rate : Range?["duration"]?["rate"]?.GetValue<double>() ?? 0;
                        MediaAsset Source = Build.Asset(Location, Item?["name"]?.GetValue<string>() ?? "", Audio ? MediaKind.Audio : null, Time(Reference?["available_range"]?["duration"]));
                        double In = Time(Range?["start_time"]) - Time(Reference?["available_range"]?["start_time"]);
                        TimelineClip Clip = Build.Place(Audio ? TrackKind.Audio : TrackKind.Video, Index, Source, At, In, In + Length, 0);
                        Clip.Name = Item?["name"]?.GetValue<string>() is { Length: > 0 } Label ? Label : Clip.Name;
                        if (Pending != TransitionKind.None && !Audio)
                        {
                            Clip.Transition = Pending;
                            Clip.TransitionSeconds = PendingLength;
                        }
                    }
                }
                else if (!Schema.StartsWith("Gap", StringComparison.Ordinal))
                {
                    Build.Skipped++;
                }

                Pending = TransitionKind.None;
                At += Length;
            }
        }

        return Build.Finish(Rate, 0, 0);
    }

    public static int Write(ProjectState Project, string FilePath)
    {
        string Extension = Path.GetExtension(FilePath).ToLowerInvariant();
        (string Text, int Skipped) = Extension switch
        {
            ".edl" => WriteEdl(Project),
            ".otio" => WriteOtio(Project),
            _ => WriteXmeml(Project)
        };
        File.WriteAllText(FilePath, Text, new UTF8Encoding(false));
        return Skipped;
    }

    private static bool Portable(TimelineClip Clip) => Clip.Kind is MediaKind.Video or MediaKind.Audio or MediaKind.Image && Clip.FilePath.Length > 0 && !Clip.IsFrozen;

    private static string Url(string FilePath) => new Uri(Path.GetFullPath(FilePath)).AbsoluteUri;

    private static (string Text, int Skipped) WriteXmeml(ProjectState Project)
    {
        double Rate = Project.FramesPerSecond;
        int Timebase = (int)Math.Round(Rate);
        bool Ntsc = Math.Abs(Rate - Timebase) > 0.001;
        long Frames(double Seconds) => (long)Math.Round(Seconds * Rate);
        XElement RateElement() => new("rate", new XElement("timebase", Timebase), new XElement("ntsc", Ntsc ? "TRUE" : "FALSE"));
        Dictionary<string, string> FileIds = [];
        Dictionary<TimelineClip, string> ClipIds = [];
        int Skipped = 0;
        foreach (TimelineClip Clip in Project.Tracks.SelectMany(Track => Track.Clips))
        {
            if (Portable(Clip))
            {
                ClipIds[Clip] = $"clipitem-{ClipIds.Count + 1}";
            }
            else
            {
                Skipped++;
            }
        }

        XElement Lane(Track Track) => new("track", Track.Clips.Where(ClipIds.ContainsKey).OrderBy(Clip => Clip.Start).Select(Clip =>
        {
            bool Known = FileIds.TryGetValue(Clip.FilePath, out string? FileId);
            FileId ??= FileIds[Clip.FilePath] = $"file-{FileIds.Count + 1}";
            double Length = Math.Max(Clip.Asset?.Duration ?? 0, Clip.OutPoint);
            XElement File = Known ? new XElement("file", new XAttribute("id", FileId)) : new XElement("file", new XAttribute("id", FileId),
                new XElement("name", Path.GetFileName(Clip.FilePath)),
                new XElement("pathurl", Url(Clip.FilePath)),
                RateElement(),
                new XElement("duration", Frames(Length)),
                new XElement("media",
                    Clip.Asset?.Kind == MediaKind.Audio ? null : new XElement("video", new XElement("samplecharacteristics", new XElement("width", Clip.Asset?.Width ?? Project.CanvasWidth), new XElement("height", Clip.Asset?.Height ?? Project.CanvasHeight))),
                    Clip.Asset is { HasAudio: false } ? null : new XElement("audio", new XElement("channelcount", 2))));
            double Out = Clip.InPoint + Clip.Duration * (Clip.Kind == MediaKind.Image ? 0 : 1);
            return new XElement("clipitem", new XAttribute("id", ClipIds[Clip]),
                new XElement("name", Clip.Name),
                new XElement("enabled", "TRUE"),
                new XElement("duration", Frames(Length)),
                RateElement(),
                new XElement("start", Frames(Clip.Start)),
                new XElement("end", Frames(Clip.End)),
                new XElement("in", Frames(Clip.Kind == MediaKind.Image ? 0 : Clip.InPoint)),
                new XElement("out", Frames(Clip.Kind == MediaKind.Image ? Clip.Duration : Out)),
                File,
                new XElement("sourcetrack", new XElement("mediatype", Track.Kind == TrackKind.Audio ? "audio" : "video"), new XElement("trackindex", 1)),
                Clip.IsLinked ? Project.Tracks.SelectMany(Other => Other.Clips).Where(Other => Other.LinkId == Clip.LinkId && ClipIds.ContainsKey(Other)).Select(Other => new XElement("link", new XElement("linkclipref", ClipIds[Other]))) : null);
        }).SelectMany(Item => Dissolve(Track, Item)));

        IEnumerable<XElement> Dissolve(Track Track, XElement Item)
        {
            TimelineClip Clip = ClipIds.First(Pair => Pair.Value == Item.Attribute("id")!.Value).Key;
            if (Track.Kind == TrackKind.Video && Clip.Transition == TransitionKind.Dissolve && Track.Clips.Any(Other => Math.Abs(Other.End - Clip.Start) < 0.001))
            {
                yield return new XElement("transitionitem",
                    new XElement("start", Frames(Clip.Start)),
                    new XElement("end", Frames(Clip.Start + Clip.TransitionSeconds)),
                    new XElement("alignment", "start"),
                    RateElement(),
                    new XElement("effect", new XElement("name", "Cross Dissolve"), new XElement("effectid", "Cross Dissolve"), new XElement("effectcategory", "Dissolve"), new XElement("effecttype", "transition"), new XElement("mediatype", "video")));
            }

            yield return Item;
        }

        XElement Sequence = new("sequence", new XAttribute("id", "sequence-1"),
            new XElement("name", Project.OpenSequenceName),
            new XElement("duration", Frames(Project.Duration)),
            RateElement(),
            new XElement("timecode", RateElement(), new XElement("string", "00:00:00:00"), new XElement("frame", 0), new XElement("displayformat", "NDF")),
            new XElement("media",
                new XElement("video",
                    new XElement("format", new XElement("samplecharacteristics", RateElement(), new XElement("width", Project.CanvasWidth), new XElement("height", Project.CanvasHeight), new XElement("pixelaspectratio", "square"))),
                    Project.Tracks.Where(Track => Track.Kind == TrackKind.Video).Reverse().Select(Lane)),
                new XElement("audio", Project.Tracks.Where(Track => Track.Kind == TrackKind.Audio).Select(Lane))));
        XDocument Document = new(new XDeclaration("1.0", "UTF-8", null), new XDocumentType("xmeml", null, null, null), new XElement("xmeml", new XAttribute("version", "4"), Sequence));
        return (Document.Declaration + Environment.NewLine + Document, Skipped);
    }

    private static string Clock(double Seconds, double Rate)
    {
        long Total = (long)Math.Round(Seconds * Rate);
        int Base = (int)Math.Round(Rate);
        return $"{Total / Base / 3600:00}:{Total / Base / 60 % 60:00}:{Total / Base % 60:00}:{Total % Base:00}";
    }

    private static (string Text, int Skipped) WriteEdl(ProjectState Project)
    {
        double Rate = Project.FramesPerSecond;
        StringBuilder Text = new();
        Text.Append("TITLE: ").AppendLine(Project.OpenSequenceName).AppendLine("FCM: NON-DROP FRAME").AppendLine();
        List<Track> Video = [.. Project.Tracks.Where(Track => Track.Kind == TrackKind.Video)];
        List<Track> Audio = [.. Project.Tracks.Where(Track => Track.Kind == TrackKind.Audio).Take(2)];
        List<(Track Track, string Channel)> Lanes = [.. Video.TakeLast(1).Select(Track => (Track, "V")), .. Audio.Select((Track, Index) => (Track, Index == 0 ? "A" : "A2"))];
        int Number = 1;
        int Skipped = Project.Tracks.Except(Lanes.Select(Lane => Lane.Track)).Sum(Track => Track.Clips.Count);
        const double Hour = 3600;
        foreach ((Track Track, string Channel) in Lanes)
        {
            TimelineClip? Previous = null;
            foreach (TimelineClip Clip in Track.Clips.OrderBy(Clip => Clip.Start))
            {
                if (!Portable(Clip))
                {
                    Skipped++;
                    continue;
                }

                double SourceIn = Clip.Kind == MediaKind.Image ? 0 : Clip.InPoint;
                double SourceOut = SourceIn + Clip.Duration;
                bool Dissolve = Channel == "V" && Clip.Transition == TransitionKind.Dissolve && Previous is not null && Math.Abs(Previous.End - Clip.Start) < 0.001;
                if (Dissolve)
                {
                    double PreviousOut = (Previous!.Kind == MediaKind.Image ? 0 : Previous.InPoint) + Previous.Duration;
                    Text.AppendLine($"{Number:000}  AX       {Channel,-5} C        {Clock(PreviousOut, Rate)} {Clock(PreviousOut, Rate)} {Clock(Hour + Clip.Start, Rate)} {Clock(Hour + Clip.Start, Rate)}");
                }

                string Kind = Dissolve ? $"D    {(int)Math.Round(Clip.TransitionSeconds * Rate):000}" : "C       ";
                Text.AppendLine($"{Number:000}  AX       {Channel,-5} {Kind} {Clock(SourceIn, Rate)} {Clock(SourceOut, Rate)} {Clock(Hour + Clip.Start, Rate)} {Clock(Hour + Clip.End, Rate)}");
                Text.Append("* FROM CLIP NAME: ").AppendLine(Clip.Name);
                Text.Append("* SOURCE FILE: ").AppendLine(Clip.FilePath).AppendLine();
                Number++;
                Previous = Clip;
            }
        }

        return (Text.ToString(), Skipped);
    }

    private static (string Text, int Skipped) WriteOtio(ProjectState Project)
    {
        double Rate = Project.FramesPerSecond;
        JsonObject Moment(double Seconds) => new() { ["OTIO_SCHEMA"] = "RationalTime.1", ["rate"] = Rate, ["value"] = Math.Round(Seconds * Rate) };
        JsonObject Range(double From, double Length) => new() { ["OTIO_SCHEMA"] = "TimeRange.1", ["start_time"] = Moment(From), ["duration"] = Moment(Length) };
        int Skipped = 0;
        JsonArray Lanes = [];
        foreach (Track Track in Project.Tracks.Where(Track => Track.Kind == TrackKind.Video).Reverse().Concat(Project.Tracks.Where(Track => Track.Kind == TrackKind.Audio)))
        {
            JsonArray Items = [];
            double At = 0;
            foreach (TimelineClip Clip in Track.Clips.OrderBy(Clip => Clip.Start))
            {
                if (!Portable(Clip))
                {
                    Skipped++;
                    continue;
                }

                if (Clip.Start - At > 0.0005)
                {
                    Items.Add(new JsonObject { ["OTIO_SCHEMA"] = "Gap.1", ["name"] = "", ["source_range"] = Range(0, Clip.Start - At) });
                }

                if (Track.Kind == TrackKind.Video && Clip.Transition == TransitionKind.Dissolve && Math.Abs(Clip.Start - At) < 0.0005 && Items.Count > 0)
                {
                    Items.Add(new JsonObject { ["OTIO_SCHEMA"] = "Transition.1", ["name"] = "Dissolve", ["transition_type"] = "SMPTE_Dissolve", ["in_offset"] = Moment(0), ["out_offset"] = Moment(Clip.TransitionSeconds) });
                }

                Items.Add(new JsonObject
                {
                    ["OTIO_SCHEMA"] = "Clip.1",
                    ["name"] = Clip.Name,
                    ["source_range"] = Range(Clip.Kind == MediaKind.Image ? 0 : Clip.InPoint, Clip.Duration),
                    ["media_reference"] = new JsonObject
                    {
                        ["OTIO_SCHEMA"] = "ExternalReference.1",
                        ["target_url"] = Url(Clip.FilePath),
                        ["available_range"] = Clip.Asset is { Kind: not MediaKind.Image } Asset ? Range(0, Asset.Duration) : null
                    }
                });
                At = Clip.End;
            }

            Lanes.Add(new JsonObject { ["OTIO_SCHEMA"] = "Track.1", ["name"] = Track.Name, ["kind"] = Track.Kind == TrackKind.Audio ? "Audio" : "Video", ["children"] = Items });
        }

        JsonObject Timeline = new()
        {
            ["OTIO_SCHEMA"] = "Timeline.1",
            ["name"] = Project.OpenSequenceName,
            ["global_start_time"] = null,
            ["tracks"] = new JsonObject { ["OTIO_SCHEMA"] = "Stack.1", ["name"] = "tracks", ["children"] = Lanes }
        };
        return (Timeline.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Skipped);
    }
}
