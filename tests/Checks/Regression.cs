using Transfer;
using static Transfer.Operation;

internal static partial class Program
{
    private static void FirstDispatch()
    {
        for (int i = 0; i < 8; i++) Write($@"batch\{i}");
        using var ahead = new ManualResetEventSlim();
        int fileCount = 0, processing = 0;
        bool overran = false;
        var result = Wait(TransferJob.Start(new(Delete), [P("batch")], null, new(
            AfterFileQueued: () => { if (++fileCount == 2) ahead.Set(); },
            BeforeFileOperation: _ =>
            {
                if (++processing == 1) overran = ahead.Wait(TimeSpan.FromMilliseconds(400));
            })));
        All(result);
        Check(!overran && processing == 8, "discovery ran ahead while dispatch of the first file was held");
    }

    private static void ChangedDuringDispatch(Operation action)
    {
        var source = Write("original", "old");
        var result = Wait(TransferJob.Start(new(action), [source], P("out"), new(
            BeforeFileOperation: _ =>
            {
                File.Move(source, P("saved"));
                Write("original", "replacement");
            })));
        Check(result.Progress.Failed == 1 && !result.Issues.Single().CanRetry && File.Exists(source)
            && Read("original") == "replacement" && Read("saved") == "old" && !File.Exists(P(@"out\original")),
            "a replacement must not be removed after the last checkpoint");
    }

    private static void InterruptedFolder()
    {
        Write(@"folder\a");
        Write(@"folder\b");
        Write(@"out\folder", "do not replace");
        var result = Run(Copy, P("folder"));
        Check(result.Progress.Failed == 1 && result.Issues.Single().CanRetry);
        using var first = new ManualResetEventSlim();
        using var wait = new ManualResetEventSlim();
        var job = TransferJob.Retry(new(Copy, Collision.KeepBoth), [result.Issues.Single().Item],
            new(OnProcessed: _ => { first.Set(); wait.Wait(TimeSpan.FromSeconds(10)); }));
        bool reached = first.Wait(TimeSpan.FromSeconds(8));
        job.Cancel();
        wait.Set();
        var stopped = Wait(job);
        Check(reached && stopped.Cancelled && stopped.Progress.Succeeded == 1 &&
            !stopped.Issues.Single().CanRetry && stopped.Issues.Single().Status == "要確認" &&
            Read(@"out\folder") == "do not replace" && Directory.GetFiles(P(@"out\folder (2)")).Length == 1);
    }

    private static void InterruptedRetry()
    {
        string[] names = ["one", "two", "three"];
        foreach (var name in names) { Write(name, "new"); Write(@"out\" + name, "old"); }
        var skipped = Run(Copy, names.Select(P).ToArray());
        Check(skipped.Issues.Count == 3);
        using var first = new ManualResetEventSlim();
        using var wait = new ManualResetEventSlim();
        var job = TransferJob.Retry(new(Copy, Collision.KeepBoth), skipped.Issues.Select(x => x.Item).ToArray(),
            new(OnProcessed: _ => { first.Set(); wait.Wait(TimeSpan.FromSeconds(10)); }));
        bool reached = first.Wait(TimeSpan.FromSeconds(8));
        job.Cancel();
        wait.Set();
        var result = Wait(job);
        Check(reached && result.Cancelled && result.Progress.Succeeded == 1 && result.Issues.Count == 2 &&
            result.Issues.All(i => i.CanRetry && i.Source != P("one")), "unprocessed retry rows vanished");
        All(Wait(TransferJob.Retry(new(Copy, Collision.KeepBoth), result.Issues.Select(i => i.Item).ToArray())));
        Check(Directory.GetFiles(P("out")).Length == 6);
        foreach (var name in names)
            Check(Read(@"out\" + name) == "old" && Read(@"out\" + name + " (2)") == "new");
    }

    private static void DuplicateRetry()
    {
        string one = Write(@"a\shared.txt", "A");
        string two = Write(@"b\shared.txt", "B");
        var options = new Settings(Move, Collision.Replace);
        var initial = Wait(TransferJob.Start(options, [one, two], P("out")));
        Check(initial.Progress.Failed == 1 && Read(@"out\shared.txt") == "A" && File.Exists(two));
        var result = Wait(TransferJob.Retry(options, [initial.Issues.Single().Item]));
        Check(Read(@"out\shared.txt") == "A", "A was overwritten by retry");
        All(result);
        Check(Read(@"out\shared (2).txt") == "B" && !File.Exists(two));
    }

    private static void ReplacedRetry()
    {
        string missing = P("missing");
        var r = Run(Delete, missing);
        Write(@"missing\child.txt", "untouched");
        string locked = Write("locked", "old");
        Result blocked;
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            blocked = Run(Delete, locked);
        Check(blocked.Issues.Single().CanRetry, "a locked existing file should be retryable");
        File.Move(locked, P("old"));
        Write("locked", "replacement");
        var second = Wait(TransferJob.Retry(new(Delete), [r.Issues.Single().Item, blocked.Issues.Single().Item]));
        Check(!r.Issues.Single().CanRetry && second.Progress.Failed == 2 && second.Issues.All(i => !i.CanRetry),
            "stale items must fail closed");
        Check(Read(@"missing\child.txt") == "untouched" && Read("locked") == "replacement");
    }

    private static void OmittedCount()
    {
        Write(@"in\dir\a");
        Write(@"in\dir\sub\b");
        Write(@"out\in\dir", "retained");
        var result = Run(Copy, P("in"));
        Check(result.Progress.Failed == 1 && result.Progress.Skipped == 3 && Read(@"out\in\dir") == "retained");
        Check(result.Issues.Single().Reason.Contains("3 件"), "blocked subtree needs its skip count");
    }
}
