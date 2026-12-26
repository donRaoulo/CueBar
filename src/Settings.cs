using System.IO;
using System.Text.Json;

namespace CueBar;

/// <summary>Liegt neben der EXE, damit die App ohne Installation auskommt.</summary>
public class Settings
{
    public double RecentHours { get; set; } = 4;
    /// <summary>Abstand zum Infobereich in Pixeln, durch Ziehen einstellbar.</summary>
    public int Offset { get; set; }
    public bool Notify { get; set; } = true;
    public bool Hotkey { get; set; } = true;
    public Shortcut Shortcut { get; set; } = DefaultShortcut;
    public static Shortcut DefaultShortcut => new(3, 'W'); // Strg+Alt+W
    /// <summary>Wann CueBar zuletzt das Symbol der Claude-App angeklickt hat, siehe ClaudeTray.</summary>
    public DateTimeOffset? TrayOpened { get; set; }
    /// <summary>Muss mit dem Header im Hook-Eintrag in ~/.claude/settings.json übereinstimmen.</summary>
    public string Token { get; set; } = "";

    static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public static class Autostart
{
    static string LinkPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "CueBar.lnk");

    public static bool Enabled
    {
        get => File.Exists(LinkPath);
        set
        {
            if (!value) { File.Delete(LinkPath); return; }
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            var link = shell.CreateShortcut(LinkPath);
            link.TargetPath = Environment.ProcessPath;
            link.WorkingDirectory = AppContext.BaseDirectory;
            link.Save();
        }
    }
}
