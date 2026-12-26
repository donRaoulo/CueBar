using System.Runtime.InteropServices;

namespace CueBar;

/// <summary>
/// Die Claude-App fragt den Verbrauch nur ab, wenn ihr Symbol im Infobereich in den letzten 24 Stunden mit rechts
/// angeklickt wurde. CueBar schickt ihr diesen Klick einmal am Tag als Fensternachricht, die Maus bewegt sich nicht.
/// Fensterklasse und Nachricht stammen aus Electron und sind nicht dokumentiert.
/// </summary>
static class ClaudeTray
{
    static readonly TimeSpan Interval = TimeSpan.FromHours(23);

    [StructLayout(LayoutKind.Sequential)] struct IconId { public int Size; public IntPtr Window; public uint Id; public Guid Guid; }
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public int Size; public uint Time; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    /// <summary>Environment.TickCount zählt anders als LastInput die Zeit im Ruhezustand nicht mit.</summary>
    [DllImport("kernel32.dll")] static extern uint GetTickCount();
    [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref IconId id, out Native.Rect rect);

    public static void OpenDaily(Settings settings)
    {
        if (DateTimeOffset.Now - settings.TrayOpened < Interval || !MenuStaysHidden() || !Open()) return;
        settings.TrayOpened = DateTimeOffset.Now;
        settings.Save();
    }

    /// <summary>
    /// Claude zeigt nach dem Klick sein Menü nur, wenn Windows es nach vorn lässt. Das verweigert Windows, solange
    /// jemand gerade in einem anderen Programm arbeitet.
    /// </summary>
    static bool MenuStaysHidden()
    {
        var input = new LastInput { Size = Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) && unchecked(GetTickCount() - input.Time) < 60_000 && !Native.ClaudeInForeground();
    }

    static bool Open()
    {
        const uint trayMessage = 0x8001, rightButtonDown = 0x204;
        for (var host = IntPtr.Zero; (host = FindWindowEx(IntPtr.Zero, host, "Electron_NotifyIconHostWindow", null)) != IntPtr.Zero;)
        {
            if (Native.ProcessName(host) != "claude") continue;
            for (uint id = 1; id <= 20; id++)
            {
                var icon = new IconId { Size = Marshal.SizeOf<IconId>(), Window = host, Id = id };
                if (Shell_NotifyIconGetRect(ref icon, out _) == 0) return PostMessage(host, trayMessage, (IntPtr)id, (IntPtr)rightButtonDown);
            }
        }
        return false;
    }
}
