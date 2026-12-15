using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using Transfer;

namespace FastCopyGUI;

public partial class MainWindow : Window
{
    private readonly List<PathRow> sources = new();
    private readonly HashSet<string> known = new(StringComparer.OrdinalIgnoreCase);
    private string folder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private TransferJob? job;
    private bool ready, closeWhenDone, stopping;
    private string? activeDestination;
    private bool Editing => ready && Editor.IsVisible && job == null;

    public MainWindow(string[] args)
    {
        InitializeComponent();
        TaskbarItemInfo = new TaskbarItemInfo();
        var area = SystemParameters.WorkArea;
        Height = Math.Min(Height, area.Height - 16);
        Width = Math.Min(Width, area.Width - 16);
        Sources.ItemsSource = sources;
        Monitor.CancelRequested += () => Stop(false);
        Monitor.RetryRequested += Retry;
        Monitor.ReturnToEditor += Edit;
        refresh.Tick += (_, _) => UpdateMonitor();
        SizeChanged += (_, _) =>
        {
            bool compact = ActualHeight < 640;
            Header.Padding = compact ? new Thickness(19, 6, 19, 6) : new Thickness(26, 13, 26, 13);
            Editor.Margin = compact ? new Thickness(16, 10, 16, 10) : new Thickness(24, 16, 24, 17);
            Monitor.Compact(compact);
        };
        PreviewDragLeave += (_, _) => ClearDrag();
        DropTarget.SizeChanged += (_, _) =>
        {
            DropArt.Visibility = DropTarget.ActualHeight < 144 ? Visibility.Collapsed : Visibility.Visible;
            DropHint.Visibility = DropTarget.ActualHeight < 70 ? Visibility.Collapsed : Visibility.Visible;
        };
        ready = true;
        Loaded += (_, _) =>
        {
            UpdateEditor();
            if (args.Length > 0) AddPaths(args);
        };
    }

    private Settings OptionsNow => new(
        DeleteMode.IsChecked == true ? Permanent.IsChecked == true ? Operation.Delete : Operation.Recycle :
        MoveMode.IsChecked == true ? Operation.Move : Operation.Copy,
        Both.IsChecked == true ? Collision.KeepBoth : Replace.IsChecked == true ? Collision.Replace : Collision.Skip);

    private void ModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        Recycle.IsChecked = true;
        Skip.IsChecked = true;
        UpdateEditor();
    }

    private void OptionChanged(object sender, RoutedEventArgs e) => UpdateEditor();
    private void DestinationChanged(object sender, TextChangedEventArgs e) => UpdateEditor();
    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready) Remove.IsEnabled = Sources.SelectedItems.Count > 0;
    }

    private void UpdateEditor()
    {
        if (!ready) return;
        Settings options = OptionsNow;
        bool hasItems = sources.Count > 0;
        bool hasPath = !string.IsNullOrWhiteSpace(Destination.Text);
        Sources.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        Clear.IsEnabled = hasItems;
        Remove.IsEnabled = Sources.SelectedItems.Count > 0;
        Total.Text = $"{sources.Count:N0} 件";
        TransferOptions.Visibility = options.Transfers ? Visibility.Visible : Visibility.Collapsed;
        DeleteOptions.Visibility = options.Removes ? Visibility.Visible : Visibility.Collapsed;
        Placeholder.Visibility = hasPath ? Visibility.Collapsed : Visibility.Visible;
        DestinationTitle.Text = options.Operation == Operation.Move ? "移動先" : "コピー先";
        DeleteNote.Foreground = (Brush)FindResource(options.Operation == Operation.Delete ? "Red" : "Muted");
        DeleteNote.Text = options.Operation == Operation.Delete
            ? "ごみ箱に入りません。削除した項目は元に戻せません。"
            : "ごみ箱を利用できない場合は、完全削除せずに失敗として残します。";
        StartTitle.Text = options.Operation switch
        {
            Operation.Copy when options.Collision != Collision.Replace => "コピーを開始",
            Operation.Copy => "上書きを確認",
            Operation.Move => "移動を確認",
            Operation.Recycle => "ごみ箱へ移動",
            _ => "完全削除を確認"
        };
        Start.Background = Start.BorderBrush = (Brush)FindResource(options.Removes ? "Red" : "Blue");
        Start.IsEnabled = hasItems && (hasPath || !options.Transfers);
        Guide.Text = !hasItems ? "処理するファイルやフォルダーを追加してください。" :
            options.Removes ? "次の画面で削除対象を確認できます。" :
            !hasPath ? $"{DestinationTitle.Text}のフォルダーを指定してください。" :
            options.Collision switch
            {
                Collision.KeepBoth => "同名のファイルとフォルダーには連番を付けます。",
                Collision.Replace => "同名フォルダーはまとめ、同名ファイルは上書きします。",
                _ => "同名フォルダーはまとめ、同名ファイルはスキップします。"
            };
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        var rows = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p =>
        {
            try { return new PathRow(Paths.Normalize(p)); }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
            { return new PathRow(p); } // report the invalid row individually when starting
        }).ToArray();
        AddRows(rows);
    }

    private void AddRows(IEnumerable<PathRow> rows)
    {
        string? first = null;
        foreach (var row in rows)
        {
            if (!known.Add(row.FullPath)) continue;
            sources.Add(row.IsDirectory == null ? row : new PathRow(row.FullPath, row.IsDirectory));
            if (row.IsDirectory == null) first ??= row.FullPath;
        }
        Sources.Items.Refresh();
        UpdateEditor();
        if (first == null) return;
        string? parent = Path.GetDirectoryName(first);
        if (parent != null && Path.IsPathFullyQualified(parent)) folder = parent;
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        var picker = new PickerWindow(folder) { Owner = this };
        if (picker.ShowDialog() != true) return;
        folder = picker.LastFolder;
        AddRows(picker.Selected);
    }

    private void EmptyClick(object sender, MouseButtonEventArgs e) => AddClick(sender, e);

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        sources.Clear();
        known.Clear();
        Sources.Items.Refresh();
        UpdateEditor();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        var selected = Sources.SelectedItems.Cast<PathRow>().ToHashSet();
        foreach (var row in selected) known.Remove(row.FullPath);
        sources.RemoveAll(selected.Contains);
        Sources.Items.Refresh();
        UpdateEditor();
    }

    private void PasteClick(object sender, RoutedEventArgs e)
    {
        try { ApplyPaste(Clipboard.GetDataObject()); }
        catch (Exception ex) { Warning(ex.Message); }
    }

    internal void ApplyPaste(IDataObject? data)
    {
        if (!Editing) return;
        if (data?.GetData(DataFormats.FileDrop) is string[] paths)
            AddPaths(paths);
        else if (data?.GetData(DataFormats.UnicodeText) is string text)
        {
            var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Any(l => Path.IsPathFullyQualified(l.Trim('"')))) AddPaths(lines);
            else Guide.Text = "ファイルまたは絶対パスをコピーしてから貼り付けてください。";
        }
        else Guide.Text = "エクスプローラーで項目を選び、Ctrl + C でコピーしてください。";
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "宛先のフォルダーを選択", Multiselect = false };
        if (dialog.ShowDialog(this) == true) Destination.Text = dialog.FolderName;
    }

    private bool OverDestination(DragEventArgs e)
    {
        if (!DestinationBox.IsVisible) return false;
        var p = e.GetPosition(DestinationBox);
        return new Rect(DestinationBox.RenderSize).Contains(p);
    }

    private void DragPreview(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (!Editing || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        bool target = OverDestination(e);
        DragCover.Visibility = target ? Visibility.Collapsed : Visibility.Visible;
        Destination.Background = target ? (Brush)FindResource("SoftBlue") : Brushes.White;
    }

    private void ClearDrag()
    {
        DragCover.Visibility = Visibility.Collapsed;
        Destination.Background = Brushes.White;
    }

    private void Dropped(object sender, DragEventArgs e)
    {
        ClearDrag();
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (!Editing || e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
        if (OverDestination(e))
        {
            if (paths.Length == 1) Destination.Text = paths[0];
            else Guide.Text = "宛先欄にはフォルダーを 1 つだけドロップしてください。";
        }
        else AddPaths(paths);
        // Drag only populates the form. The shell must never remove the originals.
        e.Effects = DragDropEffects.Copy;
    }

    private void KeyboardShortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F1) { ShowHelp(sender, e); e.Handled = true; return; }
        if (!Editing) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O) AddClick(sender, e);
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V && !Destination.IsKeyboardFocusWithin)
            PasteClick(sender, e);
        else if (e.Key == Key.Delete && Sources.IsKeyboardFocusWithin) RemoveClick(sender, e);
        else return;
        e.Handled = true;
    }

    private void StartClick(object sender, RoutedEventArgs e)
    {
        if (!Editing || !Start.IsEnabled) return;
        var options = OptionsNow;
        string? path = null;
        if (options.Transfers)
        {
            try { path = Paths.Normalize(Destination.Text.Trim()); }
            catch (Exception ex) { Warning(ex.Message); Destination.Focus(); return; }
        }
        var input = sources.Select(p => p.FullPath).ToArray();
        if (!Confirm(options, input, path, false)) return;
        activeDestination = path;
        Run(TransferJob.Start(options, input, path), options, false, []);
    }

    private bool Confirm(Settings options, IReadOnlyList<string> input, string? path, bool retry)
    {
        if (options.Operation == Operation.Copy && options.Collision != Collision.Replace) return true;
        var dialog = new ConfirmWindow(this, options, input, path, retry);
        bool confirmed = dialog.ShowDialog() == true;
        Recycle.IsChecked = true;
        Skip.IsChecked = true;
        return confirmed;
    }

    private void Retry(Settings options, Issue[] selected, Issue[] carried)
    {
        if (job != null || selected.Length == 0) return;
        var items = selected.Select(i => i.Item.Scope == Scope.EmptyDirectory ?
            $"空の場合だけ整理　{i.Source}" : i.Source).ToArray();
        if (!Confirm(options, items, activeDestination, true)) return;
        Run(TransferJob.Retry(options, selected.Select(i => i.Item).ToArray()), options, true, carried);
    }

    private async void Run(TransferJob transfer, Settings settings, bool retry, Issue[] carried)
    {
        job = transfer;
        stopping = false;
        Editor.Visibility = Visibility.Collapsed;
        Monitor.Visibility = Visibility.Visible;
        Monitor.Begin(transfer, settings, activeDestination, retry);
        State("実行中", "Blue");
        refresh.Start();
        Result result = await transfer.Completion;
        refresh.Stop();
        job = null;
        Monitor.End(result, carried);
        TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
        Title = "FastCopyGUI";
        if (result.FatalError != null) State("エラー", "Red");
        else if (result.Cancelled) State("中止", "Amber");
        else if (result.Issues.Count + carried.Length > 0) State("未処理あり", "Amber");
        else State("完了", "Green");
        if (closeWhenDone) Close();
    }

    private void State(string text, string color)
    {
        StateText.Text = text;
        StateDot.Fill = (Brush)FindResource(color);
    }

    private void UpdateMonitor()
    {
        if (job == null) return;
        var p = job.Progress;
        Monitor.Render(p);
        TaskbarItemInfo.ProgressValue = p.Fraction;
        TaskbarItemInfo.ProgressState = p.Paused ? TaskbarItemProgressState.Paused :
            p.Scanned ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;
        string status = stopping ? "中止中" : p.Paused ? "一時停止" :
            p.Scanned ? $"{Math.Floor(p.Fraction * 100)}%" : $"検索中・{p.Processed:N0} 件処理";
        Title = $"{status} — FastCopyGUI";
        if (!stopping) State(p.Paused ? "一時停止" : "実行中", p.Paused ? "Amber" : "Blue");
    }

    private void Stop(bool close)
    {
        var running = job;
        if (running == null || stopping) return;
        bool paused = running.Progress.Paused;
        running.Pause(true);
        var choice = MessageBox.Show(this, "処理を中止しますか？\n完了した操作は取り消されません。未処理の項目は元の場所に残ります。",
            "中止の確認", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (running != job) return;
        if (choice != MessageBoxResult.Yes) { running.Pause(paused); return; }
        stopping = true;
        closeWhenDone = close;
        Monitor.Stopping();
        State("中止中", "Amber");
        running.Cancel();
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (job == null) return;
        e.Cancel = true;
        Stop(true);
    }

    private void Edit(bool clear)
    {
        if (clear)
        {
            ClearClick(this, new());
            Destination.Clear();
        }
        CopyMode.IsChecked = Recycle.IsChecked = Skip.IsChecked = true;
        Monitor.Visibility = Visibility.Collapsed;
        Editor.Visibility = Visibility.Visible;
        State("待機中", "Muted");
        activeDestination = null;
        UpdateEditor();
    }

    private void Warning(string message) => MessageBox.Show(this, message, "確認してください", MessageBoxButton.OK, MessageBoxImage.Warning);

    private void ShowHelp(object sender, RoutedEventArgs e) => MessageBox.Show(this,
        "1　コピー・移動・削除を選びます。\n\n" +
        "2　エクスプローラーでファイルとフォルダーをまとめて選び、ここにドロップするか Ctrl + V で貼り付けます。「追加」でも複数選択できます。Delete キーは一覧から外すだけです。\n\n" +
        "3　コピー・移動では宛先フォルダーを指定します。存在しないフォルダーは作成します。同名フォルダーは「別名で両方残す」以外ではまとめます。\n\n" +
        "4　処理中でも一時停止・中止できます。検索中の見込みは検出分です。失敗・スキップは行を選んで再試行でき、CSV に保存できます。\n\n" +
        "ごみ箱は対応する固定ドライブで利用できます。完全削除は元に戻せません。リンクやジャンクションなどはたどりません。", "FastCopyGUI の使い方",
        MessageBoxButton.OK, MessageBoxImage.Information);
}
