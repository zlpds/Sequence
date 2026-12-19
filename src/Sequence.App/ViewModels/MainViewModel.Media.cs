using System.ComponentModel;
using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.ViewModels;

public sealed record BinEntry(string Path, string Name, int Count);

public sealed partial class MainViewModel
{
    private string CurrentBinValue = "";
    private string MediaSortValue = "";
    private bool MediaDescendingValue;
    private bool MediaAsListValue;

    public string CurrentBin
    {
        get => CurrentBinValue;
        set
        {
            if (SetField(ref CurrentBinValue, value))
            {
                RefreshBins();
            }
        }
    }

    public bool InBin => CurrentBin.Length > 0;

    public string BinTrail => string.Join("  ›  ", CurrentBin.Split('/'));

    public IReadOnlyList<BinEntry> ChildBins => SearchText.Length > 0 ? [] : Project.Bins
        .Where(Path => ParentOf(Path) == CurrentBin)
        .OrderBy(Path => Path, StringComparer.CurrentCultureIgnoreCase)
        .Select(Path => new BinEntry(Path, Path[(Path.LastIndexOf('/') + 1)..], Project.Assets.Count(Asset => Asset.Bin == Path || Asset.Bin.StartsWith(Path + "/", StringComparison.Ordinal))))
        .ToList();

    public bool MediaAsList
    {
        get => MediaAsListValue;
        set => SetField(ref MediaAsListValue, value);
    }

    public string MediaSort => MediaSortValue;

    public bool MediaDescending => MediaDescendingValue;

    public static string ParentOf(string Path) => Path.LastIndexOf('/') is var Cut and >= 0 ? Path[..Cut] : "";

    private bool Shows(MediaAsset Asset)
    {
        bool Kind = AssetFilter switch
        {
            "All" => true,
            "Favorites" => Asset.Favorite,
            _ => Asset.Kind.ToString() == AssetFilter
        };
        if (!Kind)
        {
            return false;
        }

        return SearchText.Length == 0
            ? Asset.Bin == CurrentBin
            : Asset.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase) || Asset.Notes.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
                || Asset.Bin.Contains(SearchText, StringComparison.OrdinalIgnoreCase) || Asset.Label.Equals(SearchText, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshBins()
    {
        AssetView.Refresh();
        NotifyBins();
    }

    private void NotifyBins()
    {
        OnPropertyChanged(nameof(InBin));
        OnPropertyChanged(nameof(BinTrail));
        OnPropertyChanged(nameof(ChildBins));
    }

    public void SortMedia(string Column)
    {
        MediaDescendingValue = MediaSortValue == Column && !MediaDescendingValue;
        MediaSortValue = Column;
        ApplyMediaSort();
    }

    private void ApplyMediaSort()
    {
        AssetView.SortDescriptions.Clear();
        if (MediaSortValue.Length > 0)
        {
            AssetView.SortDescriptions.Add(new SortDescription(MediaSortValue, MediaDescendingValue ? ListSortDirection.Descending : ListSortDirection.Ascending));
        }

        OnPropertyChanged(nameof(MediaSort));
        OnPropertyChanged(nameof(MediaDescending));
    }

    private void EnsureBin(string Path)
    {
        for (string Step = Path; Step.Length > 0; Step = ParentOf(Step))
        {
            if (!Project.Bins.Contains(Step))
            {
                Project.Bins.Add(Step);
            }
        }
    }

    public void NewBin(string Name)
    {
        string Clean = Name.Replace('/', '-').Trim();
        string Path = InBin ? $"{CurrentBin}/{Clean}" : Clean;
        if (Clean.Length == 0 || Project.Bins.Contains(Path))
        {
            Status = Clean.Length == 0 ? "A bin needs a name" : $"There's already a bin called {Clean} here";
            return;
        }

        Checkpoint(() => Project.Bins.Add(Path));
        RefreshBins();
        Status = $"Made the bin {Clean}. Drag media onto it to file it there.";
    }

    public void MoveToBin(IReadOnlyCollection<MediaAsset> Assets, string Path)
    {
        if (Assets.Count == 0)
        {
            return;
        }

        Checkpoint(() =>
        {
            EnsureBin(Path);
            foreach (MediaAsset Asset in Assets)
            {
                Asset.Bin = Path;
            }
        });
        RefreshBins();
        Status = $"Moved {Plural(Assets.Count, "item")} to {(Path.Length == 0 ? "the top of the media pool" : Path[(Path.LastIndexOf('/') + 1)..])}";
    }

    public void RenameBin(string Path, string Name)
    {
        string Clean = Name.Replace('/', '-').Trim();
        string Parent = ParentOf(Path);
        string Renamed = Parent.Length == 0 ? Clean : $"{Parent}/{Clean}";
        if (Clean.Length == 0 || Renamed == Path || Project.Bins.Contains(Renamed))
        {
            return;
        }

        Checkpoint(() =>
        {
            Project.Bins = Project.Bins.Select(Bin => Moved(Bin, Path, Renamed)).ToList();
            foreach (MediaAsset Asset in Project.Assets)
            {
                Asset.Bin = Moved(Asset.Bin, Path, Renamed);
            }
        });
        CurrentBinValue = Moved(CurrentBin, Path, Renamed);
        RefreshBins();
    }

    public void DeleteBin(string Path)
    {
        string Parent = ParentOf(Path);
        Checkpoint(() =>
        {
            Project.Bins = Project.Bins.Where(Bin => Bin != Path).Select(Bin => Moved(Bin, Path, Parent)).Where(Bin => Bin.Length > 0).Distinct().ToList();
            foreach (MediaAsset Asset in Project.Assets)
            {
                Asset.Bin = Moved(Asset.Bin, Path, Parent);
            }
        });
        RefreshBins();
        Status = $"Removed the bin {Path[(Path.LastIndexOf('/') + 1)..]}. What was in it moved up a level.";
    }

    private static string Moved(string Bin, string From, string To)
    {
        if (Bin == From)
        {
            return To;
        }

        return Bin.StartsWith(From + "/", StringComparison.Ordinal) ? (To.Length == 0 ? "" : To + "/") + Bin[(From.Length + 1)..] : Bin;
    }

    public void SetLabel(IReadOnlyCollection<MediaAsset> Assets, string Label)
    {
        Checkpoint(() =>
        {
            foreach (MediaAsset Asset in Assets)
            {
                Asset.Label = Label;
            }
        });
        AssetView.Refresh();
    }

    public void ToggleFavorite(IReadOnlyCollection<MediaAsset> Assets)
    {
        bool Favorite = !Assets.All(Asset => Asset.Favorite);
        Checkpoint(() =>
        {
            foreach (MediaAsset Asset in Assets)
            {
                Asset.Favorite = Favorite;
            }
        });
        AssetView.Refresh();
        Status = Favorite ? $"Marked {Plural(Assets.Count, "item")} as favourites" : "No longer favourites";
    }

    public void SetNotes(MediaAsset Asset, string Notes)
    {
        Checkpoint(() => Asset.Notes = Notes);
        Status = Notes.Length == 0 ? $"Cleared the notes on {Asset.Name}" : $"Saved notes on {Asset.Name}";
    }

    public void RenameAsset(MediaAsset Asset, string Name)
    {
        if (Name.Length > 0)
        {
            Checkpoint(() => Asset.Name = Name);
        }
    }

    public void MakeSubclip(MediaAsset Asset)
    {
        if (Asset.Kind == MediaKind.Image || Asset.MarkIn is null && Asset.MarkOut is null)
        {
            Status = "Open the clip in the source viewer and mark an in and out (I and O) first";
            return;
        }

        MediaAsset Subclip = new()
        {
            FilePath = Asset.FilePath,
            Kind = Asset.Kind,
            Width = Asset.Width,
            Height = Asset.Height,
            FramesPerSecond = Asset.FramesPerSecond,
            VideoCodec = Asset.VideoCodec,
            HasAudio = Asset.HasAudio,
            Duration = Asset.Duration,
            Name = $"{Asset.Name} ({Timecode.Short(Asset.MarkIn ?? 0)}–{Timecode.Short(Asset.MarkOut ?? Asset.Duration)})",
            MarkIn = Asset.MarkIn,
            MarkOut = Asset.MarkOut,
            IsSubclip = true,
            Bin = Asset.Bin,
            Label = Asset.Label,
            Peaks = Asset.Peaks,
            PcmPath = Asset.PcmPath,
            ThumbnailPath = Asset.ThumbnailPath
        };
        Checkpoint(() => Project.Assets.Insert(Project.Assets.IndexOf(Asset) + 1, Subclip));
        SelectedAsset = Subclip;
        Status = $"Made a subclip of {Asset.Name}. It drops into the timeline with just the marked part.";
    }

    public void ImportTimeline(string FilePath)
    {
        InterchangeResult Result;
        try
        {
            Result = Interchange.Read(FilePath, Project.FramesPerSecond);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or InvalidDataException or FormatException or OverflowException
            or InvalidOperationException or System.Xml.XmlException or System.Text.Json.JsonException or KeyNotFoundException or NullReferenceException)
        {
            Status = $"{Path.GetFileName(FilePath)} couldn't be read: {Error.Message}";
            return;
        }

        if (!Project.EveryClip.Any())
        {
            Checkpoint(() =>
            {
                Project.FramesPerSecond = Result.Project.FramesPerSecond;
                (Project.CanvasWidth, Project.CanvasHeight) = (Result.Project.CanvasWidth, Result.Project.CanvasHeight);
            });
        }

        Guid Opened = Result.Project.OpenSequenceId;
        int Clips = Result.Project.Tracks.Sum(Track => Track.Clips.Count);
        ImportProject(Result.Project);
        OpenSequence(Opened);
        int Missing = Result.Project.Assets.Count(Asset => Asset.IsMissing);
        Status = $"Imported {Result.Project.ProjectName}: {Plural(Clips, "clip")}"
            + (Result.Skipped > 0 ? $", {Result.Skipped} left out (titles, generators, nested sequences or effects Sequence can't read)" : "")
            + (Missing > 0 ? $". {Plural(Missing, "file")} couldn't be found, relink them from a folder." : "");
    }

    public void ExportTimeline(string FilePath)
    {
        try
        {
            int Skipped = Interchange.Write(Project, FilePath);
            Status = $"Saved {Path.GetFileName(FilePath)}" + (Skipped > 0 ? $". {Plural(Skipped, "clip")} stayed behind: titles, shapes, compound clips and freeze frames, or tracks the format can't hold." : "");
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
            Status = $"{Path.GetFileName(FilePath)} couldn't be saved: {Error.Message}";
        }
    }

    private static string Plural(int Count, string Noun) => Count == 1 ? $"1 {Noun}" : $"{Count} {Noun}s";
}
