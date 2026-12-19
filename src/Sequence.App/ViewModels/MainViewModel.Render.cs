using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;

namespace Sequence.App.ViewModels;

public sealed partial class MainViewModel
{
    private static readonly Regex SceneTime = new(@"lavfi\.scd\.time=([0-9.]+)", RegexOptions.Compiled);

    internal RenderCache Cache { get; } = new();

    public bool SmartCache
    {
        get => Project.SmartCache;
        set
        {
            if (Project.SmartCache != value)
            {
                Checkpoint(() => Project.SmartCache = value);
                OnPropertyChanged();
                Status = value ? "Smart cache on: parts too heavy to play in real time render in the background after you stop" : "Smart cache off";
            }
        }
    }

    public async Task DetectScenesAsync()
    {
        List<TimelineClip> Clips = SelectionSet.Where(Clip => CanEdit(Clip) && Clip.Kind == MediaKind.Video && !Clip.IsFrozen).ToList();
        if (Clips.Count == 0 || FfmpegExportService.FindFfmpeg() is not { } Ffmpeg)
        {
            Status = "Select the video clips to cut at their scene changes";
            return;
        }

        Status = "Looking for scene changes…";
        Dictionary<TimelineClip, List<double>> Found = [];
        foreach (TimelineClip Clip in Clips)
        {
            double From = Math.Min(Clip.InPoint, Clip.OutPoint);
            double Length = Math.Abs(Clip.OutPoint - Clip.InPoint);
            string Log = await Task.Run(async () =>
            {
                ProcessStartInfo Start = new(Ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
                foreach (string Argument in new[] { "-hide_banner", "-nostats", "-ss", From.ToString("0.###", CultureInfo.InvariantCulture), "-t", Length.ToString("0.###", CultureInfo.InvariantCulture),
                    "-i", Clip.FilePath, "-an", "-vf", $"scale=320:-2,scdet=threshold={Config.SceneThreshold.ToString(CultureInfo.InvariantCulture)}:sc_pass=1,metadata=print", "-f", "null", "-" })
                {
                    Start.ArgumentList.Add(Argument);
                }

                using Process Running = Process.Start(Start)!;
                Scheduler.Lower(Running, ProcessPriorityClass.BelowNormal);
                string Output = await Running.StandardError.ReadToEndAsync();
                await Running.WaitForExitAsync();
                return Output;
            });
            List<double> Cuts = [];
            foreach (Match Hit in SceneTime.Matches(Log))
            {
                double Source = From + double.Parse(Hit.Groups[1].Value, CultureInfo.InvariantCulture);
                double Local = Clip.Reverse ? (Clip.OutPoint - Source) / Clip.Speed : (Source - Clip.InPoint) / Clip.Speed;
                double At = Math.Round((Clip.Start + Local) / FrameSeconds) * FrameSeconds;
                if (At - Clip.Start >= Config.SceneShortestSeconds && Clip.End - At >= Config.SceneShortestSeconds && (Cuts.Count == 0 || At - Cuts[^1] >= Config.SceneShortestSeconds))
                {
                    Cuts.Add(At);
                }
            }

            Found[Clip] = Cuts;
        }

        int Total = Found.Values.Sum(Cuts => Cuts.Count);
        if (Total == 0)
        {
            Status = "No scene changes found";
            return;
        }

        Checkpoint(() =>
        {
            foreach ((TimelineClip Clip, List<double> Cuts) in Found)
            {
                List<TimelineClip> Pieces = [Clip, .. Partners(Clip)];
                foreach (double At in Cuts)
                {
                    Guid Link = Guid.NewGuid();
                    foreach (TimelineClip Piece in Pieces.Where(Piece => Piece.Start < At && Piece.End > At).ToList())
                    {
                        TimelineClip Right = SplitClip(Piece, At);
                        Right.LinkId = Piece.IsLinked ? Link : Guid.Empty;
                        TrackOf(Piece).Clips.Add(Right);
                        Pieces.Add(Right);
                    }
                }
            }
        });
        Status = $"Cut at {Total} scene change{(Total == 1 ? "" : "s")}";
    }

    public async Task RenderInPlaceAsync(string Folder)
    {
        List<TimelineClip> Clips = SelectionSet.Where(Clip => CanEdit(Clip) && Clip.IsVisual && Clip.Kind is not (MediaKind.Adjustment or MediaKind.Null) || Clip.Kind == MediaKind.Text && CanEdit(Clip)).ToList();
        if (Clips.Count == 0)
        {
            Status = "Select the clips to render in place";
            return;
        }

        Directory.CreateDirectory(Folder);
        int Done = 0;
        foreach (TimelineClip Clip in Clips)
        {
            Status = $"Rendering {Clip.Name} in place ({Done + 1} of {Clips.Count})…";
            ProjectState Alone = ProjectService.IsolateClips(Project, [Clip]);
            (Alone.VideoCodec, Alone.ExportAlpha, Alone.ExportFrameRate, Alone.LoudnessTarget) = ("ProRes 4444", true, 0, -1);
            Alone.Tracks.Where(Track => Track.Kind == TrackKind.Audio).ToList().ForEach(Track => Track.Clips.Clear());
            string Output = Path.Combine(Folder, $"{string.Concat(Clip.Name.Split(Path.GetInvalidFileNameChars()))} rendered {DateTime.Now:yyyy-MM-dd HH.mm.ss}.mov");
            try
            {
                await new FfmpegExportService().ExportAsync(Alone, Output, FfmpegExportService.Presets[0], new Progress<double>(), CancellationToken.None);
            }
            catch (Exception Error) when (Error is IOException or InvalidOperationException)
            {
                Status = $"Couldn't render {Clip.Name}: {Error.Message}";
                return;
            }

            MediaAsset Asset = MediaImportService.CreateAssets([Output]).Single();
            EnsureBin("Rendered");
            Asset.Bin = "Rendered";
            await ImportAsync([Asset]);
            MediaAsset Placed = Project.Assets.FirstOrDefault(Item => Item.FilePath == Output) ?? Asset;
            if (!Project.AllClips.Contains(Clip))
            {
                continue;
            }

            Checkpoint(() =>
            {
                Track Lane = TrackOf(Clip);
                TimelineClip Baked = new()
                {
                    Asset = Placed,
                    AssetId = Placed.Id,
                    FilePath = Placed.FilePath,
                    Name = Clip.Name,
                    Kind = MediaKind.Video,
                    Start = Clip.Start,
                    OutPoint = Clip.Duration,
                    Fit = FitMode.Fit,
                    LinkId = Clip.LinkId,
                    Transition = Clip.Transition,
                    TransitionSeconds = Clip.TransitionSeconds,
                    Original = JsonSerializer.Serialize(Clip, ProjectJson.Default.TimelineClip)
                };
                Lane.Clips.Remove(Clip);
                Lane.Clips.Add(Baked);
                Select([Baked], Baked);
            });
            Done++;
        }

        Status = Done == 1 ? $"Rendered {Clips[0].Name} in place. Restore it from the clip menu" : $"Rendered {Done} clips in place";
    }

    public bool CanRestoreOriginal => SelectedClip is { Original.Length: > 0 };

    public void RestoreOriginal()
    {
        List<TimelineClip> Baked = SelectionSet.Where(Clip => Clip.Original.Length > 0 && CanEdit(Clip)).ToList();
        if (Baked.Count == 0)
        {
            Status = "Select a clip that was rendered in place";
            return;
        }

        Dictionary<Guid, MediaAsset> Assets = Project.Assets.ToDictionary(Asset => Asset.Id);
        List<TimelineClip> Restored = [];
        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Baked)
            {
                if (JsonSerializer.Deserialize(Clip.Original, ProjectJson.Default.TimelineClip) is not { } Original)
                {
                    continue;
                }

                Original.Asset = Assets.GetValueOrDefault(Original.AssetId);
                Original.Start = Clip.Start;
                Original.LinkId = Clip.LinkId;
                Track Lane = TrackOf(Clip);
                Lane.Clips.Remove(Clip);
                Lane.Clips.Add(Original);
                Restored.Add(Original);
            }

            Select(Restored, null);
        });
        Status = $"Restored {Restored.Count} clip{(Restored.Count == 1 ? "" : "s")} with their effects";
    }

    public async Task CacheRangeAsync()
    {
        if (!HasRange)
        {
            Status = "Mark a range with I and O to render it into the cache";
            return;
        }

        Cache.Add(Project.RangeIn!.Value, Project.RangeOut!.Value);
        Status = "Rendering the marked range into the cache…";
        await Cache.FillAsync(Project, TimelineVersion, CancellationToken.None);
        Status = "The marked range plays from the cache now";
    }

    public void ClearCache()
    {
        Cache.Clear();
        Status = "Cleared the render cache";
    }

    internal async Task SettleCacheAsync()
    {
        if (!Project.SmartCache)
        {
            return;
        }

        Cache.Settle(FrameSeconds);
        if (!Cache.IsEmpty)
        {
            await Cache.FillAsync(Project, TimelineVersion, CancellationToken.None);
        }
    }
}
