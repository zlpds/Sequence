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
    public System.Windows.Media.ImageSource? Picture { get; init; }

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

public sealed record RecentProject(string FilePath)
{
    public string Name => Path.GetFileNameWithoutExtension(FilePath).Replace("_", "__");
}

public static class ProjectLibrary
{
    private static readonly string IndexPath = Path.Combine(Config.DataFolder, "Library.txt");

    public static string DefaultFolder => Environment.GetEnvironmentVariable("SEQUENCE_PROJECTS_FOLDER") is { Length: > 0 } Override
        ? Override
        : Directory.Exists(Engine.EngineSettings.Current.ProjectsFolder) ? Engine.EngineSettings.Current.ProjectsFolder
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Sequence Projects");

    public static string CoverFolder => Path.Combine(Config.DataFolder, "Covers");

    public static void Add(string FilePath)
    {
        string Full = Path.GetFullPath(FilePath);
        Save(Recent().Where(Item => !Same(Item, Full)).Prepend(Full));
    }

    public static void Keep(IEnumerable<string> FilePaths) => Save(Recent().Concat(FilePaths).Distinct(StringComparer.OrdinalIgnoreCase));

    public static void Remove(string FilePath)
    {
        Save(Recent().Where(Item => !Same(Item, FilePath)));
    }

    public static List<LibraryEntry> Load(ProjectService Projects)
    {
        IEnumerable<string> Found = Directory.Exists(DefaultFolder)
            ? Directory.EnumerateFiles(DefaultFolder, $"*{Config.ProjectExtension}")
            : [];
        List<LibraryEntry> Entries = [];
        foreach (string FilePath in Recent().Concat(Found).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                ProjectState Project = ProjectService.Deserialize(File.ReadAllText(FilePath));
                string? Thumbnail = ThumbnailOf(Project);
                Entries.Add(new LibraryEntry(
                    FilePath,
                    Project.ProjectName,
                    File.GetLastWriteTime(FilePath),
                    Projects.AutosaveTime(FilePath),
                    $"{Timecode.Short(Project.Duration)} · {Project.AspectRatio}",
                    Thumbnail,
                    Project.CanvasWidth,
                    Project.CanvasHeight) { Picture = Thumbnail is null ? null : Controls.ThumbnailConverter.Load(Thumbnail) });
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

    public static List<string> Recent()
    {
        return File.Exists(IndexPath)
            ? File.ReadAllLines(IndexPath).Where(Line => Line.Length > 0 && File.Exists(Line)).ToList()
            : [];
    }

    private static void Save(IEnumerable<string> FilePaths)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(IndexPath)!);
        File.WriteAllLines(IndexPath, FilePaths);
        ShowInJumpList();
    }

    public static void ShowInJumpList()
    {
        if (Environment.ProcessPath is not { } Program || Path.GetFileNameWithoutExtension(Program) != Config.AppName || Environment.GetEnvironmentVariable("SEQUENCE_DATA_FOLDER") is not null)
        {
            return;
        }

        System.Windows.Shell.JumpList List = new();
        foreach (string FilePath in Recent().Take(8))
        {
            List.JumpItems.Add(new System.Windows.Shell.JumpTask
            {
                Title = Path.GetFileNameWithoutExtension(FilePath),
                Description = FilePath,
                ApplicationPath = Program,
                IconResourcePath = Program,
                Arguments = $"\"{FilePath}\"",
                CustomCategory = "Recent projects"
            });
        }

        try
        {
            List.Apply();
        }
        catch (Exception Error) when (Error is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
        }
    }

    private static bool Same(string Left, string Right) => string.Equals(Left, Right, StringComparison.OrdinalIgnoreCase);
}
