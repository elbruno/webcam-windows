namespace WebcamWindows.Core;

// Rolling frame-rate estimate over a short window. Safe for one writer and one reader thread.
public sealed class RateCounter(double windowSeconds = 1.0)
{
    private readonly long windowTicks = (long)(windowSeconds * TimeSpan.TicksPerSecond);
    private readonly Queue<long> stamps = new();
    private readonly object sync = new();
    private long total;

    public long Total
    {
        get { lock (sync) return total; }
    }

    public void Record(long timestampTicks)
    {
        lock (sync)
        {
            total++;
            stamps.Enqueue(timestampTicks);
            Trim(timestampTicks);
        }
    }

    // Frames per second observed in the window ending at the given time, or 0 when idle.
    public double Rate(long nowTicks)
    {
        lock (sync)
        {
            Trim(nowTicks);
            if (stamps.Count < 2)
                return 0;
            long span = nowTicks - stamps.Peek();
            if (span <= 0)
                return 0;
            // Count intervals rather than frames, so a steady 30 FPS source reads 30 and not 31.
            return (stamps.Count - 1) * (double)TimeSpan.TicksPerSecond / Math.Min(span, windowTicks);
        }
    }

    public void Reset()
    {
        lock (sync)
        {
            stamps.Clear();
            total = 0;
        }
    }

    private void Trim(long nowTicks)
    {
        while (stamps.Count > 0 && nowTicks - stamps.Peek() > windowTicks)
            stamps.Dequeue();
    }
}
