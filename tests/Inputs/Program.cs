using System.Reflection;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Text;
using FastCopyGUI;
using Transfer;
using static System.IO.Path;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false, true);
        string repo = GetFullPath(Combine(AppContext.BaseDirectory, "../../../../.."));
        if (!File.Exists(Combine(repo, "FastCopyGUI.sln"))) throw new Exception("Project root missing");
        string id = "inputs-" + Guid.NewGuid().ToString("N");
        string root = Combine(repo, "artifacts", id);
        Paths.CheckChain(root);
        string a = Combine(root, "作品 [01].txt");
        string b = Combine(root, "フォルダー");
        string c = Combine(root, "空白 を含む.txt");
        string d = Combine(root, "別 フォルダー");
        string target = Combine(root, "出力");
        foreach (string dir in new[] { b, d, target }) Directory.CreateDirectory(dir);
        File.WriteAllText(a, "A");
        File.WriteAllText(c, "C");

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources = new ResourceDictionary { Source = new Uri("pack://application:,,,/FastCopyGUI;component/Theme.xaml") };
        var window = new MainWindow([]) { ShowActivated = false, ShowInTaskbar = false, Left = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            window.Show();
            window.UpdateLayout();
            app.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Drop(window, window.DropTarget, [a, b]);
            Require(window.Sources.Items.Count == 2 && File.Exists(a) && Directory.Exists(b), "drop registers mixed inputs only");
            Drop(window, window.DestinationBox, [target]);
            Require(window.Destination.Text == target && window.Sources.Items.Count == 2 && window.Start.IsEnabled, "target drop");
            Drop(window, window.DestinationBox, [b, d]);
            Require(window.Destination.Text == target, "multiple targets rejected");
            window.ApplyPaste(new DataObject(DataFormats.FileDrop, new string[] { a, b, c, d }));
            Require(window.Sources.Items.Count == 4, "file clipboard format and deduplication");
            window.ApplyPaste(new DataObject(DataFormats.UnicodeText, $"\"{a}\"\r\n\"{Combine(root, "追加.txt")}\""));
            Require(window.Sources.Items.Count == 5, "Explorer quoted multi-line paths");

            var large = Enumerable.Range(0, 10000).Select(i => Combine(root, $"{i:D5}.txt")).ToArray();
            var watch = Stopwatch.StartNew();
            window.ApplyPaste(new DataObject(DataFormats.FileDrop, large));
            window.UpdateLayout();
            watch.Stop();
            Require(window.Sources.Items.Count == 10005, "all explicit paths added");
            Require(window.Sources.ItemContainerGenerator.ContainerFromIndex(9999) == null, "virtualized large list");
            Console.WriteLine($"  10,000 new inputs + layout: {watch.ElapsedMilliseconds} ms");

            string csv = Combine(root, "エラー.csv");
            MonitorView.SaveCsv(csv, "コピー", [new Issue(new Entry(a, target), Outcome.Failed, "ロック中,\"確認\"\r\n再試行"),
                new Issue(new Entry("=1+1", null), Outcome.Skipped, "同名")]);
            string content = File.ReadAllText(csv, new UTF8Encoding(false, true));
            Require(content.Contains("\"ロック中,\"\"確認\"\"\r\n再試行\"") && content.Contains("\"'=1+1\"")
                && content.Contains("作品 [01].txt") && File.ReadAllBytes(csv).Take(3).SequenceEqual(Encoding.UTF8.Preamble.ToArray()),
                "CSV quoting, formula neutralization, UTF-8");

            var picker = new PickerWindow(root) { ShowActivated = false, ShowInTaskbar = false, Left = -20000,
                WindowStartupLocation = WindowStartupLocation.Manual };
            bool beforeList = false;
            picker.ChooseCurrent.IsEnabledChanged += (_, _) =>
            {
                if (picker.ChooseCurrent.IsEnabled && picker.Files.Items.Count == 0) beforeList = true;
            };
            picker.Show();
            watch.Restart();
            while (picker.Files.Items.Count == 0 && watch.Elapsed < TimeSpan.FromSeconds(10))
            {
                app.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(10);
            }
            Require(beforeList && picker.Files.Items.Count == 6, "folder selection ready before child listing");
            picker.Close();
            CheckProvisionalEstimate(window, a, b, target);
        }
        catch (Exception ex) { Console.WriteLine("FAIL " + ex); return 1; }
        finally
        {
            window.Close();
            app.Shutdown();
        }
        if (GetFullPath(root) != Combine(repo, "artifacts", id)) throw new Exception("Unexpected test path");
        Paths.CheckChain(root);
        Directory.Delete(root, true);
        return 0;
    }

    private static void Require(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    private static void CheckProvisionalEstimate(MainWindow window, string first, string folder, string target)
    {
        using var scanning = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var options = new Settings(Operation.Copy);
        var job = TransferJob.Start(options, [first, folder], target, new(BeforeEnumeration: _ =>
        {
            scanning.Set();
            release.Wait(TimeSpan.FromSeconds(20));
        }));
        var view = window.Monitor;
        window.Editor.Visibility = Visibility.Collapsed;
        view.Visibility = Visibility.Visible;
        view.Begin(job, options, target, false);
        try
        {
            if (!scanning.Wait(TimeSpan.FromSeconds(10)) ||
                !SpinWait.SpinUntil(() => job.Progress.Remaining.HasValue, 6000))
                throw new Exception("no estimate while another folder is still being read");
            view.Render(job.Progress);
            window.UpdateLayout();
            Require(view.Eta.IsVisible && view.Eta.Text.StartsWith("約") && view.Finish.Text.Contains(':') &&
                view.EtaLabel.Text.Contains("検出分") && view.FinishLabel.Text.Contains("検出分") &&
                view.Percent.Text == "検索中" && view.Bar.IsIndeterminate && view.Success.Text == "1" &&
                File.Exists(Combine(target, GetFileName(first))), "search view distinguishes provisional ETA from total");
            job.Pause(true);
            view.Render(job.Progress);
            Require(view.Eta.Text == "—" && view.Finish.Text == "—", "paused estimate hidden");
        }
        finally
        {
            job.Pause(false);
            release.Set();
        }
        var result = job.Completion.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        view.End(result, []);
        Require(view.Percent.Text == "100%" && !view.Bar.IsIndeterminate && view.Success.Text == "2" &&
            result.Issues.Count == 0 && Directory.Exists(Combine(target, GetFileName(folder))),
            "search view finishes with final counts");
    }

    private static void Drop(MainWindow window, FrameworkElement target, string[] files)
    {
        // Construct WPF's event with a real FileDrop data object and dispatch it
        // through the main window. Do not replace the user's clipboard or move the pointer.
        window.UpdateLayout();
        var data = new DataObject(DataFormats.FileDrop, files);
        var point = target.TranslatePoint(new Point(20, 15), window);
        var constructor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(c => c.GetParameters().Length == 5);
        foreach (var kind in new[] { DragDrop.PreviewDragOverEvent, DragDrop.PreviewDropEvent })
        {
            var args = (DragEventArgs)constructor.Invoke([data, DragDropKeyStates.LeftMouseButton,
                DragDropEffects.Copy | DragDropEffects.Move, window, point]);
            args.RoutedEvent = kind;
            window.RaiseEvent(args);
            if (!args.Handled || args.Effects == DragDropEffects.Move) throw new Exception("unexpected drop effect");
        }
    }
}
