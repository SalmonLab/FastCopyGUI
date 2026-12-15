using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Element = System.Windows.Automation.AutomationElement;

namespace Desktop;

// Calls only UI Automation patterns on windows belonging to the launched app.
// No mouse movement, keyboard injection or access to another app's controls.
internal sealed class WindowTest : IDisposable
{
    private readonly Process process;
    private readonly string evidence;
    public nint Main { get; }
    public nint Current { get; private set; }
    public bool Exited => process.HasExited;

    public WindowTest(string exe, string evidence, params string[] items)
    {
        this.evidence = evidence;
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (string path in items) start.ArgumentList.Add(path);
        process = Process.Start(start)!;
        try
        {
            Until(() => Window("FastCopyGUI") != 0, "app launch", 60000);
            Main = Current = Window("FastCopyGUI");
            Until(() => Find("Start") != null, "initial UI");
        }
        catch { Dispose(); throw; }
    }

    private nint Window(string title)
    {
        nint found = 0;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == process.Id && IsWindowVisible(hwnd))
            {
                var text = new System.Text.StringBuilder(240);
                GetWindowTextW(hwnd, text, text.Capacity);
                if (text.ToString() == title) found = hwnd;
            }
            return found == 0;
        }, 0);
        return found;
    }

    internal void Until(Func<bool> check, string requirement, int timeout = 15000)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            if (Exited) throw new InvalidOperationException($"Exited at {requirement}. Code {process.ExitCode}.");
            try { if (check()) return; }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(80);
        } while (watch.ElapsedMilliseconds < timeout);
        throw new TimeoutException(requirement);
    }

    internal Element? Find(string id)
    {
        if (Current == 0) throw new InvalidOperationException("No window");
        return Element.FromHandle(Current).FindFirst(TreeScope.Descendants, new PropertyCondition(Element.AutomationIdProperty, id));
    }

    internal Element Get(string id) => Find(id) ?? throw new InvalidOperationException($"Missing {id}");
    internal string Text(string id) => Get(id).Current.Name;
    internal bool Enabled(string id) => Get(id).Current.IsEnabled;
    internal void Click(string id)
    {
        var button = Get(id);
        if (!button.Current.IsEnabled) throw new InvalidOperationException($"Disabled {id}");
        ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    internal void Select(string id) => Pick(Get(id));
    internal void Pick(Element e, bool plus = false)
    {
        var pattern = (SelectionItemPattern)e.GetCurrentPattern(SelectionItemPattern.Pattern);
        if (plus) pattern.AddToSelection(); else pattern.Select();
    }

    internal bool Selected(string id) => ((SelectionItemPattern)Get(id)
        .GetCurrentPattern(SelectionItemPattern.Pattern)).Current.IsSelected;
    internal void Set(string id, string path) => ((ValuePattern)Get(id).GetCurrentPattern(ValuePattern.Pattern)).SetValue(path);
    internal void Toggle(string id) => ((TogglePattern)Get(id).GetCurrentPattern(TogglePattern.Pattern)).Toggle();

    internal void Dialog(string title = "実行前の確認")
    {
        Until(() => Window(title) != 0, title);
        Current = Window(title);
    }

    internal void Return()
    {
        Current = Main;
        Until(() => Element.FromHandle(Main).Current.IsEnabled, "close modal");
    }

    internal void Resize(int width, int height)
    {
        int dpi = (int)GetDpiForWindow(Current);
        SetWindowPos(Current, 0, 0, 0, width * dpi / 96, height * dpi / 96, 0x16);
        Thread.Sleep(200);
    }

    internal void Capture(string name)
    {
        Thread.Sleep(220);
        GetWindowRect(Current, out var bounds);
        int w = bounds.Right - bounds.Left, h = bounds.Bottom - bounds.Top;
        nint dc = GetWindowDC(Current), buffer = CreateCompatibleDC(dc), bitmap = CreateCompatibleBitmap(dc, w, h);
        nint old = SelectObject(buffer, bitmap);
        try
        {
            if (!PrintWindow(Current, buffer, 2)) throw new InvalidOperationException($"PrintWindow failed: {name}");
            var pixels = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(pixels));
            using var file = File.Create(Path.Combine(evidence, name + ".png"));
            png.Save(file);
        }
        finally
        {
            SelectObject(buffer, old);
            DeleteObject(bitmap);
            DeleteDC(buffer);
            ReleaseDC(Current, dc);
        }
    }

    public void Dispose()
    {
        if (!process.HasExited && Main != 0)
        {
            PostMessageW(Main, 0x10, 0, 0);
            process.WaitForExit(3000);
        }
        if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); }
        process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    private delegate bool WindowCallback(nint hwnd, nint value);
    [DllImport("user32")] private static extern bool EnumWindows(WindowCallback callback, nint arg);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(nint hwnd, System.Text.StringBuilder name, int count);
    [DllImport("user32")] private static extern bool GetWindowRect(nint hwnd, out Bounds rect);
    [DllImport("user32")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("user32")] private static extern nint GetWindowDC(nint hwnd);
    [DllImport("user32")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32", ExactSpelling = true)] private static extern bool PostMessageW(nint hwnd, int message, nint w, nint l);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
}
