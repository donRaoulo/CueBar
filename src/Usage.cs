using System.IO;
using System.Text.Json;

namespace CueBar;

/// <summary>Verbrauch des Claude-Kontingents in Prozent, so wie ihn die Desktop-App zuletzt notiert hat.</summary>
public record Usage(int? FiveHours, int Week, DateTimeOffset At)
{
    /// <summary>
    /// Die Desktop-App schreibt mindestens alle 15 Minuten, solange sie läuft und ihre Abfrage nicht pausiert (siehe ClaudeTray).
    /// </summary>
    public bool Outdated => DateTimeOffset.Now - At > TimeSpan.FromMinutes(20);

    public static Usage? Read()
    {
        try
        {
            var file = SessionMonitor.DesktopStores().Select(s => new FileInfo(Path.Combine(s, "plan-usage-history.json")))
                .Where(f => f.Exists).MaxBy(f => f.LastWriteTimeUtc);
            if (file == null) return null;
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            var last = doc.RootElement.GetProperty("samples").EnumerateArray().Last();
            var at = DateTimeOffset.FromUnixTimeMilliseconds(last.GetProperty("t").GetInt64()).ToLocalTime();
            var values = last.GetProperty("u");
            var age = DateTimeOffset.Now - at;
            if (age > TimeSpan.FromDays(7)) return null;
            // Nach 5 Stunden ist das kurze Fenster sicher zurückgesetzt, der alte Wert wäre falsch.
            return new(age < TimeSpan.FromHours(5) ? values.GetProperty("fh").GetInt32() : null, values.GetProperty("sd").GetInt32(), at);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }
}
