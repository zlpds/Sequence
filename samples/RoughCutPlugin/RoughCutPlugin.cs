using Sequence.PluginSdk;

namespace RoughCutPlugin;

public sealed class RoughCut : ISequencePlugin, IEditorCommand
{
    private const double SecondsBefore = 2;
    private const double SecondsAfter = 3;
    private const double Gap = 1;
    private IPluginHost? Host;

    public string Name => "Rough cut from markers";
    public Version Version => new(1, 0);
    public string Author => "Sequence";
    public string Description => "Builds a rough cut from a few seconds around every marker.";
    public Version MinimumApiVersion => new(1, 3);

    public string Id => "sequence.samples.rough-cut";
    public string DisplayName => "Rough cut from markers";
    public string Category => "Edit";

    public void Initialize(IPluginHost Host)
    {
        this.Host = Host;
        Host.RegisterCommand(this);
    }

    public bool CanExecute(IReadOnlyDictionary<string, string> Context) => Host?.Project.Read().Markers.Count > 0;

    public Task ExecuteAsync(IReadOnlyDictionary<string, string> Context, CancellationToken CancellationToken)
    {
        IProjectAccess Project = Host!.Project;
        ProjectSnapshot Snapshot = Project.Read();
        List<(string AssetId, double In, double Out)> Pieces = [];
        foreach (MarkerSnapshot Marker in Snapshot.Markers)
        {
            ClipSnapshot? Clip = Snapshot.Tracks
                .Where(Track => Track.Kind == "Video" && !Track.Muted)
                .SelectMany(Track => Track.Clips)
                .FirstOrDefault(Clip => Clip.Kind == "Video" && Clip.Start <= Marker.Time && Marker.Time < Clip.End);
            if (Clip is null)
            {
                continue;
            }

            double Source = Clip.InPoint + Marker.Time - Clip.Start;
            double In = Math.Max(Clip.InPoint, Source - SecondsBefore);
            double Out = Math.Min(Clip.OutPoint, Source + SecondsAfter);
            if (Pieces.Count > 0 && Pieces[^1].AssetId == Clip.AssetId && In <= Pieces[^1].Out && Out >= Pieces[^1].In)
            {
                Pieces[^1] = (Clip.AssetId, Math.Min(In, Pieces[^1].In), Math.Max(Out, Pieces[^1].Out));
            }
            else
            {
                Pieces.Add((Clip.AssetId, In, Out));
            }
        }

        if (Pieces.Count == 0)
        {
            Host.WriteLog("None of the markers sit over a video clip, so there's nothing to cut.");
            return Task.CompletedTask;
        }

        Project.Edit($"Built a rough cut from {Snapshot.Markers.Count} markers", Editor =>
        {
            int Track = Editor.AddTrack("Video");
            double At = Snapshot.Duration + Gap;
            Editor.AddMarker(At, "Rough cut");
            foreach ((string AssetId, double In, double Out) in Pieces)
            {
                Editor.AddClip(new ClipRequest(Track, AssetId, At, In, Out));
                At += Out - In;
            }

            Editor.SetPlayhead(Snapshot.Duration + Gap);
        });
        return Task.CompletedTask;
    }
}
