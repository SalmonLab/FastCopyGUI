namespace Transfer;

public enum Operation { Copy, Move, Recycle, Delete }
public enum Collision { Skip, KeepBoth, Replace }
public enum Outcome { Success, Skipped, Failed }
public enum Scope { Item, EmptyDirectory, Manual }

public sealed record Settings(Operation Operation, Collision Collision = Collision.Skip)
{
    public bool Transfers => Operation is Operation.Copy or Operation.Move;
    public bool Removes => Operation is Operation.Recycle or Operation.Delete;
}

// Target is the exact path, including the item name. Retries must never flatten a subtree.
public sealed record Entry(string Source, string? Target, Scope Scope = Scope.Item, bool? IsDirectory = null)
{
    internal FileIdentity? Original { get; init; }
    public bool RequireNewName { get; internal init; }
}
internal readonly record struct FileIdentity(uint Volume, ulong Number, long Created, long Written, long Size);
internal sealed class ChangedItemException() : IOException(
    "最初の処理時と異なる項目です。対象を確認して選び直してください。");
public sealed record Issue(Entry Item, Outcome Outcome, string Reason)
{
    public bool CanRetry => Item.Scope != Scope.Manual;
    public string Source => Item.Source;
    public string? Target => Item.Target;
    public string Status => !CanRetry ? "要確認" : Outcome == Outcome.Skipped ? "スキップ" : "失敗";
}

public sealed record Result(Snapshot Progress, IReadOnlyList<Issue> Issues, bool Cancelled, string? FatalError);

public readonly record struct Snapshot(
    int Discovered, int Succeeded, int Skipped, int Failed, long FoundBytes, long ProcessedBytes,
    long CompletedBytes, string Current, long FileSize, long FileProgress, bool Scanned, bool Paused,
    TimeSpan Elapsed, bool WeighBytes, int PeakQueue)
{
    public int Processed => Succeeded + Skipped + Failed;
    public long Transferred => CompletedBytes + FileProgress;
    public double ItemsPerSecond => PerSecond(Processed);
    public double BytesPerSecond => PerSecond(Transferred);
    private double PerSecond(long n) => Elapsed.TotalSeconds <= 0 ? 0 : n / Elapsed.TotalSeconds;

    // Account for metadata work even for an empty file. A skipped 10 GB file
    // advances the bar but must not inflate the measured transfer rate.
    private const double PerItem = 64 * 1024;
    private double Done => PerItem * Processed + (WeighBytes ? ProcessedBytes + FileProgress : 0);
    private double Work => PerItem * Discovered + (WeighBytes ? FoundBytes : 0);
    public double Fraction => Work == 0 ? 0 : Math.Clamp(Done / Work, 0, 1);
    public TimeSpan? Remaining
    {
        get
        {
            double performed = PerItem * Processed + (WeighBytes ? Transferred : 0);
            if (Paused || performed == 0 || Elapsed.TotalMilliseconds < 300 || Work <= Done) return null;
            double seconds = (Work - Done) * Elapsed.TotalSeconds / performed;
            return TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 365 * 86400));
        }
    }
}
