using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sequence.App.Engine;
using Sequence.App.Models;
using Sequence.App.Services;
using Sequence.PluginSdk;

namespace Sequence.App.ViewModels;

public sealed record StillView(GradeStill Still, ImageSource? Picture)
{
    public string Name => Still.Name;
}

public sealed partial class MainViewModel
{
    private GradeStill? ComparedValue;
    private double WipeValue = 0.5;

    public ObservableCollection<StillView> StillViews { get; } = [];

    public bool HasStills => StillViews.Count > 0;

    public GradeStill? Compared
    {
        get => ComparedValue;
        private set
        {
            if (SetField(ref ComparedValue, value))
            {
                OnPropertyChanged(nameof(ComparedPicture));
                OnPropertyChanged(nameof(IsComparing));
            }
        }
    }

    public bool IsComparing => Compared is not null;

    public ImageSource? ComparedPicture => StillViews.FirstOrDefault(View => View.Still == Compared)?.Picture;

    public double Wipe
    {
        get => WipeValue;
        set
        {
            if (SetField(ref WipeValue, Math.Clamp(value, 0, 1)))
            {
                OnPropertyChanged(nameof(WipeX));
            }
        }
    }

    public double WipeX => Wipe * Project.CanvasWidth;

    public static string StillFolder => Path.Combine(Config.DataFolder, "Stills");

    private void RefreshStills()
    {
        if (StillViews.Select(View => View.Still).SequenceEqual(Project.Stills))
        {
            return;
        }

        StillViews.Clear();
        foreach (GradeStill Still in Project.Stills)
        {
            StillViews.Add(new StillView(Still, LoadPicture(Still.ImagePath)));
        }

        if (Compared is not null && !Project.Stills.Contains(Compared))
        {
            Compared = null;
        }

        OnPropertyChanged(nameof(HasStills));
        OnPropertyChanged(nameof(ComparedPicture));
    }

    private static BitmapSource? LoadPicture(string FilePath)
    {
        if (!File.Exists(FilePath))
        {
            return null;
        }

        BitmapImage Image = new();
        Image.BeginInit();
        Image.CacheOption = BitmapCacheOption.OnLoad;
        Image.UriSource = new Uri(FilePath);
        Image.EndInit();
        Image.Freeze();
        return Image;
    }

    private static (double[] Mean, double[] Spread) Statistics(byte[] Bgra, int Stride, int Width, int Height)
    {
        double[] Sum = new double[3];
        double[] Squares = new double[3];
        long Count = 0;
        for (int Y = 0; Y < Height; Y += 2)
        {
            for (int X = 0; X < Width; X += 2)
            {
                int At = Y * Stride + X * 4;
                for (int Channel = 0; Channel < 3; Channel++)
                {
                    double Value = Bgra[At + 2 - Channel] / 255.0;
                    Sum[Channel] += Value;
                    Squares[Channel] += Value * Value;
                }

                Count++;
            }
        }

        double[] Mean = Sum.Select(Total => Total / Math.Max(1, Count)).ToArray();
        return (Mean, Squares.Select((Total, Channel) => Math.Sqrt(Math.Max(1e-6, Total / Math.Max(1, Count) - Mean[Channel] * Mean[Channel]))).ToArray());
    }

    private static async Task<byte[]> RenderFrameAsync(ProjectState Project, double Time)
    {
        Dictionary<TimelineClip, GpuFrame?> Texts = await FfmpegExportService.TextImagesAsync(Project);
        try
        {
            return await Task.Run(() =>
            {
                using OffscreenRenderer Renderer = new(Project, Texts);
                return Renderer.RenderOne(Time);
            });
        }
        finally
        {
            foreach (GpuFrame? Text in Texts.Values)
            {
                Text?.Dispose();
            }
        }
    }

    public async Task GrabStillAsync()
    {
        if (IsTimelineEmpty)
        {
            Status = "Put something on the timeline to grab a still of it";
            return;
        }

        double Time = PlayheadSeconds;
        ProjectState Scene = Project;
        TimelineClip? Graded = SelectedClip is { IsVisual: true } Picked && Picked.Start <= Time && Picked.End > Time ? Picked
            : Project.Tracks.Where(Track => Track.Kind == TrackKind.Video && !Track.Mute).Select(Track => ClipAt(Track, Time)).FirstOrDefault(Clip => Clip is { IsVisual: true });
        GradeStill Still = new()
        {
            Name = $"{Project.Stills.Count + 1}  {Graded?.Name ?? "Still"}",
            Grade = Graded?.Effects.Where(Effect => Effect.Kind is "Color" or "Lut").Select(Effect => Effect.Copy()).ToList() ?? []
        };
        Directory.CreateDirectory(StillFolder);
        Still.ImagePath = Path.Combine(StillFolder, $"{Still.Id:N}.png");
        int Width = Scene.CanvasWidth + (Scene.CanvasWidth & 1);
        int Height = Scene.CanvasHeight + (Scene.CanvasHeight & 1);
        byte[] Pixels = await RenderFrameAsync(Scene, Time);
        BitmapSource Full = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, Pixels, Width * 4);
        double Scale = Math.Min(1, Config.StillWidth / (double)Width);
        PngBitmapEncoder Encoder = new();
        Encoder.Frames.Add(BitmapFrame.Create(new TransformedBitmap(Full, new ScaleTransform(Scale, Scale))));
        using (FileStream Output = File.Create(Still.ImagePath))
        {
            Encoder.Save(Output);
        }

        Checkpoint(() => Project.Stills.Add(Still));
        RefreshStills();
        Status = $"Grabbed still {Project.Stills.Count}";
    }

    public void ApplyStill(GradeStill Still)
    {
        List<TimelineClip> Clips = SelectionSet.Where(Clip => CanEdit(Clip) && (Clip.IsVisual || Clip.Kind == MediaKind.Text)).ToList();
        if (Clips.Count == 0 || Still.Grade.Count == 0)
        {
            Status = Still.Grade.Count == 0 ? "That still has no grade to copy" : "Select the clips to give this grade";
            return;
        }

        Checkpoint(() =>
        {
            foreach (TimelineClip Clip in Clips)
            {
                int At = Clip.Effects.ToList().FindIndex(Effect => Effect.Kind is "Color" or "Lut");
                foreach (ClipEffect Old in Clip.Effects.Where(Effect => Effect.Kind is "Color" or "Lut").ToList())
                {
                    Clip.Effects.Remove(Old);
                }

                foreach (ClipEffect Grade in Still.Grade.AsEnumerable().Reverse())
                {
                    ClipEffect Copy = Grade.Copy();
                    Copy.Id = Guid.NewGuid();
                    Copy.LinkId = Guid.Empty;
                    Clip.Effects.Insert(Math.Max(0, At), Copy);
                }

                Clip.NotifyLook();
            }
        });
        RebuildLook();
        Status = $"Gave {Clips.Count} clip{(Clips.Count == 1 ? "" : "s")} the grade from {Still.Name}";
    }

    public void DeleteStill(GradeStill Still)
    {
        Checkpoint(() => Project.Stills.Remove(Still));
        RefreshStills();
    }

    public void CompareStill(GradeStill Still)
    {
        Compared = Compared == Still ? null : Still;
        Status = Compared is null ? "Stopped comparing" : "Comparing: the still is on the left of the line. Drag the slider to move it";
    }

    public async Task MatchStillAsync(GradeStill Still)
    {
        if (SelectedClip is not { IsVisual: true } Clip || !CanEdit(Clip) || LoadPicture(Still.ImagePath) is not { } Target)
        {
            Status = "Select a clip to match to this still";
            return;
        }

        double Local = Math.Clamp(PlayheadSeconds - Clip.Start, 0, Math.Max(0, Clip.Duration - FrameSeconds));
        ProjectState Alone = ProjectService.IsolateClips(Project, [Clip]);
        foreach (ClipEffect Effect in Alone.EveryClip.SelectMany(Item => Item.Effects).Where(Effect => Effect.Kind is "Color" or "Lut"))
        {
            Effect.Enabled = false;
        }

        int Width = Alone.CanvasWidth + (Alone.CanvasWidth & 1);
        int Height = Alone.CanvasHeight + (Alone.CanvasHeight & 1);
        byte[] Source = await RenderFrameAsync(Alone, Local);
        FormatConvertedBitmap Wanted = new(Target, PixelFormats.Bgra32, null, 0);
        byte[] Goal = new byte[Wanted.PixelWidth * Wanted.PixelHeight * 4];
        Wanted.CopyPixels(Goal, Wanted.PixelWidth * 4, 0);
        (double[] FromMean, double[] FromSpread) = Statistics(Source, Width * 4, Width, Height);
        (double[] ToMean, double[] ToSpread) = Statistics(Goal, Wanted.PixelWidth * 4, Wanted.PixelWidth, Wanted.PixelHeight);
        string[] Channels = ["Red", "Green", "Blue"];
        Checkpoint(() =>
        {
            ClipEffect Grade = Clip.Effects.FirstOrDefault(Effect => Effect.Kind == "Color") ?? new ClipEffect { Kind = "Color" };
            if (!Clip.Effects.Contains(Grade))
            {
                Clip.Effects.Insert(0, Grade);
            }

            foreach (string Name in new[] { "Exposure", "Temperature", "Tint", "Lift", "Gamma", "Gain" }.Concat(Channels.Select(Channel => $"Gamma{Channel}")))
            {
                Grade.Values.Remove(Name);
            }

            for (int Channel = 0; Channel < 3; Channel++)
            {
                double Slope = ToSpread[Channel] / FromSpread[Channel];
                double Offset = ToMean[Channel] - Slope * FromMean[Channel];
                double Lift = Math.Clamp(Offset, -0.5, 0.5);
                Grade.Values[$"Lift{Channels[Channel]}"] = Lift;
                Grade.Values[$"Gain{Channels[Channel]}"] = Math.Clamp(Slope / Math.Max(0.05, 1 - Lift) - 1, -0.5, 0.5);
            }

            Grade.Enabled = true;
            Clip.NotifyLook();
        });
        RebuildLook();
        Status = $"Matched {Clip.Name} to {Still.Name}";
    }

    public IReadOnlyList<IMaskModel> MaskModelChoices => MaskStore.Models;

    public ClipMask? PickingSubject { get; private set; }

    public void AddModelMask(string Model)
    {
        if (SelectedClip is not { } Clip || !CanEdit(Clip) || Clip.Kind is not (MediaKind.Video or MediaKind.Image))
        {
            Status = "Select a video clip or image to mask an object in it";
            return;
        }

        ClipMask Mask = new() { Name = MaskStore.Models.FirstOrDefault(Item => Item.Id == Model)?.DisplayName ?? "Object", Model = Model, Feather = 2 };
        EditLook(Clip, () => Clip.Masks.Add(Mask));
        PickSubject(Mask);
    }

    public void PickSubject(ClipMask Mask)
    {
        PickingSubject = Mask;
        OnPropertyChanged(nameof(PickingSubject));
        Status = "Click what you want to mask in the viewer";
    }

    public async Task PickSubjectAtAsync(double X, double Y)
    {
        if (PickingSubject is not { } Mask || SelectedClip is not { } Clip || !Clip.Masks.Contains(Mask))
        {
            PickingSubject = null;
            return;
        }

        PickingSubject = null;
        OnPropertyChanged(nameof(PickingSubject));
        double Local = Math.Clamp(PlayheadSeconds - Clip.Start, 0, Clip.Duration);
        double Source = Clip.SourceTimeAt(Local);
        (System.Windows.Rect Area, _) = RenderPlan.Placement(Clip, Local, Source, Project.CanvasWidth, Project.CanvasHeight);
        SetMask(Mask, Item =>
        {
            Item.HintX = Math.Clamp((X - Area.X) / Math.Max(1, Area.Width), 0, 1);
            Item.HintY = Math.Clamp((Y - Area.Y) / Math.Max(1, Area.Height), 0, 1);
            Item.HintTime = Clip.Kind == MediaKind.Image ? 0 : Source;
        });
        await AnalyseMaskAsync(Mask);
    }

    public async Task AnalyseMaskAsync(ClipMask Mask)
    {
        if (SelectedClip is not { } Clip || !Clip.Masks.Contains(Mask))
        {
            return;
        }

        MaskView? View = MaskViews.FirstOrDefault(Item => Item.Mask == Mask);
        try
        {
            await MaskStore.AnalyseAsync(Clip, Mask, new Progress<double>(Done =>
            {
                View?.Report($"Working through the frames · {Done:0%}");
                Status = $"Masking {Clip.Name} · {Done:0%}";
            }), CancellationToken.None);
            View?.Report("");
            Clip.NotifyLook();
            NotifyTimelineChanged();
            Status = $"Masked {Clip.Name}. Change the colour range and analyse again if it missed anything";
        }
        catch (Exception Error) when (Error is InvalidOperationException or IOException)
        {
            View?.Report(Error.Message);
            Status = Error.Message;
        }
    }
}
