using System.Runtime.InteropServices;
using System.Text;

namespace CueBar;

static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; public readonly int Width => Right - Left; public readonly int Height => Bottom - Top; }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        public uint Size, Usage, Pid; public IntPtr HeapId; public uint ModuleId, Threads, ParentPid; public int Priority; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int max);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32First(IntPtr s, ref ProcessEntry e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32Next(IntPtr s, ref ProcessEntry e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);

    public static string ForegroundTitle()
    {
        var title = new StringBuilder(512);
        GetWindowText(GetForegroundWindow(), title, title.Capacity);
        return title.ToString();
    }

    public static bool ClaudeInForeground() => ProcessName(GetForegroundWindow()) == "claude";

    /// <summary>Kleingeschrieben, leer bei einem inzwischen beendeten Prozess.</summary>
    public static string ProcessName(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var pid);
        try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); return p.ProcessName.ToLowerInvariant(); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return ""; }
    }

    static readonly IntPtr Topmost = new(-1);
    const uint NoSize = 1, NoMove = 2, NoActivate = 0x10;

    public static void MoveTopmost(IntPtr h, int x, int y) => SetWindowPos(h, Topmost, x, y, 0, 0, NoSize | NoActivate);

    /// <summary>Setzt das Fenster mittig über die Anzeige, ohne dass es aus dem Bildschirm ragt.</summary>
    public static void PlaceAbove(IntPtr h, Rect anchor)
    {
        GetWindowRect(h, out var me);
        var screen = MonitorRect(h);
        var gap = (int)(12 * GetDpiForWindow(h) / 96.0);
        var x = Math.Clamp(anchor.Left + anchor.Width / 2 - me.Width / 2, screen.Left + gap, screen.Right - me.Width - gap);
        MoveTopmost(h, x, Math.Max(screen.Top + gap, anchor.Top - me.Height - gap));
    }

    /// <summary>Hebt das Fenster nur an, wenn die Taskleiste tatsächlich darüber liegt; so bleibt es unter Startmenü und Co.</summary>
    public static void RaiseAbove(IntPtr h, IntPtr taskbar)
    {
        const uint previous = 3;
        for (var w = GetWindow(h, previous); w != IntPtr.Zero; w = GetWindow(w, previous))
            if (w == taskbar) { SetWindowPos(h, Topmost, 0, 0, 0, 0, NoSize | NoMove | NoActivate); return; }
    }

    public static IntPtr NotificationArea(IntPtr taskbar) => FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);

    public static Rect MonitorRect(IntPtr h)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(MonitorFromWindow(h, 2), ref info);
        return info.Monitor;
    }

    public static bool FullscreenAppOn(IntPtr taskbar)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || MonitorFromWindow(fg, 2) != MonitorFromWindow(taskbar, 2)) return false;
        var name = new StringBuilder(128);
        GetClassName(fg, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow") return false;
        GetWindowRect(fg, out var r);
        var m = MonitorRect(fg);
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    /// <summary>Kein Eintrag in Alt+Tab; ein Klick auf die Anzeige nimmt dem aktiven Programm nicht den Fokus.</summary>
    public static void MakeToolWindow(IntPtr h, bool noActivate)
    {
        const int exStyle = -20, toolWindow = 0x80, noActivateStyle = 0x08000000;
        SetWindowLongPtr(h, exStyle, new IntPtr(GetWindowLongPtr(h, exStyle).ToInt64() | toolWindow | (noActivate ? noActivateStyle : 0L)));
    }

    public static void RoundCorners(IntPtr h)
    {
        var round = 2;
        DwmSetWindowAttribute(h, 33, ref round, sizeof(int));
    }

    /// <summary>Holt das Fenster nach vorn, in dem der Prozess läuft (Terminal oder Editor), über die Kette der Elternprozesse.</summary>
    public static bool FocusHostWindow(int pid)
    {
        var parents = new Dictionary<uint, uint>();
        var snap = CreateToolhelp32Snapshot(2, 0);
        var e = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        for (var ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e)) parents[e.Pid] = e.ParentPid;
        CloseHandle(snap);

        var current = (uint)pid;
        for (var depth = 0; depth < 8 && parents.TryGetValue(current, out var parent); depth++, current = parent)
        {
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById((int)current);
                if (p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return false;
                if (p.MainWindowHandle == IntPtr.Zero) continue;
                if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9);
                return SetForegroundWindow(p.MainWindowHandle);
            }
            catch (ArgumentException) { return false; }
        }
        return false;
    }
}
