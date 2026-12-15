using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Transfer;

namespace FastCopyGUI;

public partial class PickerWindow : Window
{
    private readonly ObservableCollection<PathRow> files = new();
    private CancellationTokenSource? scan;
    private string folder = "";
    internal PathRow[] Selected { get; private set; } = [];
    internal string LastFolder => folder;

    public PickerWindow(string start)
    {
        InitializeComponent();
        Files.ItemsSource = files;
        Drives.ItemsSource = Directory.GetLogicalDrives();
        DragOver += (_, e) => e.Effects = DragDropEffects.None;
        Navigate(start);
    }

    private async void Navigate(string input)
    {
        string path;
        try { path = Paths.Normalize(input); }
        catch (Exception ex) { Hint.Text = ex.Message; return; }
        scan?.Cancel();
        var current = scan = new();
        var token = current.Token;
        Location.Text = path;
        folder = path;
        Up.IsEnabled = Path.GetDirectoryName(path) != null;
        Drives.SelectedItem = Path.GetPathRoot(path);
        files.Clear();
        ChooseCurrent.IsEnabled = false;
        AddSelected.IsEnabled = false;
        Message.Text = "読み込み中…";
        Hint.Text = "ダブルクリックでフォルダーを開きます。";
        Count.Text = "";
        try
        {
            await Task.Run(async () =>
            {
                var options = new EnumerationOptions { AttributesToSkip = FileAttributes.System | FileAttributes.Hidden,
                    IgnoreInaccessible = false, RecurseSubdirectories = false };
                if (Path.GetDirectoryName(path) != null && Directory.Exists(path))
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (!token.IsCancellationRequested) ChooseCurrent.IsEnabled = true;
                    }, System.Windows.Threading.DispatcherPriority.Normal, token);
                token.ThrowIfCancellationRequested();
                var list = new DirectoryInfo(path).EnumerateFileSystemInfos("*", options);
                foreach (var batch in list.Chunk(150))
                {
                    token.ThrowIfCancellationRequested();
                    var rows = batch.Select(i => new PathRow(i.FullName, i is DirectoryInfo,
                        i is FileInfo fi ? PathRow.Size(fi.Length) : "フォルダー")).ToArray();
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        Message.Text = "";
                        foreach (var row in rows) files.Add(row);
                        Count.Text = $"{files.Count:N0} 件";
                    }, System.Windows.Threading.DispatcherPriority.Background, token);
                }
            }, token);
            if (token.IsCancellationRequested) return;
            if (files.Count == 0) Message.Text = "表示できる項目はありません。";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            if (files.Count == 0) Message.Text = ex.Message;
            else Hint.Text = ex.Message;
        }
        finally
        {
            if (current == scan) scan = null;
            current.Dispose();
        }
    }

    private void PickerClosed(object? sender, EventArgs e) => scan?.Cancel();
    private void GoUp(object sender, RoutedEventArgs e) => Navigate(Path.GetDirectoryName(folder) ?? folder);
    private void GoTo(object sender, RoutedEventArgs e) => Navigate(Location.Text);
    private void Desktop(object sender, RoutedEventArgs e) => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
    private void Documents(object sender, RoutedEventArgs e) => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
    private void Home(object sender, RoutedEventArgs e) => Navigate(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private void DriveChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Drives.SelectedItem is string drive &&
            !string.Equals(Path.GetPathRoot(folder), drive, StringComparison.OrdinalIgnoreCase)) Navigate(drive);
    }

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        Selected = [new PathRow(folder, true)];
        DialogResult = true;
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItems.Count == 0) return;
        Selected = Files.SelectedItems.Cast<PathRow>().ToArray();
        DialogResult = true;
    }

    private void Picked(object sender, SelectionChangedEventArgs e)
    {
        int n = Files.SelectedItems.Count;
        AddSelected.IsEnabled = n > 0;
        Hint.Text = n > 0 ? $"{n:N0} 件を選択中" : "ダブルクリックでフォルダーを開きます。";
    }

    private void DoubleClicked(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Files, (DependencyObject)e.OriginalSource) is ListBoxItem { DataContext: PathRow row })
        {
            if (row.IsDirectory == true) Navigate(row.FullPath);
            else Accept(sender, e);
        }
    }

    private void LocationKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Navigate(Location.Text); e.Handled = true; }
    }

    private void FilesKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (Files.SelectedItems.Count == 1 && Files.SelectedItem is PathRow { IsDirectory: true } d)
            Navigate(d.FullPath);
        else Accept(sender, e);
        e.Handled = true;
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if ((e.Key == Key.System && e.SystemKey == Key.Up) || (e.Key == Key.Back && !Location.IsKeyboardFocusWithin))
        {
            GoUp(sender, e);
            e.Handled = true;
        }
        if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Location.Focus();
            Location.SelectAll();
            e.Handled = true;
        }
    }
}
