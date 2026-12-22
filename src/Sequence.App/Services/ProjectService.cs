using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using Sequence.App.Models;

namespace Sequence.App.Services;

public sealed class ProjectService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };
    private sealed record HistoryFile(string Head, List<string> Undo, List<string> Redo);

    private readonly string RecoveryFolder;
    private readonly string DataFolder;
    private string? LastSavedState;
    private string? LastRecoveryState;

    public ProjectService(string? RecoveryFolder = null)
    {
        this.RecoveryFolder = RecoveryFolder ?? Path.Combine(Config.DataFolder, "Recovery");
        DataFolder = Path.GetDirectoryName(this.RecoveryFolder) ?? Config.DataFolder;
    }

    public sealed record Backup(string FilePath, DateTime When, int Version, string Label)
    {
        public string Title => Version > 0 ? $"Version {Version}" : "Automatic backup";
        public string Detail => $"{When:MMM d, h:mm tt}{(Label.Length > 0 ? $" · {Label}" : "")}";
    }

    private string Key(string? ProjectPath) => ProjectPath is null ? "Untitled" : Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(ProjectPath).ToLowerInvariant())));

    private string BackupFolder(string ProjectPath) => Path.Combine(DataFolder, "Backups", Key(ProjectPath));

    private string HistoryPath(string? ProjectPath) => Path.Combine(DataFolder, "History", $"{Key(ProjectPath)}.history");

    public async Task SaveHistoryAsync(ProjectState Project, IReadOnlyList<string> Undo, IReadOnlyList<string> Redo)
    {
        string Target = HistoryPath(CurrentPath);
        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        HistoryFile History = new(LastRecoveryState ?? LastSavedState ?? Snapshot(Project), [.. Undo], [.. Redo]);
        // Half the cores gzip the steps side by side, leaving the rest for decoding; GZipStream reads the members back as one document.
        List<(string Before, string? Step)> Pieces = [($"{{\"Head\":{JsonSerializer.Serialize(Fingerprint(History.Head))},\"Undo\":[", null)];
        Pieces.AddRange(History.Undo.Select((Step, Index) => (Index > 0 ? "," : "", (string?)Step)));
        Pieces.Add(("],\"Redo\":[", null));
        Pieces.AddRange(History.Redo.Select((Step, Index) => (Index > 0 ? "," : "", (string?)Step)));
        Pieces.Add(("]}", null));
        await Task.Run(() =>
        {
            byte[][] Packed = new byte[Pieces.Count][];
            Parallel.For(0, Pieces.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, Index => Packed[Index] = Pack(Pieces[Index].Before, Pieces[Index].Step));
            using (FileStream Output = new(Target + ".part", FileMode.Create))
            {
                foreach (byte[] Member in Packed)
                {
                    Output.Write(Member);
                }
            }

            MoveAsync(Target + ".part", Target).GetAwaiter().GetResult();
        });
    }

    private static byte[] Pack(string Before, string? Step)
    {
        using MemoryStream Output = new((Step?.Length ?? 0) / 8 + 64);
        using (GZipStream Zip = new(Output, CompressionLevel.Fastest))
        {
            Zip.Write(Encoding.UTF8.GetBytes(Before));
            if (Step is not null)
            {
                JsonSerializer.Serialize(Zip, Step);
            }
        }

        return Output.ToArray();
    }

    public (List<string> Undo, List<string> Redo)? LoadHistory(ProjectState Project) => LoadHistoryAsync(Project).GetAwaiter().GetResult();

    public Task<(List<string> Undo, List<string> Redo)?> LoadHistoryAsync(ProjectState Project)
    {
        string Source = HistoryPath(CurrentPath);
        string[] Heads = [Fingerprint(Snapshot(Project)), Fingerprint(Serialize(Project))];
        return Task.Run(() => ReadHistory(Source, Heads));
    }

    private static (List<string> Undo, List<string> Redo)? ReadHistory(string Source, string[] Heads)
    {
        try
        {
            if (!File.Exists(Source))
            {
                return null;
            }

            using FileStream Input = new(Source, FileMode.Open, FileAccess.Read);
            using GZipStream Zip = new(Input, CompressionMode.Decompress);
            HistoryFile? History = JsonSerializer.Deserialize<HistoryFile>(Zip);
            return History is not null && Heads.Contains(History.Head) ? (History.Undo, History.Redo) : null;
        }
        catch (Exception Error) when (Error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<Backup> SaveVersionAsync(ProjectState Project, string Label)
    {
        if (CurrentPath is not { } ProjectPath)
        {
            throw new InvalidOperationException("Save the project once before saving versions of it.");
        }

        string Folder = BackupFolder(ProjectPath);
        Directory.CreateDirectory(Folder);
        int Number = ListBackups().Select(Item => Item.Version).DefaultIfEmpty(0).Max() + 1;
        string Clean = string.Concat(Label.Select(Character => Path.GetInvalidFileNameChars().Contains(Character) ? '_' : Character)).Trim();
        string FilePath = Path.Combine(Folder, $"v{Number:000} {DateTime.Now:yyyyMMdd-HHmmss}{(Clean.Length > 0 ? $" {Clean}" : "")}{Config.ProjectExtension}");
        await WriteAtomicAsync(FilePath, Serialize(Project));
        return ListBackups().First(Item => Item.FilePath == FilePath);
    }

    public IReadOnlyList<Backup> ListBackups()
    {
        if (CurrentPath is not { } ProjectPath || !Directory.Exists(BackupFolder(ProjectPath)))
        {
            return [];
        }

        List<Backup> Found = [];
        foreach (string FilePath in Directory.EnumerateFiles(BackupFolder(ProjectPath), $"*{Config.ProjectExtension}"))
        {
            string Name = Path.GetFileNameWithoutExtension(FilePath);
            int Version = Name.StartsWith('v') && int.TryParse(Name.AsSpan(1, 3), out int Parsed) ? Parsed : 0;
            string[] Parts = Name.Split(' ', 3);
            string Label = Version > 0 && Parts.Length == 3 ? Parts[2] : "";
            Found.Add(new Backup(FilePath, File.GetLastWriteTime(FilePath), Version, Label));
        }

        return Found.OrderByDescending(Item => Item.When).ToList();
    }

    private void BackUp(string FilePath, string Next)
    {
        if (!File.Exists(FilePath))
        {
            return;
        }

        string Previous = File.ReadAllText(FilePath);
        if (Previous == Next)
        {
            return;
        }

        string Folder = BackupFolder(FilePath);
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}{Config.ProjectExtension}"), Previous);
        foreach (string Old in Directory.EnumerateFiles(Folder, $"2*{Config.ProjectExtension}").OrderByDescending(Name => Name).Skip(Config.BackupCount))
        {
            File.Delete(Old);
        }
    }

    private static string Fingerprint(string State) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(State)));

    public string? CurrentPath { get; private set; }
    public string RecoveryPath => RecoveryFor(CurrentPath);

    public string RecoveryFor(string? ProjectPath)
    {
        return Path.Combine(RecoveryFolder, $"{Key(ProjectPath)}{Config.ProjectExtension}");
    }

    public DateTime? AutosaveTime(string ProjectPath)
    {
        string Recovery = RecoveryFor(ProjectPath);
        return File.Exists(Recovery) && File.GetLastWriteTimeUtc(Recovery) > File.GetLastWriteTimeUtc(ProjectPath)
            ? File.GetLastWriteTime(Recovery)
            : null;
    }

    public bool IsDirty(ProjectState Project) => Snapshot(Project) != LastSavedState;

    public async Task CreateAsync(ProjectState Project, string FilePath)
    {
        string State = Serialize(Project);
        try
        {
            BackUp(FilePath, State);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }

        await WriteAtomicAsync(FilePath, State);
        CurrentPath = FilePath;
        LastSavedState = Snapshot(Project);
        LastRecoveryState = null;
    }

    public async Task<string?> SaveAsync(ProjectState Project, bool SaveAs)
    {
        string? FilePath = CurrentPath;
        if (SaveAs || string.IsNullOrWhiteSpace(FilePath))
        {
            SaveFileDialog Dialog = new()
            {
                Title = "Save Sequence project",
                Filter = "Sequence project|*.sequence",
                FileName = $"{Project.ProjectName}.sequence",
                InitialDirectory = ProjectLibrary.DefaultFolder
            };

            if (Dialog.ShowDialog() != true)
            {
                return null;
            }

            FilePath = Dialog.FileName;
        }

        string? Previous = CurrentPath;
        await CreateAsync(Project, FilePath);
        DiscardRecovery(Previous);
        DiscardRecovery();
        return FilePath;
    }

    public static string? ChooseProject()
    {
        OpenFileDialog Dialog = new()
        {
            Title = "Open Sequence project",
            Filter = "Sequence project|*.sequence",
            InitialDirectory = ProjectLibrary.DefaultFolder
        };

        return Dialog.ShowDialog() == true ? Dialog.FileName : null;
    }

    public async Task<ProjectState> OpenPathAsync(string FilePath, bool FromAutosave = false)
    {
        string Saved = await File.ReadAllTextAsync(FilePath);
        string State = FromAutosave ? await File.ReadAllTextAsync(RecoveryFor(FilePath)) : Saved;
        ProjectState Project = Deserialize(State);
        ArchiveService.ResolvePaths(Project, FilePath);
        ProjectState SavedProject = Deserialize(Saved);
        ArchiveService.ResolvePaths(SavedProject, FilePath);
        CurrentPath = FilePath;
        LastSavedState = FromAutosave ? Snapshot(SavedProject) : Snapshot(Project);
        LastRecoveryState = FromAutosave ? State : null;
        return Project;
    }

    public async Task<bool> SaveRecoveryAsync(ProjectState Project)
    {
        string State = Snapshot(Project);
        if (State == LastSavedState || State == LastRecoveryState)
        {
            return false;
        }

        string Target = RecoveryPath;
        await Task.Run(() => WriteAtomicAsync(Target, State));
        LastRecoveryState = State;
        return true;
    }

    public void SaveRecoveryNow(ProjectState Project)
    {
        string State = Snapshot(Project);
        if (State != LastSavedState)
        {
            Directory.CreateDirectory(RecoveryFolder);
            File.WriteAllText(RecoveryPath, State);
        }
    }

    public void DiscardRecovery(string? ProjectPath)
    {
        string Recovery = RecoveryFor(ProjectPath);
        if (File.Exists(Recovery))
        {
            File.Delete(Recovery);
        }
    }

    public void DiscardRecovery()
    {
        DiscardRecovery(CurrentPath);
        LastRecoveryState = null;
    }

    public void Close()
    {
        CurrentPath = null;
        LastSavedState = null;
        LastRecoveryState = null;
    }

    public static string Serialize(ProjectState Project) => Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(Project, JsonOptions));

    // Going through UTF-8 bytes takes half the time of serializing straight to a string.
    public static string Snapshot(ProjectState Project) => Encoding.UTF8.GetString(JsonSerializer.SerializeToUtf8Bytes(Project, ProjectJson.Default.ProjectState));

    public static ProjectState Flatten(ProjectState Project)
    {
        if (!Project.AllClips.Any(Clip => Clip.Kind == MediaKind.Sequence))
        {
            return Project;
        }

        ProjectState Copy = Relink(Deserialize(Serialize(Project)));
        foreach (TimelineClip Outer in Copy.Tracks.Where(Track => !Track.Mute).SelectMany(Track => Track.Clips).Where(Clip => Clip.Kind == MediaKind.Sequence).ToList())
        {
            Expand(Copy, Outer, Outer.Start, Outer.Volume, 0);
        }

        return Copy;
    }

    private static void Expand(ProjectState Copy, TimelineClip Outer, double At, double Volume, int Depth)
    {
        if (Depth >= Config.MaximumNesting || Copy.TracksOf(Outer.SequenceId) is not { } Inner)
        {
            return;
        }

        double Pace = Outer.Speed > 0 ? Outer.Speed : 1;
        List<Track> Sources = [.. Inner];
        if (Copy.Multicams.Contains(Outer.SequenceId))
        {
            int Heard = Outer.AudioAngle >= 0 ? Outer.AudioAngle : Outer.Angle;
            Sources = [.. ViewModels.MainViewModel.AngleTracks(Inner).Skip(Outer.Angle).Take(1), .. ViewModels.MainViewModel.SoundAngles(Inner).Skip(Heard).Take(1)];
        }

        foreach (Track Source in Sources)
        {
            List<TimelineClip> Window = [];
            foreach (TimelineClip Clip in Source.Clips.Where(Clip => Clip.End > Outer.InPoint && Clip.Start < Outer.OutPoint))
            {
                TimelineClip Piece = Clip.Clone();
                if (Piece.Start < Outer.InPoint)
                {
                    Piece.TrimHead(Outer.InPoint - Piece.Start);
                    Piece.Start = Outer.InPoint;
                }

                if (Piece.End > Outer.OutPoint)
                {
                    Piece.TrimTail(Piece.End - Outer.OutPoint);
                }

                Piece.Start = At + (Piece.Start - Outer.InPoint) / Pace;
                Piece.Speed *= Pace;
                Window.Add(Piece);
            }

            if (Source.Kind == TrackKind.Audio)
            {
                Track Added = new() { Name = Source.Name, Kind = TrackKind.Audio, VolumeDb = Source.VolumeDb, Pan = Source.Pan, Mute = Source.Mute };
                foreach (TimelineClip Piece in Window)
                {
                    Piece.Volume *= Volume;
                    Added.Clips.Add(Piece);
                }

                Copy.Tracks.Add(Added);
            }
            else if (!Source.Mute)
            {
                foreach (TimelineClip Deeper in Window.Where(Piece => Piece.Kind == MediaKind.Sequence))
                {
                    Expand(Copy, Deeper, Deeper.Start, Volume * Deeper.Volume, Depth + 1);
                }
            }
        }
    }

    public static ProjectState Relink(ProjectState Project)
    {
        Dictionary<Guid, MediaAsset> Assets = Project.Assets.GroupBy(Asset => Asset.Id).ToDictionary(Group => Group.Key, Group => Group.First());
        foreach (TimelineClip Clip in Project.EveryClip)
        {
            Clip.Asset = Assets.GetValueOrDefault(Clip.AssetId);
        }

        return Project;
    }

    public static ProjectState CropToRange(ProjectState Project, double From, double To)
    {
        ProjectState Copy = Deserialize(Serialize(Project));
        Dictionary<Guid, MediaAsset> Assets = Copy.Assets.ToDictionary(Asset => Asset.Id);
        foreach (Track Track in Copy.Tracks)
        {
            foreach (TimelineClip Clip in Track.Clips.ToList())
            {
                Clip.Asset = Assets.GetValueOrDefault(Clip.AssetId);
                double Start = Math.Max(Clip.Start, From);
                double End = Math.Min(Clip.End, To);
                if (End - Start < Config.EditPointTolerance)
                {
                    Track.Clips.Remove(Clip);
                    continue;
                }

                double Tail = Clip.End - End;
                if (Start > Clip.Start)
                {
                    Clip.TrimHead(Start - Clip.Start);
                }

                if (Tail > 0)
                {
                    Clip.TrimTail(Tail);
                }

                Clip.Start = Start - From;
            }
        }

        foreach (TimelineMarker Marker in Copy.Markers.ToList())
        {
            if (Marker.Time < From || Marker.Time > To)
            {
                Copy.Markers.Remove(Marker);
            }
            else
            {
                Marker.Time -= From;
            }
        }

        Copy.RangeIn = null;
        Copy.RangeOut = null;
        return Copy;
    }

    public static ProjectState IsolateClips(ProjectState Project, IReadOnlyCollection<TimelineClip> Keep)
    {
        HashSet<Guid> Kept = Keep.Select(Clip => Clip.Id).ToHashSet();
        ProjectState Copy = CropToRange(Project, Keep.Min(Clip => Clip.Start), Keep.Max(Clip => Clip.End));
        foreach (Track Track in Copy.Tracks)
        {
            foreach (TimelineClip Clip in Track.Clips.Where(Clip => !Kept.Contains(Clip.Id)).ToList())
            {
                Track.Clips.Remove(Clip);
            }
        }

        Copy.Markers.Clear();
        return Copy;
    }

    public static ProjectState Deserialize(string Json)
    {
        ProjectState Project = JsonSerializer.Deserialize(Json, ProjectJson.Default.ProjectState) ?? throw new InvalidDataException("This project file is empty.");
        if (Project.FormatVersionRead > Config.ProjectFormatVersion)
        {
            throw new InvalidDataException("This project was saved by a newer version of Sequence. Update Sequence to open it.");
        }

        return Project;
    }

    public static async Task WriteAtomicAsync(string FilePath, string Contents)
    {
        string? DirectoryPath = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(DirectoryPath))
        {
            Directory.CreateDirectory(DirectoryPath);
        }

        string TemporaryPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(TemporaryPath, Contents);
            await MoveAsync(TemporaryPath, FilePath);
        }
        finally
        {
            if (File.Exists(TemporaryPath))
            {
                File.Delete(TemporaryPath);
            }
        }
    }

    // Antivirus and sync clients hold a just-written file open for a moment, so a replace is retried for about a second.
    private static async Task MoveAsync(string From, string To)
    {
        for (int Attempt = 1; ; Attempt++)
        {
            try
            {
                File.Move(From, To, true);
                return;
            }
            catch (Exception Error) when (Attempt < 10 && Error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100);
            }
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ProjectState))]
[JsonSerializable(typeof(List<TimelineClip>))]
internal sealed partial class ProjectJson : JsonSerializerContext;
