using System.ComponentModel;
using Transfer;

namespace FastCopyGUI;

internal sealed class PathRow(string fullPath, bool? directory = null, string? detail = null) : INotifyPropertyChanged
{
    public string FullPath { get; } = fullPath;
    public string Name { get; } = Path.GetFileName(fullPath) == "" ? fullPath : Path.GetFileName(fullPath);
    public string Detail { get; } = detail ?? Path.GetDirectoryName(fullPath) ?? "";
    public bool? IsDirectory { get; private set; } = directory;
    private static readonly SemaphoreSlim Readers = new(4);
    private bool requested;
    // Bound only for realized rows. Large selections don't cause one stat
    // for every offscreen item, and rows reached by scrolling are classified too.
    public bool? DisplayKind
    {
        get
        {
            if (!requested && IsDirectory == null)
            {
                requested = true;
                Classify();
            }
            return IsDirectory;
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    private async void Classify()
    {
        await Readers.WaitAsync();
        try
        {
            IsDirectory = await Task.Run(() => File.GetAttributes(Paths.Normalize(FullPath)).HasFlag(FileAttributes.Directory));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayKind)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            // Preserve the unknown icon. Execution reports the real error per item.
        }
        finally { Readers.Release(); }
    }

    public static string Size(double bytes)
    {
        int unit = 0;
        string[] names = ["B", "KB", "MB", "GB", "TB", "PB"];
        while (bytes >= 1024 && unit < names.Length - 1) { bytes /= 1024; unit++; }
        return $"{bytes:0.#} {names[unit]}";
    }

    public static string Title(Operation op) => op switch
    {
        Operation.Copy => "コピー", Operation.Move => "移動",
        Operation.Recycle => "ごみ箱へ移動", _ => "完全削除"
    };
    public override string ToString() => FullPath;
}
