using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using Sequence.App.Engine;
using Sequence.App.Models;

namespace Sequence.App.Services;

public sealed record CacheBand(double X, double Width, bool Ready);

internal sealed class RenderCache
{
    private sealed record Entry(double Start, double End, string FilePath, TimelineClip Clip);

    private readonly List<(double Start, double End)> Ranges = [];
    private readonly List<double> Heavy = [];
    private readonly HashSet<string> Rendering = [];
    private Entry[] Ready = [];
    private (double Start, double End, string Signature)[] Wanted = [];
    private int ReadyVersion = -1;
    private ProjectState? ReadyProject;

    public static string Folder => Path.Combine(Config.DataFolder, "RenderCache");

    public bool IsEmpty => Ranges.Count == 0;

    public event Action? Changed;

    public List<Layer>? Swap(ProjectState Project, int Version, double Time)
    {
        if (Ranges.Count == 0)
        {
            return null;
        }

        Revalidate(Project, Version);
        foreach (Entry Item in Ready)
        {
            if (Time >= Item.Start && Time < Item.End)
            {
                return [new Layer(Item.Clip, Time - Item.Start, new Rect(0, 0, Project.CanvasWidth, Project.CanvasHeight), 1, null)];
            }
        }

        return null;
    }

    public IReadOnlyList<(double Start, double End, bool Ready)> Bands(ProjectState Project, int Version)
    {
        if (Ranges.Count == 0)
        {
            return [];
        }

        Revalidate(Project, Version);
        return Wanted.Select(Item => (Item.Start, Item.End, Ready.Any(Done => Done.Start == Item.Start && Done.End == Item.End))).ToList();
    }

    public void NoteHeavy(double Time)
    {
        lock (Heavy)
        {
            if (Heavy.Count < 100_000)
            {
                Heavy.Add(Time);
            }
        }
    }

    public void Add(double Start, double End)
    {
        if (End - Start >= Config.MinimumClipSeconds && !Ranges.Any(Range => Range.Start <= Start && Range.End >= End))
        {
            Ranges.RemoveAll(Range => Range.Start >= Start && Range.End <= End);
            Ranges.Add((Start, End));
            ReadyVersion = -1;
            Changed?.Invoke();
        }
    }

    public void Settle(double FrameSeconds)
    {
        List<double> Times;
        lock (Heavy)
        {
            Times = [.. Heavy.Order()];
            Heavy.Clear();
        }

        double Pad = Config.CacheSegmentPadFrames * FrameSeconds;
        for (int Index = 0; Index < Times.Count;)
        {
            double Start = Times[Index];
            double End = Start;
            while (++Index < Times.Count && Times[Index] - End < 1)
            {
                End = Times[Index];
            }

            Add(Math.Max(0, Start - Pad), End + Pad);
        }
    }

    public void Clear()
    {
        Ranges.Clear();
        Ready = [];
        Wanted = [];
        ReadyVersion = -1;
        try
        {
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, true);
            }
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }

        Changed?.Invoke();
    }

    public async Task FillAsync(ProjectState Project, int Version, CancellationToken Cancellation)
    {
        Revalidate(Project, Version);
        foreach ((double Start, double End, string Signature) in Wanted.Where(Item => !Ready.Any(Done => Done.Start == Item.Start && Done.End == Item.End)).ToList())
        {
            string Target = Path.Combine(Folder, $"{Signature}.mp4");
            if (File.Exists(Target) || !Rendering.Add(Signature))
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(Folder);
                ProjectState Piece = ProjectService.CropToRange(Project, Start, End);
                foreach (Track Track in Piece.Tracks.Where(Track => Track.Kind == TrackKind.Audio))
                {
                    Track.Clips.Clear();
                }

                (Piece.VideoCodec, Piece.LoudnessTarget, Piece.ExportFrameRate) = ("H.264", -1, 0);
                string Partial = Path.Combine(Folder, $"{Signature}.part.mp4");
                await new FfmpegExportService().ExportAsync(Piece, Partial, FfmpegExportService.Presets[3], new Progress<double>(), Cancellation);
                File.Move(Partial, Target, true);
            }
            catch (Exception Error) when (Error is IOException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"Render cache skipped {Start:0.00}-{End:0.00}: {Error.Message}");
            }
            finally
            {
                Rendering.Remove(Signature);
            }

            ReadyVersion = -1;
            Changed?.Invoke();
        }
    }

    private void Revalidate(ProjectState Project, int Version)
    {
        if (Version == ReadyVersion && Project == ReadyProject)
        {
            return;
        }

        (ReadyVersion, ReadyProject) = (Version, Project);
        Wanted = Ranges.Select(Range => (Range.Start, Range.End, Signature(Project, Range.Start, Range.End))).ToArray();
        Ready = Wanted.Where(Item => File.Exists(Path.Combine(Folder, $"{Item.Signature}.mp4")))
            .Select(Item =>
            {
                string FilePath = Path.Combine(Folder, $"{Item.Signature}.mp4");
                MediaAsset Asset = new() { FilePath = FilePath, Kind = MediaKind.Video, Width = Project.CanvasWidth, Height = Project.CanvasHeight, FramesPerSecond = Project.FramesPerSecond, Duration = Item.End - Item.Start };
                return new Entry(Item.Start, Item.End, FilePath, new TimelineClip { Asset = Asset, FilePath = FilePath, Kind = MediaKind.Video, OutPoint = Item.End - Item.Start, Fit = FitMode.Fit });
            }).ToArray();
    }

    public static string Signature(ProjectState Project, double Start, double End)
    {
        StringBuilder Text = new($"{Project.CanvasWidth}x{Project.CanvasHeight}@{Project.FramesPerSecond}|{Project.ColorSpace}|{Start:0.######}-{End:0.######}|");
        List<TimelineClip> Inside = [];
        foreach (Track Track in Project.Tracks.Where(Track => Track.Kind == TrackKind.Video))
        {
            Text.Append(Track.Mute ? "M|" : "T|");
            foreach (TimelineClip Clip in Track.Clips.Where(Clip => Clip.Start < End + Config.MaximumTransitionSeconds && Clip.End > Start - Config.MaximumTransitionSeconds).OrderBy(Clip => Clip.Start))
            {
                Text.Append(JsonSerializer.Serialize(Clip, ProjectJson.Default.TimelineClip)).Append('|');
                Inside.Add(Clip);
            }
        }

        foreach (Guid Nested in Inside.Where(Clip => Clip.Kind == MediaKind.Sequence).Select(Clip => Clip.SequenceId).Distinct())
        {
            if (Project.TracksOf(Nested) is { } Tracks)
            {
                Text.Append(JsonSerializer.Serialize(Tracks.SelectMany(Track => Track.Clips).ToList(), ProjectJson.Default.ListTimelineClip));
            }
        }

        if (Inside.Any(Clip => Clip.ParentId != Guid.Empty || Clip.Expressions.Count > 0))
        {
            Text.Append(ProjectService.Snapshot(Project));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Text.ToString())))[..32];
    }
}
