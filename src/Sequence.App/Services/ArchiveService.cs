using System.IO.Compression;
using Sequence.App.Models;

namespace Sequence.App.Services;

public static class ArchiveService
{
    public const string MediaFolder = "Media";

    public static async Task<string> CollectAsync(ProjectState Project, string Folder, bool Zip, IProgress<double>? Progress = null, CancellationToken Cancellation = default)
    {
        ProjectState Copy = ProjectService.Relink(ProjectService.Deserialize(ProjectService.Serialize(Project)));
        string Name = Clean(Copy.ProjectName.Length > 0 ? Copy.ProjectName : "Project");
        string Target = Path.Combine(Folder, Name);
        int Suffix = 2;
        while (Directory.Exists(Target) || File.Exists(Target + ".zip"))
        {
            Target = Path.Combine(Folder, $"{Name} {Suffix++}");
        }

        string Media = Path.Combine(Target, MediaFolder);
        Directory.CreateDirectory(Media);
        List<MediaAsset> Assets = Copy.Assets.Where(Asset => File.Exists(Asset.FilePath)).ToList();
        long Total = Math.Max(1, Assets.Sum(Asset => new FileInfo(Asset.FilePath).Length));
        long Done = 0;
        Dictionary<string, string> Copied = new(StringComparer.OrdinalIgnoreCase);
        foreach (MediaAsset Asset in Assets)
        {
            Cancellation.ThrowIfCancellationRequested();
            if (!Copied.TryGetValue(Asset.FilePath, out string? Relative))
            {
                string FileName = Path.GetFileName(Asset.FilePath);
                string Destination = Path.Combine(Media, FileName);
                for (int Index = 2; File.Exists(Destination); Index++)
                {
                    Destination = Path.Combine(Media, $"{Path.GetFileNameWithoutExtension(FileName)} {Index}{Path.GetExtension(FileName)}");
                }

                await using (FileStream Source = File.OpenRead(Asset.FilePath))
                await using (FileStream Output = File.Create(Destination))
                {
                    await Source.CopyToAsync(Output, Cancellation);
                }

                Relative = Path.Combine(MediaFolder, Path.GetFileName(Destination));
                Copied[Asset.FilePath] = Relative;
                Done += new FileInfo(Asset.FilePath).Length;
                Progress?.Report((double)Done / Total);
            }

            foreach (TimelineClip Clip in Copy.EveryClip.Where(Clip => Clip.AssetId == Asset.Id))
            {
                Clip.FilePath = Relative;
            }

            Asset.FilePath = Relative;
            Asset.AudioProxyPath = null;
        }

        Copy.CoverImagePath = null;
        string ProjectPath = Path.Combine(Target, $"{Name}{Config.ProjectExtension}");
        await File.WriteAllTextAsync(ProjectPath, ProjectService.Serialize(Copy), Cancellation);
        if (!Zip)
        {
            return ProjectPath;
        }

        string Archive = Target + ".zip";
        ZipFile.CreateFromDirectory(Target, Archive, CompressionLevel.NoCompression, true);
        Directory.Delete(Target, true);
        return Archive;
    }

    public static void ResolvePaths(ProjectState Project, string ProjectPath)
    {
        string Folder = Path.GetDirectoryName(Path.GetFullPath(ProjectPath)) ?? "";
        foreach (MediaAsset Asset in Project.Assets)
        {
            string Resolved = Resolve(Asset.FilePath, Folder);
            if (Resolved == Asset.FilePath)
            {
                continue;
            }

            foreach (TimelineClip Clip in Project.EveryClip.Where(Clip => Clip.AssetId == Asset.Id))
            {
                Clip.FilePath = Resolved;
            }

            Asset.FilePath = Resolved;
        }
    }

    public static Dictionary<MediaAsset, string> FindIn(IEnumerable<MediaAsset> Missing, string Folder)
    {
        Dictionary<string, List<string>> ByName = new(StringComparer.OrdinalIgnoreCase);
        foreach (string FilePath in Directory.EnumerateFiles(Folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            string Name = Path.GetFileName(FilePath);
            if (!ByName.TryGetValue(Name, out List<string>? Found))
            {
                ByName[Name] = Found = [];
            }

            Found.Add(FilePath);
        }

        Dictionary<MediaAsset, string> Matches = [];
        foreach (MediaAsset Asset in Missing)
        {
            if (ByName.TryGetValue(Path.GetFileName(Asset.FilePath), out List<string>? Candidates))
            {
                Matches[Asset] = Candidates.OrderBy(Candidate => Candidate.Length).First();
            }
        }

        return Matches;
    }

    private static string Resolve(string FilePath, string Folder)
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            return FilePath;
        }

        if (!Path.IsPathRooted(FilePath))
        {
            return Path.GetFullPath(Path.Combine(Folder, FilePath));
        }

        if (File.Exists(FilePath))
        {
            return FilePath;
        }

        string Name = Path.GetFileName(FilePath);
        foreach (string Candidate in new[] { Path.Combine(Folder, MediaFolder, Name), Path.Combine(Folder, Name) })
        {
            if (File.Exists(Candidate))
            {
                return Candidate;
            }
        }

        return FilePath;
    }

    private static string Clean(string Name) => string.Concat(Name.Select(Character => Path.GetInvalidFileNameChars().Contains(Character) ? '_' : Character)).Trim();
}
