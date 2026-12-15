using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Transfer;

namespace FastCopyGUI;

public partial class MonitorView : UserControl
{
    internal event Action<bool>? ReturnToEditor;
    internal event Action? CancelRequested;
    internal event Action<Settings, Issue[], Issue[]>? RetryRequested;
    private TransferJob? activeJob;
    private Settings settings = new(Operation.Copy);
    private string? destination;
    private Issue[] issues = [];
    private bool retrying;
    private string operation = "";
    private Brush ColorOf(string key) => (Brush)FindResource(key);

    private void ActivitySizeChanged(object sender, SizeChangedEventArgs e) => FitChart();
    private void FitChart() => Chart.Visibility = activeJob != null && Active.ActualHeight >= 237
        ? Visibility.Visible : Visibility.Collapsed;

    public MonitorView() => InitializeComponent();

    internal void Compact(bool compact)
    {
        Layout.Margin = compact ? new Thickness(16, 10, 16, 10) : new Thickness(24, 16, 24, 17);
        Top.Padding = Bottom.Padding = compact ? new Thickness(14, 9, 14, 9) : new Thickness(20, 16, 20, 16);
        Rates.Margin = compact ? new Thickness(0, 7, 0, 7) : new Thickness(0, 18, 0, 17);
        Stats.Padding = compact ? new Thickness(12, 4, 12, 4) : new Thickness(15, 10, 15, 10);
        Bar.Margin = compact ? new Thickness(0, 7, 0, 5) : new Thickness(0, 14, 0, 10);
        Bottom.Margin = new Thickness(0, compact ? 8 : 14, 0, 0);
    }

    internal void Begin(TransferJob job, Settings options, string? path, bool retry)
    {
        settings = options;
        activeJob = job;
        History.Reset();
        CurrentSpeed.Text = "";
        FitChart();
        destination = path;
        retrying = retry;
        issues = [];
        Details.ItemsSource = null;
        operation = PathRow.Title(options.Operation);
        Pause.IsEnabled = Cancel.IsEnabled = true;
        Pause.Content = "一時停止";
        Bar.Foreground = ColorOf("Blue");
        Percent.Foreground = Bar.Foreground;
        FinishLabel.Text = "完了予定";
        Footer.Text = path == null
            ? options.Operation == Operation.Recycle ? "ごみ箱に移動できない項目は残します。" : "ごみ箱を使わずに削除しています。"
            : $"宛先　{path}";
        Footer.ToolTip = Footer.Text;
        InProgress.Visibility = Active.Visibility = Visibility.Visible;
        After.Visibility = Problems.Visibility = Visibility.Collapsed;
        CurrentLabel.Text = "処理中の項目";
        Render(job.Progress);
    }

    internal void Stopping()
    {
        Pause.IsEnabled = Cancel.IsEnabled = false;
        Cancel.Content = "中止中…";
    }

    private static string Duration(TimeSpan time) => time.TotalDays >= 1
        ? $"{(int)time.TotalDays}日 {time:hh\\:mm\\:ss}" : time.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);

    internal void Render(Snapshot s, Result? result = null)
    {
        bool done = result != null;
        bool timed = settings.Transfers && s.WeighBytes;
        string prefix = retrying ? "再試行　" : "";
        Summary.Text = prefix + (s.Paused ? "一時停止中" : !Cancel.IsEnabled ? "中止しています" : operation + "中");
        Bar.IsIndeterminate = !done && !s.Scanned && !s.Paused;
        Bar.Value = s.Fraction;
        Percent.Text = s.Scanned ? $"{Math.Floor(s.Fraction * 100):0}%" : "検索中";
        Count.Text = s.Scanned
            ? $"処理済み　{s.Processed:N0} / {s.Discovered:N0} 件"
            : $"処理済み　{s.Processed:N0} 件　　検出　{s.Discovered:N0} 件";
        Volume.Text = timed ? $"転送済み　{PathRow.Size(s.Transferred)}　/　検出　{PathRow.Size(s.FoundBytes)}"
            : settings.Operation == Operation.Recycle ? "フォルダーはまとめて 1 件" : "";
        Elapsed.Text = Duration(s.Elapsed);
        Speed.Text = (timed && s.Transferred > 0 ? $"{PathRow.Size(s.BytesPerSecond)}/秒" : $"{s.ItemsPerSecond:N1} 件/秒");
        Speed.ToolTip = $"{s.ItemsPerSecond:N1} 件/秒";
        Success.Text = $"{s.Succeeded:N0}";
        Skips.Text = $"{s.Skipped:N0}";
        Failures.Text = $"{s.Failed:N0}";
        EtaLabel.Text = s.Scanned || done ? "残り時間" : "残り（検出分）";
        Eta.Text = s.Remaining is TimeSpan remaining ? $"約 {Duration(remaining)}" : "—";
        FinishLabel.Text = s.Scanned ? "完了予定" : "完了予定（検出分）";
        Finish.Text = s.Remaining is TimeSpan left
            ? DateTime.Now.Add(left).ToString(left.TotalHours >= 24 || DateTime.Now.Add(left).Date != DateTime.Today
                ? "M/d HH:mm:ss" : "HH:mm:ss") : s.Paused ? "—" : "計算中";
        if (result == null)
        {
            if (History.Sample(s) is string speed) CurrentSpeed.Text = speed;
            CurrentName.Text = string.IsNullOrEmpty(s.Current) ? "項目を検索中…" : Path.GetFileName(s.Current);
            CurrentPath.Text = Path.GetDirectoryName(s.Current);
            CurrentPath.ToolTip = s.Current;
            FileMeter.Visibility = timed && s.FileSize > 0 ? Visibility.Visible : Visibility.Collapsed;
            FileBar.Value = s.FileSize > 0 ? (double)s.FileProgress / s.FileSize : 0;
            FilePercent.Text = $"{PathRow.Size(s.FileProgress)} / {PathRow.Size(s.FileSize)}";
            Message.Text = s.Paused ? "再開すると続きから処理します。" :
                !s.Scanned ? "検索しながら処理中です。残り時間と完了予定は、ここまでに見つかった分の目安です。" :
                "平均速度から完了時刻を予測しています。一時停止中の時間は含みません。";
        }
    }

    internal void End(Result result, Issue[] carried)
    {
        activeJob = null;
        FitChart();
        Render(result.Progress, result);
        issues = [..carried, ..result.Issues];
        bool incomplete = result.Cancelled || result.FatalError != null;
        string state = result.FatalError != null ? "エラーで停止" : result.Cancelled ? "中止しました" :
            issues.Length > 0 ? "処理終了　未処理あり" : "完了しました";
        Summary.Text = $"{(retrying ? "再試行" : operation)}　{state}";
        Bar.Foreground = Percent.Foreground = ColorOf(incomplete ? "Red" : issues.Length > 0 ? "Amber" : "Green");
        if (!incomplete) { Bar.Value = 1; Percent.Text = "100%"; }
        else if (!result.Progress.Scanned) Percent.Text = "—";
        FinishLabel.Text = "終了時刻";
        Finish.Text = DateTime.Now.ToString("HH:mm:ss");
        Eta.Text = "—";
        EtaLabel.Text = "残り時間";
        InProgress.Visibility = FileMeter.Visibility = Visibility.Collapsed;
        After.Visibility = Visibility.Visible;
        OpenOutput.Visibility = destination == null ? Visibility.Collapsed : Visibility.Visible;
        Cancel.Content = "中止";
        Footer.Text = result.FatalError ?? (result.Cancelled ? "中止前に完了した操作は反映されています。" :
            carried.Length > 0 ? $"上段は今回の再試行分です。前回分が {carried.Length:N0} 件残っています。" :
            destination != null ? $"宛先　{destination}" : "処理結果を確認してください。");
        Footer.ToolTip = Footer.Text;
        if (issues.Length == 0)
        {
            CurrentLabel.Text = incomplete ? "今回の処理" : "処理結果";
            CurrentName.Text = incomplete ? "未処理の項目があります" : $"{result.Progress.Succeeded:N0} 件すべて成功しました";
            CurrentPath.Text = destination ?? (incomplete ? "完了済みの操作はそのまま反映されています。" :
                settings.Operation == Operation.Recycle ? "ごみ箱から元に戻せます。" : "完全削除を実行しました。");
            CurrentPath.ToolTip = CurrentPath.Text;
            Message.Text = result.FatalError ?? (result.Cancelled ? "中止した時点で処理を終了しました。対象を編集してやり直せます。" :
                "続けて操作するには「新しい操作」を選びます。");
            return;
        }
        Active.Visibility = Visibility.Collapsed;
        Problems.Visibility = Visibility.Visible;
        IssueLabel.Text = incomplete ? $"未処理　{issues.Length:N0} 件" : $"失敗・スキップ　{issues.Length:N0} 件";
        Details.ItemsSource = issues;
        Policy.Visibility = settings.Transfers ? Visibility.Visible : Visibility.Collapsed;
        // A retry should never preselect a destructive conflict policy.
        Policy.SelectedIndex = (int)(issues.Any(i => i.Item.RequireNewName) ||
            settings.Collision == Collision.KeepBoth || issues.All(i => i.Outcome == Outcome.Skipped)
            ? Collision.KeepBoth : Collision.Skip);
        RefreshRetry();
    }

    private void PauseClick(object sender, RoutedEventArgs e)
    {
        if (activeJob == null) return;
        bool pause = !activeJob.Progress.Paused;
        activeJob.Pause(pause);
        Pause.Content = pause ? "再開" : "一時停止";
        Render(activeJob.Progress);
    }

    private void BackClick(object sender, RoutedEventArgs e) => ReturnToEditor?.Invoke(false);
    private void NewClick(object sender, RoutedEventArgs e) => ReturnToEditor?.Invoke(true);
    private void CancelClick(object sender, RoutedEventArgs e) => CancelRequested?.Invoke();
    private void Highlight(object sender, SelectionChangedEventArgs e) => RefreshRetry();

    private void RefreshRetry()
    {
        bool selected = Details.SelectedItems.Count > 0;
        bool failures = issues.Any(i => i.CanRetry && i.Outcome == Outcome.Failed);
        Retry.IsEnabled = selected ? Details.SelectedItems.Cast<Issue>().Any(i => i.CanRetry) : issues.Any(i => i.CanRetry);
        Retry.Content = !Retry.IsEnabled ? "再試行不可" : selected ? "選択分を再試行" :
            failures ? "失敗を再試行" : "スキップ分を再試行";
        RetryHelp.Text = !Retry.IsEnabled ? "「要確認」は対象を確認して選び直してください。" :
            issues.Any(i => i.Item.RequireNewName) ? "同じ処理内で宛先が重なった項目は、別名で残します。" :
            selected ? $"{Details.SelectedItems.Count:N0} 件を選択中。要確認は除きます。" :
            "行を選ぶと、その項目だけ再試行できます。";
    }

    private void RetryClick(object sender, RoutedEventArgs e)
    {
        var selected = Details.SelectedItems.Cast<Issue>().ToHashSet();
        bool failures = issues.Any(i => i.CanRetry && i.Outcome == Outcome.Failed);
        var chosen = issues.Where(i => i.CanRetry && (selected.Count > 0 ? selected.Contains(i) :
            !failures || i.Outcome == Outcome.Failed)).ToHashSet();
        // Also clean up only the now-empty ancestors of selected failed children.
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in chosen)
            for (string? p = Path.GetDirectoryName(i.Source); p != null && parents.Add(p); p = Path.GetDirectoryName(p)) { }
        foreach (var i in issues)
            if (i.Item.Scope == Scope.EmptyDirectory && parents.Contains(i.Source)) chosen.Add(i);
        var options = settings with { Collision = chosen.All(i => i.Item.RequireNewName) ?
            Collision.KeepBoth : (Collision)Policy.SelectedIndex };
        RetryRequested?.Invoke(options, issues.Where(chosen.Contains).ToArray(), issues.Where(i => !chosen.Contains(i)).ToArray());
    }

    private void OpenOutputClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(destination)) throw new DirectoryNotFoundException("宛先のフォルダーが見つかりません。");
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = false, ArgumentList = { destination } });
        }
        catch (Exception ex) { Error(ex); }
    }

    private void CopyPathsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var list = Details.SelectedItems.Count == 0 ? issues : Details.SelectedItems.Cast<Issue>();
            Clipboard.SetText(string.Join(Environment.NewLine, list.Select(i => i.Source)));
            RetryHelp.Text = "パスをクリップボードにコピーしました。";
        }
        catch (Exception ex) { Error(ex); }
    }

    private void ExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            FileName = $"FastCopyGUI_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
            Filter = "CSV ファイル (*.csv)|*.csv", OverwritePrompt = true, DefaultExt = ".csv"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            SaveCsv(dialog.FileName, operation, issues);
            RetryHelp.Text = "CSV に保存しました。";
        }
        catch (Exception ex) { Error(ex); }
    }

    internal static void SaveCsv(string path, string action, IEnumerable<Issue> issues)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true, true));
        writer.WriteLine("操作,結果,処理元,宛先,理由");
        foreach (var i in issues)
            writer.WriteLine(string.Join(',', new[] { action, i.Status, i.Source, i.Target ?? "", i.Reason }.Select(Cell)));
        static string Cell(string text)
        {
            if (text.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') text = "'" + text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
    }

    private void Error(Exception ex) => MessageBox.Show(Window.GetWindow(this), ex.Message, "操作できませんでした",
        MessageBoxButton.OK, MessageBoxImage.Warning);
}
