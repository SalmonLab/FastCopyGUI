using System.Diagnostics;
using System.Text;
using Transfer;
using static System.IO.Path;
using static Transfer.Operation;

internal static partial class Program
{
    private static readonly string Repo = GetFullPath(Combine(AppContext.BaseDirectory, "../../../../.."));
    private static readonly string Fixtures = Combine(Repo, "artifacts", "checks");
    private static string root = "";
    private static int passed, failed;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false, true);
        if (!File.Exists(Combine(Repo, "FastCopyGUI.sln"))) throw new Exception("Project root missing");
        Test("mixed copy, Unicode, spaces, brackets, empty, parent overlap", Mixed);
        Test("missing, invalid and locked inputs are isolated", Recovery);
        Test("skip and keep both, mixed roots, identical basenames", Conflicts);
        Test("explicit replace and two different sources do not erase each other", Replace);
        Test("retry duplicate move never overwrites the first result", DuplicateRetry);
        Test("missing and replaced deletion targets never expanded on retry", ReplacedRetry);
        Test("one blocked folder explains omitted children", OmittedCount);
        Test("cancelled retry retains only outstanding work", InterruptedRetry);
        Test("partial folder retry cannot replay completed children automatically", InterruptedFolder);
        Test("first file gets priority over speculative scanning", FirstDispatch);
        Test("replacement during permanent delete remains intact", () => ChangedDuringDispatch(Delete));
        Test("replacement during move remains intact", () => ChangedDuringDispatch(Move));
        Test("whole directory move", MoveWhole);
        Test("merge move and retry with original relative paths", MoveRetry);
        Test("staged move, alternate data streams and attributes", StagedMove);
        Test("permanent delete and locked child retry", DeleteRetry);
        Test("cancel an overwrite in progress and preserve old files", CancelCopy);
        Test("pause, ETA and resume", PauseResume);
        Test("block self, descendant, file vs directory, roots and invalid syntax", Guard);
        Test("long path, empty files and hidden input", LongPath);
        Test("ETA calculation for entry and byte workloads", Estimates);
        foreach (var action in new[] { Copy, Move, Delete })
        {
            Test($"execute before end of enumeration: {action}", () => Early(action));
            Test($"first file in the only folder while listing is blocked: {action}", () => StreamFolder(action));
        }
        Test("inaccessible destination does not require enumerating a whole folder", InvalidTarget);
        Test("later selected folder with a blocked target skips enumeration and remains retryable", LaterInvalidTarget);
        Test("invalid parent does not cause useless directory walks", InvalidParent);
        if (args.Contains("--large"))
        {
            Test("packed nested names, partial batches and empty folders", PackedFolders);
            foreach (var action in new[] { Copy, Move, Delete })
                Test($"10,000 real files: {action}", () => Large(action));
        }
        Console.WriteLine($"RESULT passed={passed} failed={failed}");
        return failed == 0 ? 0 : 1;
    }

    private static void Test(string label, Action body)
    {
        string id = Guid.NewGuid().ToString("N");
        root = Combine(Fixtures, id);
        Paths.CheckChain(root);
        Directory.CreateDirectory(root);
        var watch = Stopwatch.StartNew();
        try
        {
            body();
            if (GetFullPath(root) != Combine(Fixtures, id)) throw new Exception("Unexpected test path");
            Paths.CheckChain(root);
            Directory.Delete(root, true);
            Console.WriteLine($"PASS {label} ({watch.ElapsedMilliseconds} ms)");
            passed++;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL {label}  {ex}\nFixture: {id}");
            failed++;
        }
    }

    private static string P(string name) => Combine(root, name);
    private static string Folder(string name) => Directory.CreateDirectory(P(name)).FullName;
    private static string Write(string name, string text = "abc")
    {
        string path = P(name);
        Directory.CreateDirectory(GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false, true));
        return path;
    }

    private static string Read(string path) => File.ReadAllText(P(path), Encoding.UTF8);
    private static void Check(bool ok, string? message = null)
    {
        if (!ok) throw new Exception(message ?? "Assertion failed");
    }

    private static Result Wait(TransferJob job)
    {
        Result result = job.Completion.WaitAsync(TimeSpan.FromMinutes(5)).GetAwaiter().GetResult();
        Check(result.FatalError == null, result.FatalError);
        Check(result.Cancelled || result.Progress.Discovered == result.Progress.Processed, result.Progress.ToString());
        return result;
    }

    private static Result Run(Operation op, params string[] sources) =>
        Wait(TransferJob.Start(new(op), sources, P("out")));

    private static void All(Result result)
    {
        Check(!result.Cancelled && result.Progress.Scanned && result.Progress.Succeeded > 0 &&
              result.Progress.Failed == 0 && result.Progress.Skipped == 0 && result.Issues.Count == 0,
            $"{result.Progress} {string.Join(", ", result.Issues.Take(3))}");
    }

    private static void Mixed()
    {
        string a = Write(@"資料 A\[試作]\a.txt", "テスト");
        string b = Write(@"別の場所\出力 1.txt", "あいう");
        Folder(@"資料 A\空");
        var result = Run(Copy, a, b, P("資料 A"), b);
        All(result);
        Check(result.Progress.Succeeded == 5 && Read(@"out\資料 A\[試作]\a.txt") == "テスト");
        Check(Read(@"out\出力 1.txt") == "あいう" && Directory.Exists(P(@"out\資料 A\空")));
        Check(!File.Exists(P(@"out\a.txt")) && File.Exists(a) && File.Exists(b));
    }

    private static void Recovery()
    {
        string first = Write(@"src\locked.txt");
        string after = Write(@"other\ok.txt");
        Result r;
        using (File.Open(first, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            r = Run(Copy, first, "bad?relative", P("missing"), after);
            Check(r.Progress.Failed == 3 && r.Progress.Succeeded == 1 && Read(@"out\ok.txt") == "abc", r.Progress.ToString());
            Check(!File.Exists(P(@"out\locked.txt")));
        }
        Write(@"out\ok.txt", "unchanged");
        var fix = r.Issues.Single(x => x.Source == first);
        All(Wait(TransferJob.Retry(new(Copy), [fix.Item])));
        Check(Read(@"out\locked.txt") == "abc" && Read(@"out\ok.txt") == "unchanged");
    }

    private static void Conflicts()
    {
        var one = Write(@"one\n.txt", "1");
        var two = Write(@"two\n.txt", "2");
        var r = Run(Copy, one, two);
        Check(r.Progress.Skipped == 1 && r.Progress.Succeeded == 1 && Read(@"out\n.txt") == "1");
        All(Wait(TransferJob.Retry(new(Copy, Collision.KeepBoth), [r.Issues[0].Item])));
        Check(Read(@"out\n (2).txt") == "2");
        Folder(@"out\one");
        All(Wait(TransferJob.Start(new(Copy, Collision.KeepBoth), [P("one")], P("out"))));
        Check(Read(@"out\one (2)\n.txt") == "1");
    }

    private static void Replace()
    {
        var one = Write(@"one\n", "1");
        var two = Write(@"two\n", "2");
        Write(@"out\n", "old");
        var r = Wait(TransferJob.Start(new(Move, Collision.Replace), [one, two], P("out")));
        Check(r.Progress.Failed == 1 && Read(@"out\n") == "1" && File.Exists(two) && !File.Exists(one), r.Progress.ToString());
        All(Wait(TransferJob.Start(new(Copy, Collision.Replace), [two], P("out"))));
        Check(Read(@"out\n") == "2");
    }

    private static void MoveWhole()
    {
        Write(@"dir\child\file");
        var r = Run(Move, P("dir"));
        All(r);
        Check(!Directory.Exists(P("dir")) && Read(@"out\dir\child\file") == "abc" && r.Progress.Succeeded == 1);
    }

    private static void MoveRetry()
    {
        var locked = Write(@"src\sub\a.txt");
        Write(@"src\after");
        Folder(@"out\src");
        Result result;
        using (File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            result = Run(Move, P("src"));
        Check(result.Progress.Failed == 1 && File.Exists(locked) && Read(@"out\src\after") == "abc", result.Progress.ToString());
        Check(!File.Exists(P(@"src\after")));
        All(Wait(TransferJob.Retry(new(Move), result.Issues.Select(i => i.Item).ToArray())));
        Check(!Directory.Exists(P("src")) && Read(@"out\src\sub\a.txt") == "abc");
    }

    private static void StagedMove()
    {
        string src = Write("note.txt");
        File.WriteAllText(src + ":extra", "data");
        var r = Wait(TransferJob.Start(new(Move), [src], P("out"), new(ForceStaging: true)));
        All(r);
        Check(!File.Exists(src) && Read(@"out\note.txt") == "abc" && Read(@"out\note.txt:extra") == "data");
    }

    private static void DeleteRetry()
    {
        var locked = Write(@"src\sub\a.txt");
        Write(@"src\after");
        Folder(@"src\empty");
        Result result;
        using (File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            result = Run(Delete, P("src"), Write("other"));
        Check(result.Progress.Failed == 1 && File.Exists(locked) && !File.Exists(P("other")));
        Check(!File.Exists(P(@"src\after")) && !Directory.Exists(P(@"src\empty")));
        Write(@"src\new", "protected");
        var retry = Wait(TransferJob.Retry(new(Delete), result.Issues.Select(i => i.Item).ToArray()));
        Check(!File.Exists(locked) && Read(@"src\new") == "protected" && retry.Progress.Failed == 1, retry.Progress.ToString());
    }
}
