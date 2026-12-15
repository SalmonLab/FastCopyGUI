using System.Runtime.InteropServices;

namespace Transfer;

/// <summary>Requests a recycle operation only. Never calls Shell DeleteItem or RemoveItem.</summary>
internal static class RecycleBin
{
    private static readonly Guid BinId = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");
    private static readonly Guid TransferHandler = new("D5E346A1-F753-4932-B403-4574800E2498");
    private static readonly Guid ShellId = typeof(IShellItem).GUID;
    private static readonly Guid TransferId = typeof(ITransferSource).GUID;

    // Use a separate STA from the window. Pass one complete item to the shell,
    // so a folder stays restorable as a unit without walking its contents here.
    public static void Send(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new IOException("この場所のごみ箱を確認できません。元の項目を残しました。");

        IShellItem? source = null, parent = null, bin = null, recycled = null;
        ITransferSource? transfer = null;
        try
        {
            SHCreateItemFromParsingName(path, 0, ShellId, out source);
            source.GetParent(out parent);
            parent.BindToHandler(0, TransferHandler, TransferId, out transfer);
            SHGetKnownFolderItem(BinId, 0, 0, ShellId, out bin);
            int result = transfer.RecycleItem(source, bin, 0x80, out recycled);
            if (result < 0) Marshal.ThrowExceptionForHR(result);
            if (recycled is null || File.Exists(path) || Directory.Exists(path))
                throw new IOException($"ごみ箱への移動を確認できませんでした（0x{result:X8}）。");
        }
        finally
        {
            Release(recycled);
            Release(bin);
            Release(transfer);
            Release(parent);
            Release(source);
        }
    }

    private static void Release(object? obj)
    {
        if (obj != null) Marshal.ReleaseComObject(obj);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid,
        out IShellItem item);

    [DllImport("shell32.dll", ExactSpelling = true, PreserveSig = false)]
    private static extern void SHGetKnownFolderItem(in Guid folder, uint flags, nint token, in Guid iid,
        out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid iid, out ITransferSource source);
        void GetParent(out IShellItem parent);
    }

    [ComImport, Guid("00ADB003-BDE9-45C6-8E29-D09F9353E108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITransferSource
    {
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetProperties(nint properties);
        void OpenItem(IShellItem item, uint flags, in Guid iid, out nint obj);
        void MoveItem(IShellItem item, IShellItem parent, nint name, uint flags, out IShellItem moved);
        [PreserveSig]
        int RecycleItem(IShellItem item, IShellItem parent, uint flags, out IShellItem? recycled);
    }
}
