using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;

namespace CueBar;

/// <summary>
/// Schickt eine Nachricht an eine offene Sitzung der Claude-App. Dafür gibt es keine Schnittstelle, deshalb wird das Eingabefeld
/// über Tastendrücke bedient. Enter folgt nur, wenn die richtige Sitzung vorn ist und genau der gewünschte Text im Feld steht;
/// sonst könnte Enter in einer anderen Sitzung oder auf einem Freigabe-Knopf landen.
/// </summary>
public class ClaudeSender
{
    protected enum Keys { FocusMessageBox, Paste, SelectAll, Copy, End, Enter }

    /// <param name="open">Holt die Sitzung in Claude nach vorn.</param>
    /// <param name="started">Ob die Sitzung seit dem Absenden weiterarbeitet.</param>
    /// <returns>null, wenn die Sitzung losgelaufen ist, sonst der Grund für den Benutzer. Der Text liegt dann in der Zwischenablage.</returns>
    public virtual async Task<string?> Send(string title, string text, Action open, Func<bool> started)
    {
        var before = ReadClipboard();
        var problem = await TrySend(title, text, open, started);
        // Nach Erfolg bekommt der Benutzer seine Zwischenablage zurück.
        if (problem != null) WriteClipboard(text);
        else if (before != null) WriteClipboard(before);
        return problem;
    }

    async Task<string?> TrySend(string title, string text, Action open, Func<bool> started)
    {
        var manual = T(" Your answer is copied: paste it in Claude with Ctrl+V and send it with Enter.", " Deine Antwort ist kopiert: in Claude mit Strg+V einfügen und mit Enter senden.");
        open();
        if (OpensMenu(text)) return T("You need to send answers with / or @ yourself, because Claude opens a menu for them.", "Antworten mit / oder @ musst du selbst abschicken, weil Claude dazu ein Auswahlmenü öffnet.") + manual;
        if (!await Until(() => IsInFront(title), 8000)) return T("Claude did not open the session in time.", "Claude hat die Sitzung nicht rechtzeitig geöffnet.") + manual;
        // Noch gehaltene Tasten (z. B. Strg von Strg+Enter) würden die folgenden Tastendrücke verfälschen.
        if (!await Until(() => !ModifierHeld(), 3000)) return T("A key was still being held down.", "Es war noch eine Taste gedrückt.") + manual;

        var empty = false;
        for (var attempt = 0; attempt < 4 && !empty; attempt++)
        {
            await Task.Delay(400); // Claude baut die Ansicht nach dem Öffnen erst auf
            if (!IsInFront(title)) return T("Claude was no longer in front.", "Claude war nicht mehr im Vordergrund.") + manual;
            Press(Keys.FocusMessageBox);
            await Task.Delay(150);
            empty = await ReadField(300) == null;
        }
        if (!empty) return T("Claude's message box already contains text, or it was not ready.", "Im Eingabefeld von Claude steht schon etwas, oder es war nicht bereit.") + manual;

        if (!WriteClipboard(text)) return T("The clipboard is busy.", "Die Zwischenablage ist gerade belegt.") + manual;
        if (!IsInFront(title)) return T("Claude was no longer in front.", "Claude war nicht mehr im Vordergrund.") + manual;
        Press(Keys.Paste);
        await Task.Delay(300);
        if (Normal(await ReadField(1500)) != Normal(text)) return T("Pasting into Claude did not work.", "Das Einfügen in Claude hat nicht geklappt.") + manual;

        if (!IsInFront(title)) return T("Claude was no longer in front.", "Claude war nicht mehr im Vordergrund.") + manual;
        Press(Keys.End);
        Press(Keys.Enter);
        return await Until(started, 20000) ? null : T("I could not tell whether Claude received the answer. Please check in Claude.", "Ich konnte nicht feststellen, ob Claude die Antwort bekommen hat. Bitte sieh in Claude nach.");
    }

    /// <summary>Der Inhalt des aktiven Felds, null wenn es leer ist.</summary>
    async Task<string?> ReadField(int timeout)
    {
        ClearClipboard();
        Press(Keys.SelectAll);
        Press(Keys.Copy);
        await Until(() => !string.IsNullOrWhiteSpace(ReadClipboard()), timeout);
        return ReadClipboard() is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;
    }

    static bool OpensMenu(string text) => Regex.IsMatch(text, @"^\s*[/!#]|(^|\s)[/@]\S*\s*$");

    static string Normal(string? text) => Regex.Replace(text ?? "", @"\s+", " ").Trim();

    static async Task<bool> Until(Func<bool> condition, int timeout)
    {
        for (var end = Environment.TickCount64 + timeout; ; await Task.Delay(50))
        {
            if (condition()) return true;
            if (Environment.TickCount64 > end) return false;
        }
    }

    // --- Zugriff auf Windows; in Tests ersetzbar ---

    protected virtual bool IsInFront(string title) => Native.ClaudeInForeground() && Normal(Native.ForegroundTitle()) == Normal(title) + " — Claude";

    protected virtual bool ModifierHeld() => new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(key => GetAsyncKeyState(key) < 0);

    protected virtual string? ReadClipboard()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
        catch (ExternalException) { return null; }
    }

    protected virtual bool WriteClipboard(string text)
    {
        try { Clipboard.SetDataObject(text, true); return true; }
        catch (ExternalException) { return false; }
    }

    protected virtual void ClearClipboard()
    {
        try { Clipboard.Clear(); } catch (ExternalException) { }
    }

    protected virtual void Press(Keys keys)
    {
        const ushort control = 0x11, shift = 0x10;
        ushort[] sequence = keys switch
        {
            Keys.FocusMessageBox => [control, shift, 'H'], // Claudes eigenes Kürzel "Focus message box"
            Keys.Paste => [control, 'V'],
            Keys.SelectAll => [control, 'A'],
            Keys.Copy => [control, 'C'],
            Keys.End => [control, 0x23],
            _ => [0x0D],
        };
        var inputs = sequence.Select(k => Key(k, up: false)).Concat(sequence.Reverse().Select(k => Key(k, up: true))).ToArray();
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    static Input Key(ushort key, bool up) => new() { Type = 1, Key = key, Flags = (up ? 2u : 0) | (key == 0x23 ? 1u : 0) };

    // Entspricht INPUT mit KEYBDINPUT auf 64 Bit
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(12)] public uint Flags;
    }

    [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
}
