using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sequence.App.Models;

namespace Sequence.App.Services;

public enum RenderState
{
    Queued,
    Rendering,
    Paused,
    Done,
    Failed,
    Cancelled
}

public sealed class RenderJob : ObservableObject
{
    private RenderState StateValue;
    private double ProgressValue;
    private string MessageValue = "";

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public string? AudioCopyPath { get; set; }
    public string PresetName { get; set; } = "";
    public string ProjectJson { get; set; } = "";

    public RenderState State
    {
        get => StateValue;
        set
        {
            if (SetField(ref StateValue, value))
            {
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(IsFinished));
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    public double Progress
    {
        get => ProgressValue;
        set
        {
            if (SetField(ref ProgressValue, value))
            {
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    public string Message
    {
        get => MessageValue;
        set
        {
            if (SetField(ref MessageValue, value))
            {
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    [JsonIgnore]
    public bool IsActive => State is RenderState.Queued or RenderState.Rendering or RenderState.Paused;

    [JsonIgnore]
    public bool IsFinished => !IsActive;

    [JsonIgnore]
    public string FileName => Path.GetFileName(OutputPath);

    [JsonIgnore]
    public string Summary => State switch
    {
        RenderState.Rendering => $"{Progress:P0} · {Message}",
        RenderState.Paused => $"Paused at {Progress:P0}",
        RenderState.Queued => Message.Length > 0 ? Message : "Waiting",
        RenderState.Done => "Done",
        RenderState.Cancelled => "Cancelled",
        _ => Message
    };

    [JsonIgnore]
    internal ExportControl Control { get; } = new();

    [JsonIgnore]
    internal CancellationTokenSource? Cancellation { get; set; }
}

public sealed class RenderQueue
{
    private readonly string FilePath;
    private bool Running;

    public RenderQueue(string? DataFolder = null)
    {
        FilePath = Path.Combine(DataFolder ?? Config.DataFolder, "render-queue.json");
        foreach (RenderJob Job in Load())
        {
            if (Job.State is RenderState.Rendering or RenderState.Queued)
            {
                Job.State = RenderState.Queued;
                Job.Progress = 0;
                Job.Message = "Starting over after Sequence closed";
            }

            Jobs.Add(Job);
        }
    }

    public event Action? Changed;

    public ObservableCollection<RenderJob> Jobs { get; } = [];

    public RenderJob? Active => Jobs.FirstOrDefault(Job => Job.State is RenderState.Rendering or RenderState.Paused);

    public bool HasWork => Jobs.Any(Job => Job.IsActive);

    public RenderJob Add(ProjectState Project, string OutputPath, ExportPreset Preset, string? AudioCopyPath, string? Name = null)
    {
        RenderJob Job = new()
        {
            Name = Name ?? Project.ProjectName,
            OutputPath = OutputPath,
            AudioCopyPath = AudioCopyPath,
            PresetName = Preset.Name,
            ProjectJson = ProjectService.Serialize(Project)
        };
        Jobs.Add(Job);
        Save();
        Start();
        return Job;
    }

    public void Start()
    {
        if (!Running)
        {
            _ = RunAsync();
        }
    }

    public void Pause(RenderJob Job)
    {
        if (Job.State == RenderState.Rendering)
        {
            Job.Control.Paused = true;
            Job.State = RenderState.Paused;
            Save();
        }
    }

    public void Resume(RenderJob Job)
    {
        if (Job.State == RenderState.Paused)
        {
            Job.State = Job.Cancellation is null ? RenderState.Queued : RenderState.Rendering;
            Job.Control.Paused = false;
            Save();
            Start();
        }
    }

    public void Cancel(RenderJob Job)
    {
        if (Job.Cancellation is { } Running)
        {
            Job.Control.Paused = false;
            Running.Cancel();
        }
        else if (Job.IsActive)
        {
            Job.State = RenderState.Cancelled;
            Save();
        }
    }

    public void Remove(RenderJob Job)
    {
        Cancel(Job);
        Jobs.Remove(Job);
        Save();
    }

    public void ClearFinished()
    {
        foreach (RenderJob Job in Jobs.Where(Job => Job.IsFinished).ToList())
        {
            Jobs.Remove(Job);
        }

        Save();
    }

    public async Task WhenIdleAsync()
    {
        while (Running || Jobs.Any(Job => Job.State is RenderState.Queued or RenderState.Rendering))
        {
            await Task.Delay(100);
        }
    }

    private async Task RunAsync()
    {
        Running = true;
        try
        {
            while (Jobs.FirstOrDefault(Job => Job.State == RenderState.Queued) is { } Job)
            {
                await RenderAsync(Job);
            }
        }
        finally
        {
            Running = false;
            Changed?.Invoke();
        }
    }

    private async Task RenderAsync(RenderJob Job)
    {
        Job.State = RenderState.Rendering;
        Job.Progress = 0;
        Job.Message = "Starting";
        Job.Cancellation = new CancellationTokenSource();
        Save();
        Changed?.Invoke();
        FfmpegExportService Exporter = new();
        try
        {
            ProjectState Project = ProjectService.Relink(ProjectService.Deserialize(Job.ProjectJson));
            ExportPreset Preset = FfmpegExportService.Presets.FirstOrDefault(Preset => Preset.Name == Job.PresetName) ?? FfmpegExportService.Presets[1];
            Stopwatch Clock = Stopwatch.StartNew();
            Progress<double> Progress = new(Value =>
            {
                Job.Progress = Value;
                double Speed = Value * Project.Duration / Math.Max(0.001, Clock.Elapsed.TotalSeconds);
                Job.Message = Value > 0.02 && Clock.Elapsed.TotalSeconds > 1 ? $"{Exporter.ActiveEncoderName} · {Speed:0.0}× real time" : Exporter.ActiveEncoderName;
                Changed?.Invoke();
            });
            await Exporter.ExportAsync(Project, Job.OutputPath, Preset, Progress, Job.Cancellation.Token, Job.AudioCopyPath, Job.Control);
            Job.Progress = 1;
            Job.State = RenderState.Done;
        }
        catch (OperationCanceledException)
        {
            Job.State = RenderState.Cancelled;
        }
        catch (Exception Error)
        {
            Job.Message = Error.Message.Split(Environment.NewLine)[0];
            Job.State = RenderState.Failed;
        }
        finally
        {
            Job.Cancellation.Dispose();
            Job.Cancellation = null;
            Save();
            Changed?.Invoke();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Jobs.ToList()));
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private List<RenderJob> Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<RenderJob>>(File.ReadAllText(FilePath)) ?? [] : [];
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}
