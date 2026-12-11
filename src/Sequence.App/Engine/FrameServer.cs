namespace Sequence.App.Engine;

internal readonly record struct Demand(string FilePath, double Time, double Ahead);

internal sealed class FrameServer : IDisposable
{
    private sealed class Lane
    {
        public required string FilePath;
        public required Thread Worker;
        public SourceDecoder? Decoder;
        public double Target = double.NaN;
        public double Horizon = double.NaN;
        public long Generation;
        public long LastClaimed;
        public bool Failed;
        public bool Software;
        public readonly AutoResetEvent Wake = new(false);
    }

    private readonly object Sync = new();
    private readonly Dictionary<string, SortedList<long, GpuFrame>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Lane> Lanes = [];
    private readonly List<GpuFrame> Doomed = [];
    private readonly ThreadPriority Priority;
    private long Bytes;
    private long Clock;
    private bool Disposed;

    public FrameServer(long BudgetBytes, ThreadPriority Priority)
    {
        Budget = BudgetBytes;
        this.Priority = Priority;
    }

    public event Action? FrameArrived;

    public long Budget { get; set; }
    public bool AllowHardware { get; set; } = true;
    public long Decoded { get; private set; }
    public long Seeks { get; private set; }
    public long CachedBytes { get { lock (Sync) { return Bytes; } } }
    public string? LastError { get; private set; }

    public Func<string, string>? MapPath { get; set; }

    public GpuFrame? Find(string FilePath, double Time)
    {
        lock (Sync)
        {
            GpuFrame? Frame = Lookup(FilePath, Time);
            if (Frame is not null)
            {
                Frame.LastUsed = ++Clock;
            }

            return Frame;
        }
    }

    public bool HasFailed(string FilePath)
    {
        lock (Sync)
        {
            return Lanes.Any(Lane => Lane.Failed && Lane.FilePath.Equals(FilePath, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void Want(IReadOnlyList<Demand> Demands)
    {
        lock (Sync)
        {
            HashSet<Lane> Claimed = [];
            foreach (Demand Demand in Demands)
            {
                Lane? Best = null;
                double BestCost = double.MaxValue;
                foreach (Lane Lane in Lanes)
                {
                    if (Claimed.Contains(Lane) || !Lane.FilePath.Equals(Demand.FilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    double Cost = Distance(Lane, Demand.Time);
                    if (Cost < BestCost)
                    {
                        (Best, BestCost) = (Lane, Cost);
                    }
                }

                if (Best is null || BestCost > SeekCost && Lanes.Count(Lane => Lane.FilePath.Equals(Demand.FilePath, StringComparison.OrdinalIgnoreCase)) < LanesPerFile)
                {
                    Best = AddLane(Demand.FilePath);
                }

                Claimed.Add(Best);
                Best.LastClaimed = ++Clock;
                double Horizon = Demand.Time + Demand.Ahead;
                if (Best.Target != Demand.Time || Best.Horizon != Horizon)
                {
                    Best.Target = Demand.Time;
                    Best.Horizon = Horizon;
                    Best.Generation++;
                    Best.Wake.Set();
                }
            }

            foreach (Lane Lane in Lanes.Where(Lane => !Claimed.Contains(Lane)))
            {
                Lane.Target = double.NaN;
            }

            while (Lanes.Count > MaximumLanes && Lanes.Where(Lane => !Claimed.Contains(Lane)).MinBy(Lane => Lane.LastClaimed) is { } Idle)
            {
                Close(Idle);
            }
        }
    }

    public GpuFrame? Wait(string FilePath, double Time, CancellationToken Cancellation)
    {
        long Deadline = Environment.TickCount64 + Config.FrameWaitSeconds * 1000;
        lock (Sync)
        {
            while (true)
            {
                GpuFrame? Frame = Lookup(FilePath, Time);
                if (Frame is not null)
                {
                    Frame.LastUsed = ++Clock;
                    return Frame;
                }

                if (Disposed || Cancellation.IsCancellationRequested || Lanes.Any(Lane => Lane.Failed && Lane.FilePath.Equals(FilePath, StringComparison.OrdinalIgnoreCase)))
                {
                    return null;
                }

                if (Environment.TickCount64 > Deadline)
                {
                    LastError = $"No frame from {Path.GetFileName(FilePath)} at {Time:0.###}s after {Config.FrameWaitSeconds} seconds";
                    return null;
                }

                Monitor.Wait(Sync, 50);
            }
        }
    }

    public void Reset()
    {
        lock (Sync)
        {
            foreach (Lane Lane in Lanes.ToList())
            {
                Close(Lane);
            }
        }

        Clear();
    }

    public void Clear()
    {
        lock (Sync)
        {
            List<GpuFrame> All = Cache.Values.SelectMany(Frames => Frames.Values).ToList();
            Cache.Clear();
            Bytes = 0;
            Doomed.AddRange(All);
            foreach (Lane Lane in Lanes)
            {
                Lane.Generation++;
                Lane.Failed = false;
            }
        }

        Release();
    }

    public void Dispose()
    {
        List<Lane> Closing;
        lock (Sync)
        {
            Disposed = true;
            Closing = [.. Lanes];
            foreach (Lane Lane in Closing)
            {
                Close(Lane);
            }

            Monitor.PulseAll(Sync);
        }

        foreach (Lane Lane in Closing)
        {
            Lane.Worker.Join(2000);
        }

        Clear();
    }

    private GpuFrame? Lookup(string FilePath, double Time)
    {
        if (!Cache.TryGetValue(FilePath, out SortedList<long, GpuFrame>? Frames) || Frames.Count == 0)
        {
            return null;
        }

        int Index = FloorIndex(Frames.Keys, Key(Time + GpuFrame.Tolerance));
        if (Index < 0)
        {
            return Frames.Values[0] is { IsFirst: true } First ? First : null;
        }

        GpuFrame Frame = Frames.Values[Index];
        if (Frame.Covers(Time))
        {
            return Frame;
        }

        return Index + 1 < Frames.Count && Frames.Values[Index + 1].Time > Time + GpuFrame.Tolerance && Frames.Values[Index + 1].Time - Frame.Time < Frame.Duration * 3 ? Frame : null;
    }

    private double FirstMissing(string FilePath, double From, double To, bool Backward = false)
    {
        double Time = From;
        while (Time <= To + GpuFrame.Tolerance)
        {
            GpuFrame? Frame = Lookup(FilePath, Time);
            if (Frame is null)
            {
                return Time;
            }

            if (Frame.IsLast)
            {
                return double.NaN;
            }

            Time = Math.Max(Time, Frame.Time + Frame.Duration) + GpuFrame.Tolerance * 2;
        }

        return Backward && Lookup(FilePath, To) is null ? To : double.NaN;
    }

    private double Distance(Lane Lane, double Time)
    {
        double Position = Lane.Decoder?.Position ?? double.NegativeInfinity;
        if (!double.IsNaN(Lane.Target) && Math.Abs(Lane.Target - Time) < SeekCost)
        {
            return Math.Abs(Lane.Target - Time);
        }

        return Position <= Time + GpuFrame.Tolerance && Time - Position < SeekCost ? Time - Position : SeekCost + Math.Abs(Time - Position);
    }

    private Lane AddLane(string FilePath)
    {
        Lane Lane = new() { FilePath = FilePath, Worker = null! };
        Lane.Worker = new Thread(() => Run(Lane)) { IsBackground = true, Priority = Priority, Name = $"Decoder {Path.GetFileName(FilePath)}" };
        Lanes.Add(Lane);
        Lane.Worker.Start();
        return Lane;
    }

    private void Close(Lane Lane)
    {
        Lanes.Remove(Lane);
        Lane.Target = double.NaN;
        Lane.Generation = -1;
        Lane.Wake.Set();
    }

    private void Run(Lane Lane)
    {
        try
        {
            while (true)
            {
                double Target;
                double Horizon;
                long Generation;
                lock (Sync)
                {
                    if (Lane.Generation < 0 || Disposed)
                    {
                        break;
                    }

                    (Target, Horizon, Generation) = (Lane.Target, Lane.Horizon, Lane.Generation);
                }

                double Missing = double.NaN;
                if (!double.IsNaN(Target) && !Lane.Failed)
                {
                    lock (Sync)
                    {
                        Missing = FirstMissing(Lane.FilePath, Math.Min(Target, Horizon), Math.Max(Target, Horizon), Horizon < Target);
                    }
                }

                if (double.IsNaN(Missing))
                {
                    Lane.Wake.WaitOne(250);
                    continue;
                }

                bool Progressed;
                try
                {
                    Progressed = Decode(Lane, Missing, Horizon, Generation);
                }
                catch (Exception Error)
                {
                    Lane.Decoder?.Dispose();
                    Lane.Decoder = null;
                    lock (Sync)
                    {
                        LastError = $"{Path.GetFileName(Lane.FilePath)}: {Error.Message}";
                        Lane.Failed = Lane.Software || !AllowHardware;
                        Lane.Software = true;
                        Monitor.PulseAll(Sync);
                    }

                    Progressed = false;
                }

                if (!Progressed)
                {
                    Lane.Wake.WaitOne(250);
                }
            }
        }
        finally
        {
            Lane.Decoder?.Dispose();
        }
    }

    private bool Decode(Lane Lane, double Missing, double Horizon, long Generation)
    {
        try
        {
            Lane.Decoder ??= SourceDecoder.Open(MapPath?.Invoke(Lane.FilePath) ?? Lane.FilePath, AllowHardware && !Lane.Software);
        }
        catch (Exception Error)
        {
            lock (Sync)
            {
                LastError = $"{Path.GetFileName(Lane.FilePath)}: {Error.Message}";
                Lane.Failed = true;
                Monitor.PulseAll(Sync);
            }

            return false;
        }

        SourceDecoder Decoder = Lane.Decoder;
        bool Ahead = Decoder.Position <= Missing + GpuFrame.Tolerance && Missing - Decoder.Position < SeekCost && !Decoder.Ended;
        if (!Ahead)
        {
            Decoder.Seek(Missing);
            Seeks++;
        }

        while (true)
        {
            GpuFrame? Frame = Decoder.Read();
            lock (Sync)
            {
                if (Frame is null)
                {
                    if (Cache.TryGetValue(Lane.FilePath, out SortedList<long, GpuFrame>? Existing) && Existing.Count > 0)
                    {
                        GpuFrame Last = Existing.Values[^1];
                        Last.IsLast = Last.Time >= Decoder.Position - GpuFrame.Tolerance || Last.IsLast;
                    }

                    Monitor.PulseAll(Sync);
                    return Decoder.Position > double.NegativeInfinity;
                }

                Decoded++;
                Store(Lane.FilePath, Frame);
                Monitor.PulseAll(Sync);
                if (Lane.Generation != Generation)
                {
                    break;
                }

                if (Frame.Time + Frame.Duration > Math.Max(Missing, Horizon) + GpuFrame.Tolerance)
                {
                    break;
                }
            }

            Release();
            FrameArrived?.Invoke();
        }

        Release();
        FrameArrived?.Invoke();
        return true;
    }

    private void Store(string FilePath, GpuFrame Frame)
    {
        if (!Cache.TryGetValue(FilePath, out SortedList<long, GpuFrame>? Frames))
        {
            Frames = [];
            Cache[FilePath] = Frames;
        }

        long FrameKey = Key(Frame.Time);
        if (Frames.TryGetValue(FrameKey, out GpuFrame? Existing))
        {
            Existing.IsLast |= Frame.IsLast;
            Doomed.Add(Frame);
            return;
        }

        Frame.LastUsed = ++Clock;
        Frames.Add(FrameKey, Frame);
        Bytes += Frame.Bytes;
        if (Bytes > Budget)
        {
            Evict();
        }
    }

    private void Evict()
    {
        List<(double From, double To)> Protected = Lanes
            .Where(Lane => !double.IsNaN(Lane.Target))
            .Select(Lane => (Math.Min(Lane.Target, Lane.Horizon) - 0.25, Math.Max(Lane.Target, Lane.Horizon) + 0.1))
            .ToList();
        List<(string FilePath, long Key, GpuFrame Frame)> Candidates = Cache
            .SelectMany(Entry => Entry.Value.Select(Item => (Entry.Key, Item.Key, Item.Value)))
            .Where(Item => !Protected.Any(Range => Item.Value.Time >= Range.From && Item.Value.Time <= Range.To))
            .OrderBy(Item => Item.Value.LastUsed)
            .ToList();
        foreach ((string FilePath, long FrameKey, GpuFrame Frame) in Candidates)
        {
            if (Bytes <= Budget * 9 / 10)
            {
                break;
            }

            Cache[FilePath].Remove(FrameKey);
            Bytes -= Frame.Bytes;
            Doomed.Add(Frame);
        }
    }

    private void Release()
    {
        List<GpuFrame> Frames;
        lock (Sync)
        {
            if (Doomed.Count == 0)
            {
                return;
            }

            Frames = [.. Doomed];
            Doomed.Clear();
        }

        lock (Gpu.Gate)
        {
            foreach (GpuFrame Frame in Frames)
            {
                Frame.Dispose();
            }
        }
    }

    private static long Key(double Seconds) => (long)Math.Round(Seconds * 1_000_000);

    private static int FloorIndex(IList<long> Keys, long Value)
    {
        int Low = 0;
        int High = Keys.Count - 1;
        int Found = -1;
        while (Low <= High)
        {
            int Middle = (Low + High) / 2;
            if (Keys[Middle] <= Value)
            {
                Found = Middle;
                Low = Middle + 1;
            }
            else
            {
                High = Middle - 1;
            }
        }

        return Found;
    }

    private const double SeekCost = 2.5;
    private const int LanesPerFile = 3;
    private const int MaximumLanes = 10;
}
