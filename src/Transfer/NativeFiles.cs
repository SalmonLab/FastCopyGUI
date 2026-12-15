using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Transfer;

internal sealed class CopyCommittedException(string message) : IOException(message);

internal static class NativeFiles
{
    private const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private const uint ReadAttributes = 0x80, DeleteAccess = 0x10000;
    private const uint ShareRead = 1, ShareWrite = 2, ShareDelete = 4;
    private const uint FailIfExists = 1, ReplaceExisting = 1;
    private const int ErrorNotSameDevice = 17;
    private const uint ProgressContinue = 0, ProgressCancel = 1;
    private const int FileDispositionInfo = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, LastWrite;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        public readonly long Size => ((long)SizeHigh << 32) + SizeLow;
        public readonly bool SameFile(Info other) =>
            Volume == other.Volume && IndexHigh == other.IndexHigh && IndexLow == other.IndexLow;
    }

    // Keep traversed directories open without FILE_SHARE_DELETE during processing.
    // A renamed folder or a switched junction must not redirect writes/deletions.
    public static SafeFileHandle PinDirectory(string path) =>
        Open(path, ReadAttributes, ShareRead | ShareWrite, true);

    private static SafeFileHandle Open(string path, uint access, uint share, bool directory)
    {
        var handle = CreateFileW(Paths.Extended(path), access, share, 0, 3,
            OpenReparsePoint | (directory ? BackupSemantics : 0), 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            Info info = Inspect(handle);
            if (info.Attributes.HasFlag(FileAttributes.Directory) != directory)
                throw new IOException("操作中に項目の種類が変わりました。");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static Info Inspect(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out Info info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        Paths.RejectLink(info.Attributes);
        return info;
    }

    // Request metadata only. This can retain an identity even for a file
    // currently held by a writer that denies data reads, moves and deletion.
    internal static Entry Observe(Entry item)
    {
        using var handle = CreateFileW(Paths.Extended(item.Source), 0, ShareRead | ShareWrite | ShareDelete,
            0, 3, OpenReparsePoint | BackupSemantics, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        return CheckIdentity(item, Inspect(handle));
    }

    private static Entry CheckIdentity(Entry item, Info info)
    {
        bool directory = info.Attributes.HasFlag(FileAttributes.Directory);
        var current = new FileIdentity(info.Volume, ((ulong)info.IndexHigh << 32) + info.IndexLow,
            Time(info.Created), directory ? 0 : Time(info.LastWrite), directory ? 0 : info.Size);
        if ((item.IsDirectory.HasValue && item.IsDirectory != directory) ||
            (item.Original.HasValue && item.Original.Value != current))
            throw new ChangedItemException();
        return item with { Original = current.Number == 0 ? null : current, IsDirectory = directory };

        static long Time(System.Runtime.InteropServices.ComTypes.FILETIME stamp) =>
            ((long)stamp.dwHighDateTime << 32) + (uint)stamp.dwLowDateTime;
    }

    // A pause or a sharing violation gives other programs time to replace a
    // path. Validate and remove the same open object. For a directory the OS
    // rejects this disposition while any children remain.
    internal static void DeleteObserved(Entry item)
    {
        using var handle = Open(item.Source, DeleteAccess | ReadAttributes, ShareRead | ShareWrite,
            item.IsDirectory == true);
        CheckIdentity(item, Inspect(handle));
        int delete = 1;
        if (!SetFileInformationByHandle(handle, FileDispositionInfo, in delete, sizeof(int)))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    // Resolve the nearest real ancestor, even when a target doesn't exist yet.
    public static string Physical(string path)
    {
        string existing = path;
        while (Paths.Attributes(existing) == null)
            existing = Path.GetDirectoryName(existing) ?? throw new DirectoryNotFoundException("ドライブが見つかりません。");
        using var handle = CreateFileW(Paths.Extended(existing), 0, ShareRead | ShareWrite | ShareDelete, 0, 3,
            OpenReparsePoint | BackupSemantics, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var name = new StringBuilder(512);
        uint n = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 0);
        if (n >= name.Capacity)
        {
            name.EnsureCapacity((int)n + 1);
            n = GetFinalPathNameByHandleW(handle, name, (uint)name.Capacity, 0);
        }
        if (n == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (n >= name.Capacity) throw new IOException("実際のパスが長すぎます。");
        string result = name.ToString();
        if (result.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) result = @"\\" + result[8..];
        else if (result.StartsWith(@"\\?\", StringComparison.Ordinal)) result = result[4..];
        return result + path[existing.Length..];
    }

    public static void Transfer(Entry item, string destination, bool move, bool replace,
        long size, Action wait, Action<long> progress, bool forceStaging = false)
    {
        string source = item.Source;
        // MoveFileEx without COPY_ALLOWED is a rename only. On a different
        // volume we need byte progress and a separate, guarded source removal.
        if (move && !forceStaging)
        {
            Observe(item);
            if (MoveFileExW(Paths.Extended(source), Paths.Extended(destination), replace ? ReplaceExisting : 0))
                return;
            int error = Marshal.GetLastWin32Error();
            if (error != ErrorNotSameDevice) throw new Win32Exception(error);
        }

        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".fc-{Guid.NewGuid():N}.part");
        bool published = false, owned = false;
        try
        {
            Info before;
            using (var input = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                before = Inspect(input);
                if (move) CheckIdentity(item, before);
                if (before.Size != size) throw new IOException("検出後に元ファイルのサイズが変わりました。");
                if (move && before.Attributes.HasFlag(FileAttributes.ReadOnly))
                    throw new IOException("読み取り専用のため元ファイルを削除できません。");

                uint Report(long total, long done, long streamSize, long streamDone, uint streamNumber,
                    uint reason, nint read, nint write, nint context)
                {
                    try
                    {
                        wait();
                        progress(Math.Min(done, size));
                        return ProgressContinue;
                    }
                    catch (OperationCanceledException) { return ProgressCancel; }
                }

                if (!CopyFileExW(Paths.Extended(source), Paths.Extended(temporary), Report, 0, 0, FailIfExists))
                {
                    int error = Marshal.GetLastWin32Error();
                    owned = error is not (80 or 183); // never remove a pre-existing file
                    wait();
                    throw new Win32Exception(error);
                }
                owned = true;
                wait();
                if (new FileInfo(temporary).Length != size)
                    throw new IOException("コピー後のファイルサイズが一致しません。");
                if (!move)
                {
                    Publish(temporary, destination, replace);
                    published = true;
                    return;
                }
                CheckStreams(source, temporary);
            }

            // Reopen with delete access before publication. Hold the exact file
            // through commit and mark that handle, never a later path occupant.
            using var remove = Open(source, DeleteAccess | ReadAttributes, ShareRead, false);
            var now = Inspect(remove);
            if (!before.SameFile(now) || before.Size != now.Size || !before.LastWrite.Equals(now.LastWrite))
                throw new IOException("コピー中に元ファイルが変更されました。");
            wait();
            Publish(temporary, destination, replace);
            published = true;
            int delete = 1;
            if (!SetFileInformationByHandle(remove, FileDispositionInfo, in delete, sizeof(int)))
                throw new CopyCommittedException("転送先への保存は完了しました。元ファイルが残っています。両方の内容を確認してください。 " +
                    new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
        finally
        {
            if (!published && owned)
            {
                try
                {
                    if (Paths.Attributes(temporary) is { } attr && !attr.HasFlag(FileAttributes.ReparsePoint))
                    {
                        if (attr.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(temporary, FileAttributes.Normal);
                        File.Delete(temporary);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"未完成の一時ファイルが残りました。{temporary}  {ex.Message}", ex);
                }
            }
        }
    }

    private static void Publish(string temporary, string destination, bool replace)
    {
        if (!MoveFileExW(Paths.Extended(temporary), Paths.Extended(destination), replace ? ReplaceExisting : 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    // A cross-volume move must not silently drop alternate NTFS streams.
    private static void CheckStreams(string source, string temporary)
    {
        using var streams = FindFirstStreamW(Paths.Extended(source), 0, out var stream, 0);
        if (streams.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            if (error is 38 or 1 or 87 or 50) return; // EOF or no stream support on source
            throw new Win32Exception(error);
        }
        do
        {
            if (stream.Name == "::$DATA") continue;
            using var check = File.OpenHandle(Paths.Extended(temporary) + stream.Name, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (RandomAccess.GetLength(check) != stream.Size)
                throw new IOException("追加データを転送できないため元ファイルを残しました。");
        } while (FindNextStreamW(streams, out stream));
        int last = Marshal.GetLastWin32Error();
        if (last != 38) throw new Win32Exception(last);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamInfo
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
        public string Name;
    }

    private sealed class StreamHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    private delegate uint ProgressCallback(long size, long done, long streamSize, long streamDone,
        uint stream, uint reason, nint read, nint write, nint context);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CopyFileExW(string source, string target, ProgressCallback callback,
        nint data, nint cancel, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool MoveFileExW(string source, string target, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, in int info, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern StreamHandle FindFirstStreamW(string file, int infoLevel, out StreamInfo data, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool FindNextStreamW(StreamHandle handle, out StreamInfo data);
    [DllImport("kernel32.dll")]
    private static extern bool FindClose(nint handle);
}
