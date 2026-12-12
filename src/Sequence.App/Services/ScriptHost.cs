using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Sequence.App.Models;
using Sequence.App.ViewModels;

namespace Sequence.App.Services;

public sealed class ScriptGlobals(IReadOnlyList<string> Arguments, TextWriter Output, MainViewModel? Editor)
{
    public IReadOnlyList<string> Args { get; } = Arguments;

    public MainViewModel? Editor { get; } = Editor;

    public IReadOnlyList<ExportPreset> Presets => FfmpegExportService.Presets;

    public void Print(object? Value) => Output.WriteLine(Value);

    public IReadOnlyList<string> ProjectsIn(string Folder) => Directory.EnumerateFiles(Folder, $"*{Config.ProjectExtension}").Order().ToList();

    public ProjectState Open(string ProjectPath)
    {
        MainViewModel Loader = new();
        Loader.LoadProject(ProjectService.Deserialize(File.ReadAllText(ProjectPath)));
        return Loader.Project;
    }

    public Task SaveAsync(ProjectState Project, string ProjectPath) => ProjectService.WriteAtomicAsync(ProjectPath, ProjectService.Serialize(Project));

    public Task ExportAsync(ProjectState Project, string OutputPath, string? Preset = null, CancellationToken Cancel = default) =>
        new FfmpegExportService().ExportAsync(
            Project,
            OutputPath,
            Presets.FirstOrDefault(Item => Item.Name.Equals(Preset, StringComparison.OrdinalIgnoreCase)) ?? Presets[1],
            new Progress<double>(),
            Cancel);
}

public static class ScriptHost
{
    public const string Flag = "--script";

    public static bool IsRequested(IReadOnlyList<string> Arguments) => Arguments.FirstOrDefault()?.Equals(Flag, StringComparison.OrdinalIgnoreCase) == true;

    public static async Task<int> RunAsync(IReadOnlyList<string> Arguments, TextWriter Output)
    {
        if (Arguments.Count < 2 || !File.Exists(Arguments[1]))
        {
            Output.WriteLine("Usage: Sequence.exe --script <file.csx> [arguments for the script]");
            return 2;
        }

        return await RunFileAsync(Arguments[1], Arguments.Skip(2).ToList(), Output, null) ? 0 : 1;
    }

    public static async Task<bool> RunFileAsync(string ScriptPath, IReadOnlyList<string> Arguments, TextWriter Output, MainViewModel? Editor, CancellationToken Cancel = default)
    {
        ScriptOptions Options = ScriptOptions.Default
            .WithFilePath(Path.GetFullPath(ScriptPath))
            .WithSourceResolver(ScriptSourceResolver.Default.WithBaseDirectory(Path.GetDirectoryName(Path.GetFullPath(ScriptPath))!))
            .AddReferences(typeof(ScriptHost).Assembly, typeof(PluginSdk.IShaderEffect).Assembly)
            .AddImports("System", "System.IO", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "Sequence.App.Models", "Sequence.App.Services");
        try
        {
            await CSharpScript.RunAsync(await File.ReadAllTextAsync(ScriptPath, Cancel), Options, new ScriptGlobals(Arguments, Output, Editor), typeof(ScriptGlobals), Cancel);
            return true;
        }
        catch (CompilationErrorException Error)
        {
            foreach (Microsoft.CodeAnalysis.Diagnostic Problem in Error.Diagnostics)
            {
                Output.WriteLine(Problem.ToString());
            }
        }
        catch (Exception Error) when (Error is not OperationCanceledException)
        {
            Output.WriteLine($"{Path.GetFileName(ScriptPath)} stopped: {Error.Message}");
        }

        return false;
    }
}
