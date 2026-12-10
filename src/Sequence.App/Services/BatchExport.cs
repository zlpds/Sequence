using System.Runtime.InteropServices;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Services;

internal static class BatchExport
{
    public const string Flag = "--export";

    public static bool IsRequested(IReadOnlyList<string> Arguments) => Arguments.Contains(Flag, StringComparer.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(IReadOnlyList<string> Arguments, TextWriter Output)
    {
        string? Source = Value(Arguments, Flag);
        if (Source is null || !File.Exists(Source) && !Directory.Exists(Source))
        {
            Output.WriteLine("Usage: Sequence.exe --export <project.sequence or folder> [--out <folder>] [--preset <name>] [--format mp4|mov|webm|mp3|wav|flac|ogg] [--range] [--wav]");
            return 2;
        }

        string? Folder = Value(Arguments, "--out");
        string Format = (Value(Arguments, "--format") ?? "mp4").TrimStart('.');
        bool RangeOnly = Arguments.Contains("--range", StringComparer.OrdinalIgnoreCase);
        bool AudioCopy = Arguments.Contains("--wav", StringComparer.OrdinalIgnoreCase) && !FfmpegExportService.AudioExtensions.Contains($".{Format}");
        string PresetName = Value(Arguments, "--preset") ?? FfmpegExportService.Presets[1].Name;
        ExportPreset? Preset = FfmpegExportService.Presets.FirstOrDefault(Item => Item.Name.Equals(PresetName, StringComparison.OrdinalIgnoreCase));
        if (Preset is null)
        {
            Output.WriteLine($"Unknown preset '{PresetName}'. Pick one of: {string.Join(", ", FfmpegExportService.Presets.Select(Item => Item.Name))}");
            return 2;
        }

        IReadOnlyList<string> Projects = Directory.Exists(Source)
            ? Directory.EnumerateFiles(Source, $"*{Config.ProjectExtension}").Order().ToList()
            : [Source];
        if (Folder is not null)
        {
            Directory.CreateDirectory(Folder);
        }

        int Failures = 0;
        foreach (string ProjectPath in Projects)
        {
            string OutputPath = Path.Combine(Folder ?? Path.GetDirectoryName(Path.GetFullPath(ProjectPath))!, $"{Path.GetFileNameWithoutExtension(ProjectPath)}.{Format}");
            try
            {
                MainViewModel Editor = new();
                Editor.LoadProject(ProjectService.Deserialize(await File.ReadAllTextAsync(ProjectPath)));
                ProjectState Project = RangeOnly && Editor.HasRange
                    ? ProjectService.CropToRange(Editor.Project, Editor.Project.RangeIn!.Value, Editor.Project.RangeOut!.Value)
                    : Editor.Project;
                int Reported = -1;
                Progress<double> Progress = new(Fraction =>
                {
                    int Percent = (int)(Fraction * 100);
                    if (Percent / 10 != Reported / 10)
                    {
                        Reported = Percent;
                        Output.WriteLine($"  {Percent}%");
                    }
                });
                Output.WriteLine($"Exporting {Path.GetFileName(ProjectPath)} to {OutputPath}");
                await new FfmpegExportService().ExportAsync(Project, OutputPath, Preset, Progress, CancellationToken.None, AudioCopy ? Path.ChangeExtension(OutputPath, ".wav") : null);
                Output.WriteLine($"Done: {OutputPath}");
            }
            catch (Exception Exception) when (Exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.Text.Json.JsonException)
            {
                Failures++;
                Output.WriteLine($"Failed: {Path.GetFileName(ProjectPath)}: {Exception.Message}");
            }
        }

        Output.WriteLine($"{Projects.Count - Failures} of {Projects.Count} exported");
        return Failures == 0 ? 0 : 1;
    }

    public static TextWriter OpenConsole()
    {
        AttachConsole(-1);
        return new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
    }

    private static string? Value(IReadOnlyList<string> Arguments, string Name)
    {
        for (int Index = 0; Index < Arguments.Count - 1; Index++)
        {
            if (Arguments[Index].Equals(Name, StringComparison.OrdinalIgnoreCase) && !Arguments[Index + 1].StartsWith("--"))
            {
                return Arguments[Index + 1];
            }
        }

        return null;
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int ProcessId);
}
