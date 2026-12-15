using System.Diagnostics;

namespace Transfer;

internal sealed class Meter(Settings settings)
{
    private readonly object gate = new();
    private readonly Stopwatch time = Stopwatch.StartNew();
    private Snapshot value = new() { Current = "", WeighBytes = settings.Operation == Operation.Copy };

    public Snapshot Read()
    {
        lock (gate) return value with { Elapsed = time.Elapsed };
    }

    public void Pause(bool pause)
    {
        lock (gate)
        {
            if (pause) time.Stop(); else time.Start();
            value = value with { Paused = pause };
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            time.Stop();
            value = value with { Paused = false, Current = "", FileProgress = 0, FileSize = 0 };
        }
    }

    public void Found(long size, bool copyMove)
    {
        lock (gate)
            value = value with
            {
                Discovered = value.Discovered + 1, FoundBytes = value.FoundBytes + size,
                PeakQueue = Math.Max(value.PeakQueue, value.Discovered - value.Processed + 1),
                WeighBytes = value.WeighBytes || copyMove
            };
    }

    public void Scanned()
    {
        lock (gate) value = value with { Scanned = true };
    }

    public void Start(string path, long size)
    {
        lock (gate) value = value with { Current = path, FileSize = size, FileProgress = 0 };
    }

    public void Bytes(long n)
    {
        lock (gate) value = value with { FileProgress = Math.Clamp(n, 0, value.FileSize) };
    }

    public void Finish(Outcome outcome, long size)
    {
        lock (gate)
            value = value with
            {
                FileSize = 0, FileProgress = 0,
                ProcessedBytes = value.ProcessedBytes + size,
                CompletedBytes = value.CompletedBytes + (outcome == Outcome.Success ? size : 0),
                Succeeded = value.Succeeded + (outcome == Outcome.Success ? 1 : 0),
                Skipped = value.Skipped + (outcome == Outcome.Skipped ? 1 : 0),
                Failed = value.Failed + (outcome == Outcome.Failed ? 1 : 0)
            };
    }
}
