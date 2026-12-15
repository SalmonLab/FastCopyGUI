using System.Diagnostics;
using Transfer;
using static Transfer.Operation;

internal static partial class Program
{
    private static void CancelCopy()
    {
        string source = Write("large");
        using (var f = File.OpenWrite(source)) f.SetLength(32 * 1024 * 1024);
        Write(@"out\large", "untouched");
        using var pending = new ManualResetEventSlim();
        using var allow = new ManualResetEventSlim();
        var job = TransferJob.Start(new(Copy, Collision.Replace), [source], P("out"), new(OnBytes: n =>
        {
            if (n <= 0) return;
            pending.Set();
            allow.Wait(TimeSpan.FromSeconds(8));
        }));
        bool observed = pending.Wait(TimeSpan.FromSeconds(8));
        job.Cancel();
        allow.Set();
        var result = Wait(job);
        Check(observed && result.Cancelled && File.Exists(source) && Read(@"out\large") == "untouched");
        Check(Directory.GetFiles(P("out")).Length == 1);
    }

    private static void PauseResume()
    {
        string first = Write("a");
        string second = Write("b");
        using var done = new ManualResetEventSlim();
        using var allow = new ManualResetEventSlim();
        var job = TransferJob.Start(new(Copy), [first, second], P("out"), new(OnProcessed: s =>
        {
            if (s.Processed == 1) { done.Set(); allow.Wait(TimeSpan.FromSeconds(8)); }
        }));
        Check(done.Wait(TimeSpan.FromSeconds(8)));
        Check(SpinWait.SpinUntil(() => job.Progress.Scanned && job.Progress.Remaining != null, 2000));
        job.Pause(true);
        allow.Set();
        var old = job.Progress;
        Thread.Sleep(200);
        var now = job.Progress;
        Check(now.Paused && now.Remaining == null && now.Elapsed == old.Elapsed && !File.Exists(P(@"out\b")));
        job.Pause(false);
        All(Wait(job));
        Check(Read(@"out\b") == "abc");
    }

    private static void Guard()
    {
        var source = Write(@"dir\file");
        Check(Wait(TransferJob.Start(new(Copy), [P("dir")], P(@"dir\deep"))).Progress.Failed == 1);
        Check(!Directory.Exists(P(@"dir\deep")));
        Check(Wait(TransferJob.Start(new(Move, Collision.Replace), [source], P("dir"))).Progress.Failed == 1);
        Folder(@"out\file");
        Check(Run(Move, source).Progress.Failed == 1 && File.Exists(source));
        foreach (string p in new[] { @"C:\", @"..\foo", @"\\.\C:", @"C:\Windows", @"C:\nul", source + ":x", source + "." })
        {
            bool rejected = false;
            try { Paths.ProtectRoot(Paths.Normalize(p), new(Delete)); }
            catch (IOException) { rejected = true; }
            Check(rejected, p);
        }
    }

    private static void LongPath()
    {
        string sub = @"path\" + new string('長', 116) + "\\" + new string('深', 116) + "\\file";
        string path = Write(sub, "");
        File.SetAttributes(path, FileAttributes.Hidden);
        All(Run(Copy, P("path")));
        Check(new FileInfo(P(@"out\" + sub)) is { Length: 0 } fi && fi.Attributes.HasFlag(FileAttributes.Hidden));
    }

    private static void Estimates()
    {
        var meter = new Snapshot(100, 20, 0, 0, 0, 0, 0, "", 0, 0, true, false, TimeSpan.FromSeconds(5), false, 1);
        Check(meter.Fraction == 0.2 && meter.Remaining == TimeSpan.FromSeconds(20));
        meter = meter with
        {
            Discovered = 1, Succeeded = 0, FileSize = 500_000_000, FoundBytes = 500_000_000,
            WeighBytes = true, FileProgress = 100_000_000
        };
        Check(meter.Remaining?.TotalSeconds is > 20 and < 21 && meter.BytesPerSecond == 20_000_000);
        Check((meter with { Paused = true }).Remaining == null);
    }

    private static void Early(Operation op)
    {
        var first = Write("first");
        var tail = Folder("tail");
        using var blocked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        if (op == Move) Folder(@"out\tail");
        var job = TransferJob.Start(new(op), [first, tail], P("out"), new(BeforeEnumeration: _ =>
        {
            blocked.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        }));
        bool atGate = blocked.Wait(TimeSpan.FromSeconds(5));
        bool actual = SpinWait.SpinUntil(() =>
            (op == Copy || !File.Exists(first)) && (op == Delete || File.Exists(P(@"out\first"))), 3000);
        bool scanning = !job.Progress.Scanned;
        release.Set();
        All(Wait(job));
        Check(atGate && actual && scanning);
    }

    private static void StreamFolder(Operation op)
    {
        for (int n = 0; n < 40; n++) Write($@"only\{n:D3}.txt");
        if (op == Move) Folder(@"out\only");
        using var blocked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int seen = 0;
        var job = TransferJob.Start(new(op), [P("only")], P("out"), new(AfterFileQueued: () =>
        {
            if (++seen != 5) return;
            blocked.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        }));
        bool reached = blocked.Wait(TimeSpan.FromSeconds(8));
        bool written = SpinWait.SpinUntil(() => job.Progress.Succeeded == 5, 6000);
        bool transferred = op == Delete || Directory.GetFiles(P(@"out\only")).Length == 5;
        bool origin = Directory.GetFiles(P("only")).Length == (op == Copy ? 40 : 35);
        bool pending = !job.Progress.Scanned && seen == 5;
        release.Set();
        All(Wait(job));
        Check(reached && written && transferred && origin && pending);
    }

    private static void InvalidTarget()
    {
        Write(@"folder\child\a");
        Write(@"out\folder");
        bool listed = false;
        var result = Wait(TransferJob.Start(new(Copy), [P("folder")], P("out"),
            new(BeforeEnumeration: _ => listed = true)));
        Check(!listed && result.Progress.Failed == 1 && result.Progress.Succeeded == 0);
        Check(result.Issues.Single().Reason.Contains("中身は検索せず"), "blocked root needs an explicit explanation");
    }

    private static void LaterInvalidTarget()
    {
        var first = Write("first", "one");
        var last = Write("last", "two");
        string child = Write(@"blocked\child\file", "payload");
        string existing = Write(@"out\blocked", "protected");
        bool listed = false;
        var result = Wait(TransferJob.Start(new(Move), [first, P("blocked"), last], P("out"),
            new(BeforeEnumeration: _ => listed = true)));
        Check(!listed && result.Progress.Failed == 1 && result.Progress.Skipped == 0 &&
            result.Progress.Succeeded == 2 && result.Progress.Discovered == 3, "blocked root was enumerated");
        var issue = result.Issues.Single();
        Check(issue.CanRetry && issue.Reason.Contains("中身は検索せず") && File.Exists(child) &&
            Read(@"out\blocked") == "protected" && Read(@"out\first") == "one" && Read(@"out\last") == "two");
        All(Wait(TransferJob.Retry(new(Move, Collision.KeepBoth), [issue.Item])));
        Check(!File.Exists(child) && Read(@"out\blocked (2)\child\file") == "payload" &&
            File.ReadAllText(existing) == "protected");
    }

    private static void InvalidParent()
    {
        Write(@"a\sub\first");
        Write(@"b\sub\second");
        Write("not-a-directory", "protected");
        int visited = 0;
        var result = Wait(TransferJob.Start(new(Copy), [P("a"), P("b")], P(@"not-a-directory\below"),
            new(BeforeEnumeration: _ => visited++)));
        Check(visited == 0 && result.Progress.Failed == 2 && result.Progress.Succeeded == 0 &&
            result.Progress.Skipped == 0 && Read("not-a-directory") == "protected",
            "scanned folders even though a destination ancestor was a file");
    }

    private static void PackedFolders()
    {
        using var blocked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        string first = Write("first");
        for (int i = 0; i < 2137; i++)
            Write($@"nested\{i / 25:D3}\子[1]\データ🗂 {i}.txt", i.ToString());
        Folder(@"nested\末尾\空");
        var job = TransferJob.Start(new(Copy), [first, P("nested")], P("out"), new(OnProcessed: s =>
        {
            if (s.Processed == 1) { blocked.Set(); release.Wait(TimeSpan.FromSeconds(40)); }
        }));
        bool started = blocked.Wait(TimeSpan.FromSeconds(10));
        bool scanned = SpinWait.SpinUntil(() => job.Progress.Scanned, 20000);
        release.Set();
        All(Wait(job));
        Check(started && scanned && job.PackedEntries > 1024, $"packed={job.PackedEntries}");
        Check(Directory.Exists(P(@"out\nested\末尾\空")));
        for (int i = 0; i < 2137; i++)
            Check(Read($@"out\nested\{i / 25:D3}\子[1]\データ🗂 {i}.txt") == i.ToString());
    }

    private static void Large(Operation op)
    {
        string dir = Folder("src");
        const int count = 10_000;
        for (int i = 0; i < count; i++) Write($@"src\{i:D5}", i.ToString());
        if (op == Move) Folder(@"out\src");
        var watch = Stopwatch.StartNew();
        long start = -1, first = -1, scanned = -1;
        bool whileScanning = false, startedWhileScanning = false;
        var job = TransferJob.Start(new(op), [dir], P("out"), new(BeforeFileOperation: s =>
        {
            if (start >= 0) return;
            start = watch.ElapsedMilliseconds;
            startedWhileScanning = !s.Scanned;
        }, OnProcessed: s =>
        {
            if (s.Processed != 1) return;
            first = watch.ElapsedMilliseconds;
            whileScanning = !s.Scanned;
        }));
        while (!job.Completion.IsCompleted)
        {
            if (scanned < 0 && job.Progress.Scanned) scanned = watch.ElapsedMilliseconds;
            Thread.Sleep(5);
        }
        var result = Wait(job);
        long end = watch.ElapsedMilliseconds;
        Console.WriteLine($"  fileOperationStart={start}ms duringScan={startedWhileScanning} firstCompleted={first}ms duringScan={whileScanning} scanObserved={scanned}ms end={end}ms peakQueue={result.Progress.PeakQueue} packed={job.PackedEntries}");
        All(result);
        Check(startedWhileScanning, "the scanning thread ran ahead of the first dispatch");
        Check(result.Progress.Succeeded == count + 1 && Directory.Exists(dir) == (op == Copy));
        if (op != Delete)
        {
            Check(Directory.GetFiles(P(@"out\src")).Length == count);
            for (int i = 0; i < count; i++) Check(Read($@"out\src\{i:D5}") == i.ToString());
        }
    }
}
