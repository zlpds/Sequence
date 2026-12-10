using System.Diagnostics;

namespace Sequence.App.Services;

public sealed class TimelinePlaybackClock
{
    private readonly Stopwatch Timer = new();
    private double Origin;

    public bool IsRunning => Timer.IsRunning;
    public double Position => Origin + Timer.Elapsed.TotalSeconds;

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

    public void Nudge(double Seconds)
    {
        Origin += Seconds;
    }

    public double Pause()
    {
        Origin = Position;
        Timer.Reset();
        return Origin;
    }
}
