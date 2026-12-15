using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Automation;
using static System.IO.Path;
using Element = System.Windows.Automation.AutomationElement;

namespace Desktop;

internal static class Program
{
    private static readonly string Repo = GetFullPath(Combine(AppContext.BaseDirectory, "../../../../.."));
    private static readonly string Exe = Combine(Repo, "dist", "FastCopyGUI.exe");
    private static readonly string Evidence = Combine(Repo, "artifacts", "acceptance", "FC1", "M1", "T1");
    private static readonly string Group = "試験 " + Guid.NewGuid().ToString("N")[..10];
    private static readonly string Root = Combine(Repo, "artifacts", Group);
    private static int passed, failed;
    [DllImport("user32")] private static extern bool SetProcessDpiAwarenessContext(nint value);

    [MTAThread]
    private static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(-4);
        Console.OutputEncoding = new UTF8Encoding(false, true);
        if (!File.Exists(Combine(Repo, "FastCopyGUI.sln")) || !File.Exists(Exe))
            throw new Exception("Build the distribution first.");
        if (Directory.Exists(Root)) throw new Exception("Unexpected fixture path");
        for (string? p = Root; p != null; p = GetDirectoryName(p))
            if (Directory.Exists(p) && File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new Exception("Unexpected link in test folder");
        Directory.CreateDirectory(Evidence);
        Directory.CreateDirectory(Root);
        using (var input = File.OpenRead(Exe))
            Console.WriteLine("EXE " + Convert.ToHexString(SHA256.HashData(input)));
        Console.WriteLine($"Fixture {Group}");
        Run("start", Start);
        Run("mixed", Mixed);
        Run("retry", Retry);
        Run("subset", RetrySubset);
        Run("conflicts", Conflicts);
        Run("blocked", BlockedFolder);
        Run("safety", Safety);
        Run("stale", StaleDelete);
        Run("cancel", Cancel);
        Run("cancel-retry", CancelRetry);
        Run("move", Move);
        Run("delete", Delete);
        Run("progress", Progress);
        if (args.Contains("cross")) Run("cross", CrossVolume);
        if (args.Contains("recycle") || args.Contains("all")) Run("recycle", Recycle);
        Console.WriteLine($"DESKTOP passed={passed} failed={failed}");
        if (failed == 0 && GetFullPath(Root) == Combine(Repo, "artifacts", Group) && passed > 0 &&
            !File.GetAttributes(Root).HasFlag(FileAttributes.ReparsePoint))
            Directory.Delete(Root, true);
        return failed == 0 && passed > 0 ? 0 : 1;

        void Run(string label, Action test)
        {
            if (args.Length > 0 && !args.Contains(label) && !args.Contains("all")) return;
            try { test(); passed++; Console.WriteLine($"PASS {label}"); }
            catch (Exception ex) { failed++; Console.WriteLine($"FAIL {label} {ex}"); }
        }
    }

    private static string P(string name) => Combine(Root, name);
    private static string Write(string name, string value = "test")
    {
        string file = P(name);
        Directory.CreateDirectory(GetDirectoryName(file)!);
        File.WriteAllText(file, value, new UTF8Encoding(false, true));
        return file;
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static void Done(WindowTest app, string state = "完了")
    {
        app.Until(() => app.Text("StateText") == state, "end state " + state, 90000);
        app.Until(() => app.Enabled("Back") && !app.Get("Back").Current.IsOffscreen, "result view");
    }

    private static void CheckBounds(WindowTest app, string id)
    {
        var c = app.Get(id).Current;
        var bounds = Element.FromHandle(app.Main).Current.BoundingRectangle;
        Require(!c.IsOffscreen && !c.BoundingRectangle.IsEmpty &&
            c.BoundingRectangle.Bottom < bounds.Bottom - 5 && c.BoundingRectangle.Right < bounds.Right,
            $"{id} clipped {c.BoundingRectangle} in {bounds}");
    }

    private static void Start()
    {
        using var app = new WindowTest(Exe, Evidence);
        Require(!app.Enabled("Start") && app.Selected("CopyMode") && app.Selected("Skip"), "safe default");
        app.Capture("desktop-start");
        app.Resize(744, 560);
        app.Capture("desktop-compact");
        CheckBounds(app, "Start");
        app.Select("DeleteMode");
        Require(app.Selected("Recycle") && !app.Selected("Permanent"), "recycle on entry");
        app.Select("Permanent");
        app.Select("CopyMode");
        app.Select("DeleteMode");
        Require(app.Selected("Recycle"), "do not retain permanent mode");
    }

    private static void Mixed()
    {
        string a = Write(@"mixed\設計 図.txt", "設計");
        string b = Write(@"mixed\写真[01]\サンプル.jpg", "画像");
        string c = Write(@"mixed\資料.csv", "ID,件名");
        Directory.CreateDirectory(P(@"mixed\写真[01]\空"));
        using var app = new WindowTest(Exe, Evidence, a);
        app.Click("Add");
        app.Dialog("ファイルとフォルダーを選択");
        app.Until(() => app.Text("Count") == "3 件", "directory listed");
        var rows = app.Get("Files").FindAll(TreeScope.Children, new PropertyCondition(Element.ControlTypeProperty, ControlType.ListItem));
        Require(rows.Count == 3, $"picker has {rows.Count} rows");
        for (int i = 0; i < rows.Count; i++) app.Pick(rows[i], i != 0);
        app.Capture("desktop-picker");
        app.Click("AddSelected");
        app.Return();
        app.Until(() => app.Text("Total") == "3 件", "mixed selection and deduplication");
        app.Set("Destination", P("受取 先"));
        app.Capture("desktop-ready");
        app.Click("Start");
        Done(app);
        app.Capture("desktop-done");
        Require(File.ReadAllText(P(@"受取 先\写真[01]\サンプル.jpg"), Encoding.UTF8) == "画像" &&
            File.ReadAllText(P(@"受取 先\設計 図.txt"), Encoding.UTF8) == "設計" &&
            File.ReadAllText(P(@"受取 先\資料.csv"), Encoding.UTF8) == "ID,件名" &&
            Directory.Exists(P(@"受取 先\写真[01]\空")) && File.Exists(a) && File.Exists(b) && File.Exists(c),
            "copy contents, empty folder and original files");
        app.Click("Back");
        app.Until(() => app.Text("Total") == "3 件", "edit preserves selection");
        var first = app.Get("Sources").FindFirst(TreeScope.Children, new PropertyCondition(Element.ControlTypeProperty, ControlType.ListItem));
        app.Pick(first);
        app.Click("Remove");
        app.Until(() => app.Text("Total") == "2 件", "remove selected only");
        Require(File.Exists(a), "removing from list must not remove file");
        app.Click("Clear");
        app.Until(() => !app.Enabled("Start"), "clear disables start");
    }

    private static void Retry()
    {
        string locked = Write(@"retry\元フォルダー\子\編集中のファイル.txt", "locked");
        string ok = Write(@"retry\これは正常.txt", "ok");
        using var app = new WindowTest(Exe, Evidence, P(@"retry\元フォルダー"), ok);
        app.Set("Destination", P("retry-out"));
        using (File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            app.Click("Start");
            Done(app, "未処理あり");
            Require(app.Text("Failures") == "1" && File.Exists(P(@"retry-out\これは正常.txt")) &&
                !File.Exists(P(@"retry-out\元フォルダー\子\編集中のファイル.txt")), "isolate locked file");
            app.Capture("desktop-failure");
            app.Resize(744, 560);
            app.Capture("desktop-failure-small");
            CheckBounds(app, "Retry");
        }
        Write(@"retry-out\これは正常.txt", "do not touch");
        app.Click("Retry");
        Done(app);
        app.Capture("desktop-recovered");
        Require(app.Text("Success") == "1" && File.ReadAllText(P(@"retry-out\これは正常.txt"), Encoding.UTF8) == "do not touch" &&
            File.ReadAllText(P(@"retry-out\元フォルダー\子\編集中のファイル.txt"), Encoding.UTF8) == "locked", "retry retains hierarchy");
    }

    private static void RetrySubset()
    {
        var x = Write(@"subset\X.txt", "x");
        var y = Write(@"subset\Y.txt", "y");
        using var app = new WindowTest(Exe, Evidence, x, y);
        app.Set("Destination", P("subset-out"));
        using (File.Open(x, FileMode.Open, FileAccess.Read, FileShare.None))
        using (File.Open(y, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            app.Click("Start");
            Done(app, "未処理あり");
            Require(app.Text("Failures") == "2", "both reported");
        }
        var first = app.Get("Details").FindFirst(TreeScope.Children,
            new PropertyCondition(Element.ControlTypeProperty, ControlType.ListItem));
        app.Pick(first);
        app.Click("Retry");
        app.Until(() => app.Text("Success") == "1" && app.Text("Failures") == "0", "one row retried");
        Done(app, "未処理あり");
        app.Capture("desktop-subset");
        Require(File.Exists(P(@"subset-out\X.txt")) && !File.Exists(P(@"subset-out\Y.txt")), "only chosen path written");
        app.Click("Retry");
        Done(app);
        Require(File.ReadAllText(P(@"subset-out\Y.txt"), Encoding.UTF8) == "y", "remaining failure available");
    }

    private static void Conflicts()
    {
        var x = Write(@"policy\文書.txt", "new");
        var old = Write(@"policy-out\文書.txt", "old");
        using var app = new WindowTest(Exe, Evidence, x);
        app.Set("Destination", P("policy-out"));
        app.Click("Start");
        Done(app, "未処理あり");
        Require(app.Text("Skips") == "1" && File.ReadAllText(old, Encoding.UTF8) == "old", "skip by default");
        app.Click("Back");
        app.Select("Both");
        app.Click("Start");
        Done(app);
        Require(File.ReadAllText(P(@"policy-out\文書 (2).txt"), Encoding.UTF8) == "new" &&
            File.ReadAllText(old, Encoding.UTF8) == "old", "keep both");
        app.Click("Back");
        app.Select("Replace");
        app.Click("Start");
        app.Dialog();
        Require(File.ReadAllText(old, Encoding.UTF8) == "old", "no replacement before confirmation");
        app.Click("Yes");
        app.Return();
        Done(app);
        Require(File.ReadAllText(old, Encoding.UTF8) == "new" && File.Exists(x), "confirmed replacement");
    }

    private static void Safety()
    {
        var a = Write(@"first\共通.txt", "A");
        var b = Write(@"second\共通.txt", "B");
        using var app = new WindowTest(Exe, Evidence, a, b);
        app.Select("MoveMode");
        app.Select("Replace");
        app.Set("Destination", P("safety-out"));
        app.Click("Start");
        app.Dialog();
        app.Click("Yes");
        app.Return();
        Done(app, "未処理あり");
        Require(File.ReadAllText(P(@"safety-out\共通.txt"), Encoding.UTF8) == "A" &&
            !File.Exists(a) && File.Exists(b), "first result retained");
        app.Capture("desktop-duplicate");
        app.Click("Retry");
        app.Dialog();
        app.Click("Yes");
        app.Return();
        Done(app);
        Require(File.ReadAllText(P(@"safety-out\共通.txt"), Encoding.UTF8) == "A" &&
            File.ReadAllText(P(@"safety-out\共通 (2).txt"), Encoding.UTF8) == "B" && !File.Exists(b),
            "both original payloads survive move retry");
    }

    private static void BlockedFolder()
    {
        var ok = Write(@"blocked\通常.txt", "ok");
        var child = Write(@"blocked\重複\階層\内容.txt", "contents");
        var existing = Write(@"blocked-out\重複", "existing");
        using var app = new WindowTest(Exe, Evidence, ok, P(@"blocked\重複"));
        app.Set("Destination", P("blocked-out"));
        app.Click("Start");
        Done(app, "未処理あり");
        var texts = app.Get("Details").FindAll(TreeScope.Descendants,
            new PropertyCondition(Element.ControlTypeProperty, ControlType.Text));
        Require(app.Text("Success") == "1" && app.Text("Failures") == "1" && app.Text("Skips") == "0" &&
            texts.Cast<Element>().Any(e => e.Current.Name.Contains("中身は検索せず")) &&
            File.Exists(child) && File.ReadAllText(P(@"blocked-out\通常.txt"), Encoding.UTF8) == "ok" &&
            File.ReadAllText(existing, Encoding.UTF8) == "existing", "whole blocked folder explained");
        app.Capture("desktop-blocked");
        var policy = app.Get("Policy");
        var expand = (ExpandCollapsePattern)policy.GetCurrentPattern(ExpandCollapsePattern.Pattern);
        expand.Expand();
        Element? choice = null;
        app.Until(() => (choice = policy.FindFirst(TreeScope.Descendants,
            new PropertyCondition(Element.NameProperty, "別名で両方残す"))) != null, "retry policy");
        app.Pick(choice!);
        if (expand.Current.ExpandCollapseState == ExpandCollapseState.Expanded) expand.Collapse();
        app.Click("Retry");
        Done(app);
        Require(File.ReadAllText(P(@"blocked-out\重複 (2)\階層\内容.txt"), Encoding.UTF8) == "contents" &&
            File.ReadAllText(existing, Encoding.UTF8) == "existing" && File.Exists(child), "intact retried tree");
    }

    private static void StaleDelete()
    {
        var a = Write(@"stale\差し替え.txt", "original");
        using var app = new WindowTest(Exe, Evidence, a);
        app.Select("DeleteMode");
        app.Select("Permanent");
        using (File.Open(a, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            app.Click("Start");
            app.Dialog();
            app.Toggle("Understood");
            app.Click("Yes");
            app.Return();
            Done(app, "未処理あり");
        }
        File.Move(a, P(@"stale\退避.txt"));
        Write(@"stale\差し替え.txt", "replaced");
        app.Click("Retry");
        app.Dialog();
        Require(!app.Enabled("Yes"), "acknowledge permanent retry separately");
        app.Toggle("Understood");
        app.Click("Yes");
        app.Return();
        app.Until(() => app.Find("Retry") is { } button && !button.Current.IsEnabled &&
            button.Current.Name == "再試行不可", "manual review only");
        Done(app, "未処理あり");
        app.Capture("desktop-replaced-source");
        Require(File.ReadAllText(a, Encoding.UTF8) == "replaced" &&
            File.ReadAllText(P(@"stale\退避.txt"), Encoding.UTF8) == "original", "replacement must survive");
    }

    private static void Cancel()
    {
        const int count = 1800;
        for (int i = 0; i < count; i++) Write($@"cancel\{i:D4}.txt");
        using var app = new WindowTest(Exe, Evidence, P("cancel"));
        app.Set("Destination", P("cancel-out"));
        app.Click("Start");
        app.Until(() => app.Find("Success") is { } element && element.Current.Name != "0" && element.Current.Name != "", "initial output");
        app.Click("Cancel");
        app.Dialog("中止の確認");
        app.Click("6"); // Win32 IDYES in this process's confirmation box
        app.Return();
        Done(app, "中止");
        app.Capture("desktop-cancelled");
        var outFiles = Directory.GetFiles(P(@"cancel-out\cancel"));
        Require(outFiles.Length > 0 && outFiles.Length < count && Directory.GetFiles(P("cancel")).Length == count &&
            !outFiles.Any(f => f.EndsWith(".part")), "cancel retains complete files only");
    }

    private static void Move()
    {
        var a = Write(@"move\報告.txt");
        var b = Write(@"move\フォルダー\資料.txt");
        using var app = new WindowTest(Exe, Evidence, a, GetDirectoryName(b)!);
        app.Select("MoveMode");
        app.Set("Destination", P("move-out"));
        app.Click("Start");
        app.Dialog();
        app.Capture("desktop-move-confirm");
        app.Click("Yes");
        app.Return();
        Done(app);
        Require(!File.Exists(a) && !File.Exists(b) && File.Exists(P(@"move-out\報告.txt")) &&
            File.Exists(P(@"move-out\フォルダー\資料.txt")), "move result");
    }

    private static void CancelRetry()
    {
        const int count = 2400;
        for (int i = 0; i < count; i++)
        {
            Write($@"pending\{i:D4}.txt", $"new {i}");
            Write($@"pending-out\pending\{i:D4}.txt", $"old {i}");
        }
        string dest = P(@"pending-out\pending");
        using var app = new WindowTest(Exe, Evidence, P("pending"));
        app.Set("Destination", P("pending-out"));
        app.Click("Start");
        Done(app, "未処理あり");
        Require(app.Text("Skips") == count.ToString("N0"), "all collisions retained");
        app.Click("Retry");
        app.Until(() => app.Text("StateText") == "実行中" && app.Text("Success") is not ("" or "0"),
            "retry started");
        app.Click("Cancel");
        app.Dialog("中止の確認");
        app.Click("6");
        app.Return();
        Done(app, "中止");
        int copied = Directory.GetFiles(dest).Length - count;
        Require(copied > 0 && copied < count && app.Text("IssueLabel") == $"未処理　{count - copied:N0} 件" &&
            app.Enabled("Retry"), "cancellation retains the exact outstanding rows");
        app.Capture("desktop-cancelled-retry");
        app.Click("Retry");
        Done(app);
        Require(Directory.GetFiles(dest).Length == count * 2, "only unfinished files retried");
        for (int i = 0; i < count; i++)
            Require(File.ReadAllText(Combine(dest, $"{i:D4}.txt"), Encoding.UTF8) == $"old {i}" &&
                File.ReadAllText(Combine(dest, $"{i:D4} (2).txt"), Encoding.UTF8) == $"new {i}", "both versions preserved");
        Console.WriteLine($"  resumed {count - copied} outstanding of {count}, no duplicates or overwrites");
    }

    private static void Delete()
    {
        var a = Write(@"delete\報告.txt");
        var b = Write(@"delete\フォルダー\資料.txt");
        using var app = new WindowTest(Exe, Evidence, a, GetDirectoryName(b)!);
        app.Select("DeleteMode");
        Require(app.Selected("Recycle"), "recycle default");
        app.Select("Permanent");
        app.Click("Start");
        app.Dialog();
        Require(!app.Enabled("Yes"), "permanent delete requires explicit acknowledgement");
        app.Capture("desktop-delete-confirm");
        app.Click("No");
        app.Return();
        Require(File.Exists(a) && File.Exists(b) && app.Selected("Recycle"), "cancel and restore default");
        app.Select("Permanent");
        app.Click("Start");
        app.Dialog();
        app.Toggle("Understood");
        app.Click("Yes");
        app.Return();
        Done(app);
        Require(!File.Exists(a) && !Directory.Exists(GetDirectoryName(b)), "confirmed delete");
        app.Click("New");
        app.Select("DeleteMode");
        Require(app.Selected("Recycle"), "fresh job goes to recycle");
    }

    private static void CrossVolume()
    {
        // Only create a new unique scratch folder on a second local NTFS volume.
        // Never enumerate or replace existing data there. All operations target our new file.
        string drive = Environment.GetEnvironmentVariable("FASTCOPY_TEST_VOLUME") ?? "";
        if (!System.Text.RegularExpressions.Regex.IsMatch(drive, @"^[D-Z]:\\$"))
            throw new Exception("Choose a second local test drive in FASTCOPY_TEST_VOLUME.");
        var info = new DriveInfo(drive);
        Require(info.DriveType == DriveType.Fixed && info.DriveFormat == "NTFS" &&
            info.Name != GetPathRoot(Root) && info.AvailableFreeSpace > 1024L * 1024 * 1024, "local NTFS test volume");
        string scratch = Combine(drive, $"FastCopyGUI-test-{Guid.NewGuid():N}");
        Require(!Directory.Exists(scratch) && !File.Exists(scratch), "new test folder");
        Directory.CreateDirectory(scratch);
        Require(!File.GetAttributes(scratch).HasFlag(FileAttributes.ReparsePoint), "regular scratch directory");
        const string name = "データ 01.bin";
        string a = P(name);
        string b = Combine(scratch, name);
        byte[] original = new byte[4 * 1024 * 1024 + 17];
        new Random(3029).NextBytes(original);
        File.WriteAllBytes(a, original);
        File.WriteAllText(a + ":extra", "stream");
        void CheckFile(string path)
        {
            Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) &&
                File.ReadAllBytes(path).SequenceEqual(original) &&
                File.ReadAllText(path + ":extra", Encoding.UTF8) == "stream", "cross-volume bytes and named stream");
        }
        try
        {
            foreach (var (source, target) in new[] { (a, b), (b, a) })
            {
                CheckFile(source);
                Require(!File.Exists(target) && !Directory.Exists(target), "unused test output");
                using var app = new WindowTest(Exe, Evidence, source);
                app.Select("MoveMode");
                app.Set("Destination", GetDirectoryName(target)!);
                app.Click("Start");
                app.Dialog();
                app.Click("Yes");
                app.Return();
                app.Until(() => app.Text("StateText") != "実行中", "file move");
                if (app.Text("StateText") != "完了") app.Capture("cross-error");
                Done(app);
                Require(!File.Exists(source), "old name gone only after moving");
                CheckFile(target);
                Console.WriteLine($"  {GetPathRoot(source)} -> {GetPathRoot(target)} verified bytes and named stream");
            }
        }
        finally
        {
            if (File.Exists(b)) { CheckFile(b); File.Delete(b); }
            Directory.Delete(scratch, false);
        }
    }

    private static void Recycle()
    {
        string folder = "FCGUI ごみ箱 " + Guid.NewGuid().ToString("N");
        string single = "FCGUI 単独 " + Guid.NewGuid().ToString("N");
        var b = Write(folder + @"\復元.txt", "Recycle GUI");
        var a = Write(single, "Recycle file");
        using var app = new WindowTest(Exe, Evidence, a, GetDirectoryName(b)!);
        app.Select("DeleteMode");
        Require(app.Selected("Recycle") && app.Text("Total") == "2 件", "mixed recycle defaults");
        app.Capture("desktop-recycle");
        app.Click("Start");
        app.Dialog();
        Require(app.Text("Heading").Contains("ごみ箱") && app.Text("Heading").StartsWith("2 件"), "confirm recycling");
        app.Capture("desktop-recycle-confirm");
        Console.WriteLine($"Recycle test {folder}");
        Console.WriteLine($"Recycle file {single}");
        app.Click("Yes");
        app.Return();
        Done(app);
        Require(!File.Exists(b) && !Directory.Exists(GetDirectoryName(b)) && !File.Exists(a) &&
            app.Text("Success") == "2", "recycled both mixed items");
    }

    private static void Progress()
    {
        const int count = 3200;
        for (int i = 0; i < count; i++) Write($@"progress\写真 {i:D5}.txt", new string('x', 512));
        using var app = new WindowTest(Exe, Evidence, P("progress"));
        app.Set("Destination", P("progress-out"));
        app.Click("Start");
        app.Until(() => app.Find("Eta")?.Current.Name.StartsWith("約") == true, "numeric ETA", 20000);
        string eta = app.Text("Eta"), finish = app.Text("Finish");
        Console.WriteLine($"Visible ETA {eta}, finish {finish}");
        Require(finish.Contains(':'), "clock time visible");
        app.Capture("desktop-progress");
        app.Click("Pause");
        app.Until(() => app.Text("StateText") == "一時停止", "paused state");
        app.Capture("desktop-paused");
        int before = Directory.GetFiles(P(@"progress-out\progress")).Length;
        Thread.Sleep(350);
        Require(before == Directory.GetFiles(P(@"progress-out\progress")).Length && before < count, "paused file count");
        app.Click("Pause");
        Done(app);
        Require(Directory.GetFiles(P(@"progress-out\progress")).Length == count, "all copied");
    }
}
