using System.Diagnostics;

namespace Sequence.App.Services;

public sealed class TimelinePlaybackClock
{
    private readonly Stopwatch Timer = new();
    private double Origin;

    public bool IsRunning => Timer.IsRunning;
    public double Rate { get; private set; } = 1;
    public double Position => Math.Max(0, Origin + Timer.Elapsed.TotalSeconds * Rate);

    public void SetRate(double Value)
    {
        Origin = Position;
        Rate = Value;
        if (Timer.IsRunning)
        {
            Timer.Restart();
        }
    }

    public void Start(double Seconds)
    {
        Origin = Math.Max(0, Seconds);
        Timer.Restart();
    }

    public void Seek(double Seconds)
    {
        Origin = Math.Max(0, Seconds);
        if (Timer.IsRunning)
        {
            Timer.Restart();
        }
        else
        {
            Timer.Reset();
        }
    }

    public double Pause()
    {
        Origin = Position;
        Timer.Reset();
        return Origin;
    }
}
