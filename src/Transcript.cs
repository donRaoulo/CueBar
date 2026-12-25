using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CueBar;

/// <param name="Recap">Kurzfassung, die Claude am Ende der Runde geschrieben hat.</param>
/// <param name="Ask">Abschlussfrage dazu, <paramref name="Replies"/> die vorgeschlagenen Antworten.</param>
/// <param name="Question">Eingabe einer noch unbeantworteten AskUserQuestion.</param>
public record LastTurn(string? Recap, string? Ask, List<string> Replies, string? Message, JsonObject? Question);

/// <summary>Liest das Ende eines Sitzungsprotokolls. Protokolle können über 1 GB groß sein, deshalb nie die ganze Datei.</summary>
public static class Transcript
{
    const int Tail = 8 * 1024 * 1024;

    static readonly ConcurrentDictionary<string, (string? Path, DateTime Checked)> Files = [];
    static readonly ConcurrentDictionary<string, (DateTimeOffset End, string? Question)> Questions = [];

    /// <summary>
    /// Frage, mit der eine beendete Runde aufgehört hat. Die Zusammenfassung der Desktop-App (needs_action) kennt nur
    /// Runden, die sie für blockiert hält; Abschlussfragen mit Antwortvorschlägen stehen allein im Protokoll.
    /// </summary>
    public static string? OpenQuestion(string sessionId, DateTimeOffset end)
    {
        if (Questions.TryGetValue(sessionId, out var hit) && hit.End == end) return hit.Question;
        var turn = Read(sessionId);
        var lastLine = turn.Message?.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim(' ', '*', '_', '\r');
        var question = turn.Ask ?? (lastLine?.EndsWith('?') == true ? lastLine : null);
        // Direkt nach dem Rundenende kann das Protokoll noch unvollständig sein, dann nächstes Mal neu lesen.
        if (DateTimeOffset.Now - end > TimeSpan.FromSeconds(5)) Questions[sessionId] = (end, question);
        return question;
    }

    /// <summary>Letztes Lebenszeichen: Claude schreibt laufend ins Protokoll, Subagenten in den Ordner daneben.</summary>
    public static DateTimeOffset? LastActivity(string sessionId, DateTimeOffset enough)
    {
        if (Find(sessionId) is not { } path) return null;
        var last = File.GetLastWriteTimeUtc(path);
        var folder = Path.ChangeExtension(path, null);
        if (last < enough.UtcDateTime && Directory.Exists(folder))
            last = new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Select(f => f.LastWriteTimeUtc).Append(last).Max();
        return new DateTimeOffset(last).ToLocalTime();
    }

    static string? Find(string sessionId)
    {
        // Zieht eine Sitzung in einen anderen Ordner um, wandert auch das Protokoll; deshalb ab und zu neu suchen.
        if (Files.TryGetValue(sessionId, out var hit) && DateTime.UtcNow - hit.Checked < TimeSpan.FromMinutes(1)) return hit.Path;
        var path = new DirectoryInfo(Path.Combine(SessionMonitor.ConfigDir, "projects")).EnumerateDirectories()
            .Select(d => new FileInfo(Path.Combine(d.FullName, sessionId + ".jsonl")))
            .Where(f => f.Exists).MaxBy(f => f.LastWriteTimeUtc)?.FullName;
        Files[sessionId] = (path, DateTime.UtcNow);
        return path;
    }

    public static LastTurn Read(string sessionId)
    {
        string? recap = null, ask = null, message = null;
        JsonObject? question = null;
        var replies = new List<string>();
        var answered = new HashSet<string>();
        var wrapSeen = false;

        foreach (var line in TailLines(sessionId).Reverse())
        {
            if (!line.Contains("\"type\":\"assistant\"") && !line.Contains("\"type\":\"user\"")) continue;
            JsonNode? entry;
            try { entry = JsonNode.Parse(line); } catch (JsonException) { continue; }
            var type = (string?)entry?["type"];
            if (type is not ("assistant" or "user") || entry!["isSidechain"]?.GetValueKind() == JsonValueKind.True) continue;
            var content = entry["message"]?["content"];

            if (type == "user")
            {
                var results = (content as JsonArray)?.Where(c => (string?)c?["type"] == "tool_result").ToList() ?? [];
                if (results.Count == 0 && entry["isMeta"]?.GetValueKind() != JsonValueKind.True) break; // Beginn der letzten Runde
                foreach (var r in results) if ((string?)r!["tool_use_id"] is { } id) answered.Add(id);
                continue;
            }
            foreach (var part in (content as JsonArray ?? []).Reverse())
            {
                if ((string?)part?["type"] == "text") message ??= (string?)part["text"];
                if ((string?)part?["type"] != "tool_use" || part["input"] is not JsonObject input) continue;
                var name = (string?)part["name"];
                if (name == "AskUserQuestion" && !answered.Contains((string?)part["id"] ?? "")) question ??= input;
                if (name == "mcp__ccd_turn__wrap_up" && !wrapSeen)
                {
                    wrapSeen = true;
                    recap = Str(input["recap"]);
                    ask = Str(input["ask"]);
                    // Einträge mit "action" sind Knöpfe der Claude-App (Commit, PR …) und keine Antworttexte.
                    foreach (var a in input["actions"] as JsonArray ?? [])
                        if (a is JsonObject o && o["action"] == null && Str(o["label"]) is { } label) replies.Add(label);
                }
            }
        }
        return new(recap, ask, replies, message, question);
    }

    static string? Str(JsonNode? n) => n?.GetValueKind() == JsonValueKind.String ? (string?)n : null;

    static string[] TailLines(string sessionId)
    {
        try
        {
            if (Find(sessionId) is not { } path) return [];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            stream.Seek(-Math.Min(Tail, stream.Length), SeekOrigin.End);
            return new StreamReader(stream, Encoding.UTF8).ReadToEnd().Split('\n');
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
