using System.Diagnostics;

namespace Sequence.App.Services;

public sealed class TimelinePlaybackClock
{
    private readonly Stopwatch Timer = new();
    private double Origin;
    private double Rate = 1;

    public bool IsRunning => Timer.IsRunning;
    public double Position => Origin + Timer.Elapsed.TotalSeconds * Rate;

    public void Start(double Seconds)
    {
        Origin = Math.Max(0, Seconds);
        Rate = 1;
        Timer.Restart();
    }

    public void Seek(double Seconds)
    {
        Origin = Math.Max(0, Seconds);
        Rate = 1;
        if (Timer.IsRunning)
        {
            Timer.Restart();
        }
        else
        {
            Timer.Reset();
        }
    }

    public void Follow(double Drift)
    {
        if (!Timer.IsRunning)
        {
            return;
        }

        Origin = Position;
        Timer.Restart();
        Rate = 1 + Math.Clamp(Drift * Config.PlaybackClockFollowGain, -Config.PlaybackClockMaxSlew, Config.PlaybackClockMaxSlew);
    }

    public double Pause()
    {
        Origin = Position;
        Rate = 1;
        Timer.Reset();
        return Origin;
    }
}
