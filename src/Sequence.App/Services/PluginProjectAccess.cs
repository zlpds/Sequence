using System.Reflection;
using System.Windows.Threading;
using Sequence.App.Models;
using Sequence.App.ViewModels;
using Sequence.PluginSdk;

namespace Sequence.App.Services;

internal sealed class PluginProjectAccess(MainViewModel Editor) : IProjectAccess
{
    private static readonly IReadOnlyDictionary<string, PropertyInfo> Properties = new[]
    {
        "Volume", "FadeInSeconds", "FadeOutSeconds", "CrossfadeSeconds", "TransitionSeconds", "Zoom", "FocalX", "FocalY",
        "PositionX", "PositionY", "FontSize", "TextOpacity", "LowEq", "MidEq", "HighEq", "Room"
    }.ToDictionary(Name => Name, Name => typeof(TimelineClip).GetProperty(Name)!, StringComparer.OrdinalIgnoreCase);

    private readonly Dispatcher Ui = Dispatcher.CurrentDispatcher;

    private MainViewModel Editor { get; } = Editor;

    public ProjectSnapshot Read() => Ui.CheckAccess() ? Snapshot() : Ui.Invoke(Snapshot);

    public void Edit(string Description, Action<IProjectEditor> Changes)
    {
        if (!Ui.CheckAccess())
        {
            Ui.Invoke(() => Edit(Description, Changes));
            return;
        }

        Editor.ApplyEdit(() => Changes(new Session(this)));
        Editor.Status = Description;
    }

    private ProjectSnapshot Snapshot()
    {
        ProjectState Project = Editor.Project;
        return new ProjectSnapshot(
            Project.ProjectName,
            Project.CanvasWidth,
            Project.CanvasHeight,
            Project.FramesPerSecond,
            Project.Duration,
            Editor.PlayheadSeconds,
            Project.RangeIn,
            Project.RangeOut,
            Project.Tracks.Select((Track, Index) => new TrackSnapshot(Index, Track.Name, Track.Kind.ToString(), Track.Locked, Track.Mute,
                Track.Clips.OrderBy(Clip => Clip.Start).Select(Describe).ToList())).ToList(),
            Project.Markers.OrderBy(Marker => Marker.Time).Select(Marker => new MarkerSnapshot(Marker.Id.ToString(), Marker.Time, Marker.Name)).ToList(),
            Project.Assets.Select(Asset => new AssetSnapshot(Asset.Id.ToString(), Asset.Name, Asset.FilePath, Asset.Kind.ToString(), Asset.Duration, Asset.HasAudio)).ToList());
    }

    private static ClipSnapshot Describe(TimelineClip Clip) => new(
        Clip.Id.ToString(),
        Clip.Name,
        Clip.Kind.ToString(),
        Clip.AssetId.ToString(),
        Clip.FilePath,
        Clip.Start,
        Clip.InPoint,
        Clip.OutPoint,
        Clip.Text,
        Clip.IsLinked ? Clip.LinkId.ToString() : "",
        Properties.ToDictionary(Pair => Pair.Key, Pair => (double)Pair.Value.GetValue(Clip)!),
        Clip.Keyframes.Select(Key => new KeyframeSnapshot(Key.Time, Key.X, Key.Y)).ToList())
    {
        Animation = Clip.Animation.OrderBy(Key => Key.Property).ThenBy(Key => Key.Time).Select(Key => new PropertyKeySnapshot(Key.Property, Key.Time, Key.Value, Key.Easing.ToString())).ToList(),
        Effects = Clip.Effects.Select(Effect => new EffectSnapshot(Effect.Id.ToString("N"), Effect.Kind.StartsWith("plugin:", StringComparison.Ordinal) ? Effect.Kind[7..] : Effect.Kind, Effect.Enabled,
            Effect.Definition?.Parameters.ToDictionary(Parameter => Parameter.Name, Parameter => Effect.Value(Parameter.Name)) ?? new Dictionary<string, double>())).ToList()
    };

    private sealed class Session(PluginProjectAccess Owner) : IProjectEditor
    {
        private MainViewModel Editor => Owner.Editor;
        private ProjectState Project => Editor.Project;

        public ProjectSnapshot Current => Owner.Snapshot();

        public int AddTrack(string Kind)
        {
            Track Created = Editor.AddTrack(Enum.Parse<TrackKind>(Kind, true));
            return Project.Tracks.IndexOf(Created);
        }

        public string AddClip(ClipRequest Request)
        {
            Track Target = TrackAt(Request.TrackIndex);
            MediaAsset Asset = Project.Assets.FirstOrDefault(Item => Item.Id.ToString() == Request.AssetId)
                ?? throw new ArgumentException($"There's no media with id {Request.AssetId} in this project.");
            if ((Asset.Kind == MediaKind.Audio) != (Target.Kind == TrackKind.Audio))
            {
                throw new ArgumentException($"{Asset.Name} can't go on {Target.Name}.");
            }

            CheckTiming(Request.Start, Request.InPoint, Request.OutPoint, Asset);
            return Editor.PlaceClip(Asset, Target, Request.Start, Request.InPoint, Request.OutPoint, Request.WithLinkedAudio).Id.ToString();
        }

        public string AddText(int TrackIndex, double Start, double Duration, string Text)
        {
            Track Target = TrackAt(TrackIndex);
            if (Target.Kind != TrackKind.Video)
            {
                throw new ArgumentException("Text goes on a video track.");
            }

            CheckTiming(Start, 0, Duration, null);
            TimelineClip Clip = new() { Kind = MediaKind.Text, Name = "Text", Text = Text, Start = Start, OutPoint = Duration };
            MainViewModel.PlaceOn(Target, Clip);
            return Clip.Id.ToString();
        }

        public void RemoveClip(string ClipId)
        {
            TimelineClip Clip = ClipWith(ClipId);
            Project.Tracks.First(Track => Track.Clips.Contains(Clip)).Clips.Remove(Clip);
        }

        public void MoveClip(string ClipId, double Start)
        {
            TimelineClip Clip = ClipWith(ClipId);
            CheckTiming(Start, Clip.InPoint, Clip.OutPoint, null);
            Clip.Start = Start;
            MainViewModel.PlaceOn(Project.Tracks.First(Track => Track.Clips.Contains(Clip)), Clip);
        }

        public void TrimClip(string ClipId, double InPoint, double OutPoint)
        {
            TimelineClip Clip = ClipWith(ClipId);
            CheckTiming(Clip.Start, InPoint, OutPoint, Clip.Kind is MediaKind.Video or MediaKind.Audio ? Clip.Asset : null);
            Clip.InPoint = InPoint;
            Clip.OutPoint = OutPoint;
        }

        public void SetClipProperty(string ClipId, string Property, double Value)
        {
            if (!Properties.TryGetValue(Property, out PropertyInfo? Info))
            {
                throw new ArgumentException($"Clips have no editable property called {Property}. Use one of: {string.Join(", ", Properties.Keys)}.");
            }

            if (!double.IsFinite(Value))
            {
                throw new ArgumentException($"{Property} needs a finite number.");
            }

            Info.SetValue(ClipWith(ClipId), Value);
        }

        public void SetClipText(string ClipId, string Text)
        {
            TimelineClip Clip = ClipWith(ClipId);
            if (Clip.Kind != MediaKind.Text)
            {
                throw new ArgumentException($"{Clip.Name} isn't a text clip.");
            }

            Clip.Text = Text;
        }

        public void AddFocusKeyframe(string ClipId, double SourceTime, double X, double Y)
        {
            TimelineClip Clip = ClipWith(ClipId);
            if (X is < 0 or > 1 || Y is < 0 or > 1)
            {
                throw new ArgumentException("Focus points run from 0 to 1 across the frame.");
            }

            int Index = Clip.Keyframes.TakeWhile(Key => Key.Time < SourceTime).Count();
            Clip.Keyframes.Insert(Index, new FocalKeyframe(SourceTime, X, Y));
        }

        public string AddMarker(double Time, string Name)
        {
            CheckTiming(Time, 0, 0, null);
            TimelineMarker Marker = new() { Time = Time, Name = Name, Color = Config.MarkerColors[Project.Markers.Count % Config.MarkerColors.Count] };
            Project.Markers.Add(Marker);
            return Marker.Id.ToString();
        }

        public void RemoveMarker(string MarkerId)
        {
            Project.Markers.Remove(Project.Markers.FirstOrDefault(Marker => Marker.Id.ToString() == MarkerId)
                ?? throw new ArgumentException($"There's no marker with id {MarkerId}."));
        }

        public void SetRange(double? In, double? Out)
        {
            if (In is { } Start && Out is { } End && End <= Start)
            {
                throw new ArgumentException("The range has to end after it starts.");
            }

            Project.RangeIn = In;
            Project.RangeOut = Out;
        }

        public void SetPlayhead(double Seconds) => Editor.PlayheadSeconds = Math.Max(0, Seconds);

        public void AddKeyframe(string ClipId, string Property, double Time, double Value, string Easing = "Smooth")
        {
            TimelineClip Clip = ClipWith(ClipId);
            if (!TimelineClip.IsScoped(Property) && typeof(TimelineClip).GetProperty(Property)?.PropertyType != typeof(double))
            {
                throw new ArgumentException($"{Property} isn't a setting that can be animated.");
            }

            if (!Enum.TryParse(Easing, true, out KeyEasing Shape))
            {
                throw new ArgumentException($"Easing can be {string.Join(", ", Enum.GetNames<KeyEasing>())}, not {Easing}.");
            }

            CheckTiming(Time, 0, 0, null);
            foreach (PropertyKeyframe Clash in Clip.Animation.Where(Key => Key.Property == Property && Math.Abs(Key.Time - Time) < 1e-6).ToList())
            {
                Clip.Animation.Remove(Clash);
            }

            Clip.Animation.Add(new PropertyKeyframe(Property, Time, Value, Shape));
        }

        public void ClearKeyframes(string ClipId, string Property)
        {
            TimelineClip Clip = ClipWith(ClipId);
            foreach (PropertyKeyframe Key in Clip.Animation.Where(Key => Key.Property == Property).ToList())
            {
                Clip.Animation.Remove(Key);
            }
        }

        public string AddEffect(string ClipId, string EffectId)
        {
            TimelineClip Clip = ClipWith(ClipId);
            string Kind = EffectCatalog.Find(EffectId) is not null ? EffectId : EffectCatalog.Find($"plugin:{EffectId}") is not null ? $"plugin:{EffectId}"
                : throw new ArgumentException($"There's no effect called {EffectId}.");
            ClipEffect Effect = new() { Kind = Kind };
            Clip.Effects.Add(Effect);
            Clip.NotifyLook();
            return Effect.Id.ToString("N");
        }

        public void SetEffectValue(string ClipId, string EffectInstanceId, string Parameter, double Value)
        {
            TimelineClip Clip = ClipWith(ClipId);
            ClipEffect Effect = Clip.Effects.FirstOrDefault(Item => Item.Id.ToString("N") == EffectInstanceId) ?? throw new ArgumentException($"There's no effect {EffectInstanceId} on {Clip.Name}.");
            if (Effect.Definition?.Parameter(Parameter) is null)
            {
                throw new ArgumentException($"{Effect.Definition?.Name ?? Effect.Kind} has no setting called {Parameter}.");
            }

            Clip.Set(Effect.Key(Parameter), Value);
        }

        private Track TrackAt(int Index) => Index >= 0 && Index < Project.Tracks.Count
            ? Project.Tracks[Index]
            : throw new ArgumentException($"There's no track {Index}. This project has {Project.Tracks.Count}.");

        private TimelineClip ClipWith(string ClipId) => Project.AllClips.FirstOrDefault(Clip => Clip.Id.ToString() == ClipId)
            ?? throw new ArgumentException($"There's no clip with id {ClipId}.");

        private static void CheckTiming(double Start, double InPoint, double OutPoint, MediaAsset? Asset)
        {
            if (!double.IsFinite(Start) || !double.IsFinite(InPoint) || !double.IsFinite(OutPoint) || Start < 0 || InPoint < 0 || OutPoint < InPoint)
            {
                throw new ArgumentException("Times have to be finite, not negative, and end after they start.");
            }

            if (Asset is { Duration: > 0 } && OutPoint > Asset.Duration + Config.EditPointTolerance)
            {
                throw new ArgumentException($"{Asset.Name} is only {Asset.Duration:0.###} seconds long.");
            }
        }
    }
}
