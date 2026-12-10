using Sequence.App.Models;

namespace Sequence.App.Services;

public sealed record LibraryEntry(
    string FilePath,
    string Name,
    DateTime Edited,
    DateTime? AutosavedAt,
    string Details,
    string? Thumbnail,
    int Width,
    int Height)
{
    public bool HasAutosave => AutosavedAt is not null;
    public DateTime LastTouched => AutosavedAt > Edited ? AutosavedAt.Value : Edited;
    public string EditedLabel => $"Edited {Friendly(LastTouched)}";
    public string AutosaveLabel => AutosavedAt is { } When ? $"Unsaved changes · {Friendly(When)}" : "";

    private static string Friendly(DateTime When)
    {
        TimeSpan Age = DateTime.Now - When;
        return Age.TotalMinutes < 1 ? "just now"
            : Age.TotalHours < 1 ? $"{(int)Age.TotalMinutes} min ago"
            : When.Date == DateTime.Today ? $"today at {When:t}"
            : When.Date == DateTime.Today.AddDays(-1) ? $"yesterday at {When:t}"
            : When.Year == DateTime.Today.Year ? When.ToString("MMM d") : When.ToString("MMM d, yyyy");
    }
}

public static class ProjectLibrary
{
    private static readonly string IndexPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Config.AppName, "Library.txt");

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Sequence Projects");

    public static string CoverFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Config.AppName, "Covers");

    public static void Add(string FilePath)
    {
        string Full = Path.GetFullPath(FilePath);
        Save(Paths().Where(Item => !Same(Item, Full)).Prepend(Full));
    }

    public static void Remove(string FilePath)
    {
        Save(Paths().Where(Item => !Same(Item, FilePath)));
    }

    public static List<LibraryEntry> Load(ProjectService Projects)
    {
        IEnumerable<string> Found = Directory.Exists(DefaultFolder)
            ? Directory.EnumerateFiles(DefaultFolder, $"*{Config.ProjectExtension}")
            : [];
        List<LibraryEntry> Entries = [];
        foreach (string FilePath in Paths().Concat(Found).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                ProjectState Project = ProjectService.Deserialize(File.ReadAllText(FilePath));
                Entries.Add(new LibraryEntry(
                    FilePath,
                    Project.ProjectName,
                    File.GetLastWriteTime(FilePath),
                    Projects.AutosaveTime(FilePath),
                    $"{Timecode.Short(Project.Duration)} · {Project.AspectRatio}",
                    ThumbnailOf(Project),
                    Project.CanvasWidth,
                    Project.CanvasHeight));
            }
            catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
            {
            }
        }

        return Entries.OrderByDescending(Entry => Entry.LastTouched).ToList();
    }

    public static string UniquePath(string Folder, string Name)
    {
        string Safe = string.Concat(Name.Select(Character => Path.GetInvalidFileNameChars().Contains(Character) ? '_' : Character)).Trim();
        Safe = string.IsNullOrWhiteSpace(Safe) ? "Untitled" : Safe;
        string FilePath = Path.Combine(Folder, $"{Safe}{Config.ProjectExtension}");
        for (int Number = 2; File.Exists(FilePath); Number++)
        {
            FilePath = Path.Combine(Folder, $"{Safe} {Number}{Config.ProjectExtension}");
        }

        return FilePath;
    }

    public static string ImportCover(string ImagePath)
    {
        Directory.CreateDirectory(CoverFolder);
        string Copy = Path.Combine(CoverFolder, $"{Guid.NewGuid():N}{Path.GetExtension(ImagePath)}");
        File.Copy(ImagePath, Copy);
        return Copy;
    }

    private static string? ThumbnailOf(ProjectState Project)
    {
        if (Project.CoverImagePath is { } Cover && File.Exists(Cover))
        {
            return Cover;
        }

        TimelineClip? First = Project.AllClips
            .Where(Clip => Clip.Kind is MediaKind.Video or MediaKind.Image)
            .OrderBy(Clip => Clip.Start)
            .FirstOrDefault();
        string? Picture = First?.Kind == MediaKind.Image ? First.FilePath : First is null ? null : MediaImportService.ThumbnailFor(First.FilePath);
        return Picture is not null && File.Exists(Picture) ? Picture : null;
    }

    private static List<string> Paths()
    {
        return File.Exists(IndexPath)
            ? File.ReadAllLines(IndexPath).Where(Line => Line.Length > 0 && File.Exists(Line)).ToList()
            : [];
    }

    private static void Save(IEnumerable<string> FilePaths)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(IndexPath)!);
        File.WriteAllLines(IndexPath, FilePaths);
    }

    private static bool Same(string Left, string Right) => string.Equals(Left, Right, StringComparison.OrdinalIgnoreCase);
}
