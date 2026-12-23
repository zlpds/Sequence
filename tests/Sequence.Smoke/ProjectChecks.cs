using System.IO.Compression;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.App.ViewModels;

internal static class ProjectChecks
{
    public static Task RunAsync(string Folder, MediaAsset Video, MediaAsset Music) => OnUi(async () =>
    {
        await History(Folder, Video);
        await Archive(Folder, Video, Music);
        await LockedSave(Folder);
        await Probed();
    });

    private static async Task Probed()
    {
        while (MediaImportService.Probing)
        {
            await Task.Delay(50);
        }
    }

    internal static Task OnUi(Func<Task> Work)
    {
        TaskCompletionSource Done = new();
        Thread Worker = new(() =>
        {
            System.Windows.Threading.Dispatcher Ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(Ui));
            Ui.InvokeAsync(async () =>
            {
                try
                {
                    await Work();
                    Done.SetResult();
                }
                catch (Exception Error)
                {
                    Done.SetException(Error);
                }
                finally
                {
                    Ui.InvokeShutdown();
                }
            });
            System.Windows.Threading.Dispatcher.Run();
        });
        Worker.SetApartmentState(ApartmentState.STA);
        Worker.Start();
        return Done.Task;
    }

    private static async Task LockedSave(string Folder)
    {
        string FilePath = Path.Combine(Folder, "locked.sequence");
        File.WriteAllText(FilePath, "old");
        FileStream Holder = new(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = Task.Delay(300).ContinueWith(_ => Holder.Dispose());
        await ProjectService.WriteAtomicAsync(FilePath, "new");
        Check(File.ReadAllText(FilePath) == "new", "Saving should wait out a sync client holding the project open for a moment");
    }

    private static async Task History(string Folder, MediaAsset Video)
    {
        string Data = Path.Combine(Folder, "data");
        string ProjectPath = Path.Combine(Folder, "History test.sequence");
        ProjectService First = new(Path.Combine(Data, "Recovery"));
        MainViewModel Editor = new();
        Editor.LoadProject(new ProjectState { ProjectName = "History test" });
        await First.CreateAsync(Editor.Project, ProjectPath);
        Editor.Project.Assets.Add(Video);
        Editor.PlaceAsset(Video, Editor.Project.Tracks[0], 0);
        Editor.PlayheadSeconds = 1;
        Editor.Split();
        Editor.AddMarker();
        Check(Editor.UndoHistory.Count == 3, $"Three edits should make three undo steps, got {Editor.UndoHistory.Count}");
        Check(await First.SaveRecoveryAsync(Editor.Project), "The edit should autosave");
        await First.SaveHistoryAsync(Editor.Project, Editor.UndoHistory, Editor.RedoHistory);

        ProjectService Second = new(Path.Combine(Data, "Recovery"));
        Check(Second.AutosaveTime(ProjectPath) is not null, "Reopening should notice the autosave");
        ProjectState Restored = await Second.OpenPathAsync(ProjectPath, true);
        MainViewModel Reopened = new();
        Reopened.LoadProject(Restored);
        Check(Second.LoadHistory(Restored) is { } Saved && Saved.Undo.Count == 3, "The autosave should bring its undo history back");
        (List<string> Undo, List<string> Redo) = Second.LoadHistory(Restored)!.Value;
        Reopened.ResumeHistory(Undo, Redo);
        Check(Reopened.Project.Markers.Count == 1 && Reopened.Project.Tracks[0].Clips.Count == 2, "The restored edit should be there");
        Reopened.Undo();
        Reopened.Undo();
        Check(Reopened.Project.Markers.Count == 0 && Reopened.Project.Tracks[0].Clips.Count == 1, "Undo after a crash should step back through the earlier edits");

        await Second.SaveAsync(Reopened.Project, false);
        Reopened.Redo();
        await Second.SaveAsync(Reopened.Project, false);
        Check(Second.ListBackups().Count(Item => Item.Version == 0) >= 2, "Each save should keep the previous file as a backup");
        ProjectService.Backup Version = await Second.SaveVersionAsync(Reopened.Project, "rough cut");
        Check(Version.Version == 1 && Version.Label == "rough cut", "Saving a version should number it");
        Reopened.Redo();
        Reopened.RestoreVersion(ProjectService.Deserialize(File.ReadAllText(Version.FilePath)), "version 1");
        Check(Reopened.Project.Markers.Count == 0, "Going back to a version should restore it");
        Reopened.Undo();
        Check(Reopened.Project.Markers.Count == 1, "Going back to a version should be one undoable step");
    }

    private static async Task Archive(string Folder, MediaAsset Video, MediaAsset Music)
    {
        MainViewModel Editor = new();
        Editor.LoadProject(new ProjectState { ProjectName = "Trip: day 1" });
        Editor.Project.Assets.Add(Video);
        Editor.Project.Assets.Add(Music);
        Editor.PlaceAsset(Video, Editor.Project.Tracks[0], 0);
        Editor.PlaceAsset(Music, Editor.Project.Tracks[1], 4);
        Editor.SelectAll();
        Editor.NestSelection();
        string Outbox = Path.Combine(Folder, "outbox");
        Directory.CreateDirectory(Outbox);
        string Zip = await ArchiveService.CollectAsync(Editor.Project, Outbox, true);
        Check(Zip.EndsWith(".zip") && Path.GetFileName(Zip) == "Trip_ day 1.zip", $"Collecting should make a zip named after the project, got {Zip}");

        string Elsewhere = Path.Combine(Folder, "other computer");
        ZipFile.ExtractToDirectory(Zip, Elsewhere);
        string Moved = Video.FilePath + ".away";
        await Probed();
        File.Move(Video.FilePath, Moved);
        try
        {
            string ProjectPath = Directory.EnumerateFiles(Elsewhere, "*.sequence", SearchOption.AllDirectories).Single();
            ProjectState Opened = await new ProjectService(Path.Combine(Folder, "data2")).OpenPathAsync(ProjectPath);
            Check(Opened.Assets.All(Asset => !Asset.IsMissing) && Opened.EveryClip.Where(Clip => Clip.FilePath.Length > 0).All(Clip => File.Exists(Clip.FilePath)) && Opened.Sequences.Count == 1,
                "A collected project should open somewhere else with nothing missing");

            MainViewModel Lost = new();
            ProjectState Broken = ProjectService.Relink(ProjectService.Deserialize(ProjectService.Serialize(Editor.Project)));
            Lost.LoadProject(Broken);
            Check(Lost.MissingMediaCount == 1, "Moving the original video should make it missing");
            Check(Lost.ApplyRelinks(ArchiveService.FindIn(Lost.MissingMedia, Elsewhere), 1) == 1 && Lost.MissingMediaCount == 0 && Lost.Project.EveryClip.All(Clip => Clip.FilePath.Length == 0 || File.Exists(Clip.FilePath)),
                "Relinking from a folder should find the moved file and fix every clip that uses it");
        }
        finally
        {
            File.Move(Moved, Video.FilePath);
        }
    }

    private static void Check(bool Condition, string Message)
    {
        if (!Condition)
        {
            throw new InvalidOperationException(Message);
        }
    }
}
