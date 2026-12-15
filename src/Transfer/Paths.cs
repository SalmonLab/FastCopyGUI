using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Transfer;

public static class Paths
{
    internal static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    private static readonly char[] BadName = Path.GetInvalidFileNameChars();

    // Inputs are literal paths. Never glob brackets, expand environment variables
    // or turn a missing path into the current working directory.
    public static string Normalize(string input)
    {
        string path = input.Trim('"').Replace('/', '\\');
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new IOException("ドライブ名または共有名から始まる絶対パスを指定してください。");
        var root = Path.GetPathRoot(path)!;
        if (root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = root.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts.Any(p => p is "." or ".." || p.IndexOfAny(BadName) >= 0))
                throw new IOException("共有フォルダーのパスが正しくありません。");
        }
        foreach (string part in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            ValidateName(part);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    internal static void ValidateName(string name)
    {
        if (name.Length == 0 || name.Length > 255 || name.IndexOfAny(BadName) >= 0 ||
            name.EndsWith(' ') || name.EndsWith('.'))
            throw new IOException("使えない名前、末尾の空白・ピリオド、相対指定が含まれています。");
        int dot = name.IndexOf('.');
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && (stem.StartsWith("LPT") || stem.StartsWith("COM"))
                && "0123456789¹²³".Contains(stem[3])))
            throw new IOException("Windows の予約名は操作できません。");
    }

    internal static string Extended(string path) => path.StartsWith(@"\\", StringComparison.Ordinal)
        ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    internal static bool Contains(string parent, string candidate) =>
        Comparer.Equals(parent, candidate) ||
        (candidate.Length > parent.Length && candidate.StartsWith(parent, StringComparison.OrdinalIgnoreCase)
         && (parent.EndsWith('\\') || candidate[parent.Length] == '\\'));

    internal static bool HasAncestor(string path, HashSet<string> selected)
    {
        for (string? p = Path.GetDirectoryName(path); p != null; p = Path.GetDirectoryName(p))
            if (selected.Contains(p)) return true;
        return false;
    }

    internal static bool SameRoot(string a, string b) =>
        Comparer.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b));

    private static readonly string[] SystemFolders = new[]
    {
        Environment.SpecialFolder.Windows, Environment.SpecialFolder.System,
        Environment.SpecialFolder.SystemX86, Environment.SpecialFolder.ProgramFiles,
        Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData
    }.Select(Environment.GetFolderPath).Where(p => !string.IsNullOrEmpty(p)).ToArray();

    internal static void ProtectRoot(string source, Settings settings)
    {
        if (Path.GetDirectoryName(source) == null)
            throw new IOException("ドライブや共有のルート全体は指定できません。");
        if (settings.Operation == Operation.Copy) return;

        if (SystemFolders.Any(p => Contains(source, p) || Contains(p, source)) ||
            Contains(source, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ||
            (Environment.ProcessPath is string exe && Contains(source, exe)) ||
            source.Split('\\').Any(n => Comparer.Equals(n, "$Recycle.Bin") || Comparer.Equals(n, "System Volume Information")))
            throw new IOException("システム、ユーザーのホーム全体、実行中のアプリは保護されています。");
    }

    internal static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static void RejectLink(FileAttributes attributes)
    {
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("リンク・ジャンクションなどの再解析ポイントはたどりません。");
    }

    // Check existing components before creating anything. Reject DOS short
    // names on input, so aliases cannot bypass an ancestry check.
    internal static FileAttributes? CheckChain(string path)
    {
        FileAttributes? leaf = null;
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
        {
            if (Attributes(p) is not { } a) continue;
            RejectLink(a);
            if (p == path) leaf = a;
            else if (!a.HasFlag(FileAttributes.Directory))
                throw new IOException("パスの途中にファイルがあります。親フォルダーを確認してください。");
            if (p.Contains('~'))
            {
                var longName = new StringBuilder(32768);
                string extended = Extended(p);
                uint n = GetLongPathNameW(extended, longName, longName.Capacity);
                if (n == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (n >= longName.Capacity || !Comparer.Equals(extended, longName.ToString()))
                    throw new IOException("短縮パスの代わりに、正式な長い名前で追加してください。");
            }
        }
        return leaf;
    }

    internal static void EnsureFolder(string path)
    {
        CheckChain(path);
        Directory.CreateDirectory(path);
        RejectLink(File.GetAttributes(path));
    }

    internal static string Unused(string path, bool directory)
    {
        string name = Path.GetFileName(path);
        string ext = directory ? "" : Path.GetExtension(name);
        string stem = name[..(name.Length - ext.Length)];
        string parent = Path.GetDirectoryName(path)!;
        for (int i = 2; i < 1_000_000; i++)
        {
            string suffix = $" ({i})" + ext;
            int count = Math.Min(stem.Length, 255 - suffix.Length);
            if (count < 0) throw new IOException("名前が長すぎて別名を付けられません。");
            if (count > 0 && char.IsHighSurrogate(stem[count - 1])) count--;
            string candidate = Path.Combine(parent, stem[..count] + suffix);
            if (Attributes(candidate) == null) return candidate;
        }
        throw new IOException("使用できる別名が見つかりません。");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetLongPathNameW(string path, StringBuilder buffer, int size);
}
