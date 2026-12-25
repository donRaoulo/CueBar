using System.Runtime.InteropServices;
using System.Text;

namespace CueBar;

/// <summary>Ein Tastenkürzel, das in ganz Windows gilt. Modifiers wie bei RegisterHotKey: Alt 1, Strg 2, Umschalt 4.</summary>
public readonly record struct Shortcut(uint Modifiers, uint Key)
{
    const uint Alt = 1, Control = 2, Shift = 4, NoRepeat = 0x4000;

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ToUnicode(uint key, uint scan, byte[] state, StringBuilder text, int size, uint flags);

    public bool Register(IntPtr window, int id)
    {
        Unregister(window, id);
        return RegisterHotKey(window, id, Modifiers | NoRepeat, Key);
    }

    public static void Unregister(IntPtr window, int id) => UnregisterHotKey(window, id);

    public override string ToString() => ModifierText(Modifiers) + KeyText(Key);

    public static string ModifierText(uint modifiers) =>
        ((modifiers & Control) != 0 ? T("Ctrl+", "Strg+") : "") + ((modifiers & Alt) != 0 ? "Alt+" : "") + ((modifiers & Shift) != 0 ? T("Shift+", "Umschalt+") : "");

    /// <summary>Warum das Kürzel nicht taugt, oder null. Ob es frei ist, zeigt erst Register.</summary>
    public string? Problem()
    {
        if (KeyText(Key) == "") return T("This key does not work. Try a letter, for example.", "Diese Taste geht nicht. Nimm zum Beispiel einen Buchstaben.");
        if (System.Numerics.BitOperations.PopCount(Modifiers) < 2)
            return T("Hold at least two of Ctrl, Alt and Shift, otherwise other programs lose important shortcuts like Ctrl+C.", "Halte mindestens zwei von Strg, Alt und Umschalt dazu, sonst verlieren andere Programme wichtige Kürzel wie Strg+C.");
        return TypedCharacter() is { } typed ? T($"On your keyboard this types “{typed}” (Ctrl+Alt equals AltGr).", $"Damit tippst du auf deiner Tastatur „{typed}“ (Strg+Alt entspricht AltGr).") : null;
    }

    /// <summary>Das Zeichen, das die Kombination auf der aktuellen Tastatur schreibt, z. B. @ bei AltGr+Q.</summary>
    string? TypedCharacter()
    {
        if ((Modifiers & (Control | Alt)) != (Control | Alt)) return null;
        var state = new byte[256];
        state[0x11] = state[0x12] = 0x80;
        if ((Modifiers & Shift) != 0) state[0x10] = 0x80;
        var text = new StringBuilder(8);
        const uint keepKeyboardState = 4;
        var length = ToUnicode(Key, MapVirtualKey(Key, 0), state, text, text.Capacity, keepKeyboardState);
        return length != 0 && text.Length > 0 && !char.IsControl(text[0]) ? text.ToString() : null;
    }

    static string KeyText(uint key) => key switch
    {
        >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)key).ToString(),
        >= 0x60 and <= 0x69 => $"Num {key - 0x60}",
        0x7B => "", // F12 hält Windows für Debugger frei
        >= 0x70 and <= 0x87 => $"F{key - 0x6F}",
        0x20 => T("Space", "Leertaste"),
        0x21 => T("Page Up", "Bild auf"), 0x22 => T("Page Down", "Bild ab"), 0x23 => T("End", "Ende"), 0x24 => T("Home", "Pos1"),
        0x25 => T("Left", "Links"), 0x26 => T("Up", "Oben"), 0x27 => T("Right", "Rechts"), 0x28 => T("Down", "Unten"),
        0x2D => T("Insert", "Einfg"),
        >= 0xBA and <= 0xC0 or >= 0xDB and <= 0xDF or 0xE2 when (MapVirtualKey(key, 2) & 0xFFFF) is > 0x20 and var c => char.ToUpper((char)c).ToString(),
        _ => "",
    };
}
