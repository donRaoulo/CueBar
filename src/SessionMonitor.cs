using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace CueBar;

public enum SessionState { Waiting, Running, Finished }

/// <param name="Blocking">Claude steht still, bis der Benutzer antwortet (im Gegensatz zu einer offenen Bitte nach Ende der Runde).</param>
/// <param name="Background">Die Runde ist beendet, im Hintergrund läuft aber noch etwas.</param>
/// <param name="Stalled">Arbeitet laut Status, gibt aber seit <see cref="SessionMonitor.StallAfter"/> kein Lebenszeichen.</param>
/// <param name="UniqueTitle">Kein anderes offenes Gespräch heißt genauso; nur dann ist das Fenster in Claude am Titel erkennbar.</param>
/// <param name="HostId">Kennung in der Desktop-App (local_…), null bei Terminal-Sitzungen.</param>
public record SessionInfo(string Id, string Title, string Folder, SessionState State, string Detail,
    DateTimeOffset Since, bool Blocking, string? HostId, int? Pid, bool Background = false, bool Stalled = false, bool UniqueTitle = true);

/// <summary>
/// Liest den Sitzungsstatus aus zwei lokalen Quellen (nur lesend):
///  - ~/.claude/sessions/&lt;pid&gt;.json : laufende Prozesse mit status busy | idle | waiting
///  - claude-code-sessions/**/local_*.json : Metadaten der Desktop-App (Titel, letzte Runde, offene Bitte)
/// Beide Formate sind nicht dokumentiert; dokumentiert ist nur "claude agents --json" mit denselben Statuswerten.
/// </summary>
public sealed class SessionMonitor
{
    record Live(int Pid, string SessionId, string? HostId, string? Name, string Cwd, string? Status, string? WaitingFor,
        DateTimeOffset? StatusSince, bool Prompted, long? ProcStart);

    record Desktop(string HostId, string CliId, string? Title, string Cwd, bool Archived, DateTimeOffset? LastEdge,
        string? NeedsAction, bool GoesOn);

    public static string ConfigDir { get; } = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir
        ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    public static readonly TimeSpan StallAfter = TimeSpan.FromMinutes(15);

    readonly string _sessionsDir = Path.Combine(ConfigDir, "sessions");
    readonly Dictionary<string, (DateTime Stamp, Live? Value)> _liveCache = [];
    readonly Dictionary<string, (DateTime Stamp, Desktop? Value)> _desktopCache = [];
    // Terminal-Sitzungen hinterlassen keine Metadaten; ihr Ende merkt sich die App selbst.
    readonly Dictionary<string, SessionInfo> _terminalSeen = [];

    public List<SessionInfo> Read(TimeSpan recent)
    {
        var now = DateTimeOffset.Now;
        var live = ReadFiles(LiveFiles(), _liveCache, ParseLive).Where(IsAlive).ToList();
        var desktop = ReadFiles(DesktopFiles(), _desktopCache, ParseDesktop)
            .GroupBy(d => d.HostId).ToDictionary(g => g.Key, g => g.MaxBy(d => d.LastEdge)!);
        var result = new List<SessionInfo>();

        foreach (var s in live)
        {
            var meta = s.HostId != null ? desktop.GetValueOrDefault(s.HostId) : null;
            if (meta?.Archived == true && s.Status is not ("busy" or "waiting")) continue;
            if (Classify(s, meta, now) is { } info) result.Add(info);
        }

        var liveHosts = live.Select(s => s.HostId).ToHashSet();
        foreach (var d in desktop.Values)
        {
            if (d.Archived || liveHosts.Contains(d.HostId) || d.LastEdge is not { } end) continue;
            result.Add(AfterTurn(d.CliId, d.Title, d.Cwd, d.HostId, null, end, d.NeedsAction));
        }

        var liveIds = live.Select(s => s.SessionId).ToHashSet();
        foreach (var info in result.Where(i => i.HostId == null)) _terminalSeen[info.Id] = info;
        foreach (var (id, last) in _terminalSeen.ToList())
        {
            if (liveIds.Contains(id)) continue;
            var ended = last.Pid == null ? last
                : last with { State = SessionState.Finished, Detail = T("ended", "beendet"), Blocking = false, Pid = null,
                    Since = last.State == SessionState.Finished ? last.Since : now };
            if (now - ended.Since > recent) { _terminalSeen.Remove(id); continue; }
            _terminalSeen[id] = ended;
            result.Add(ended);
        }

        var sameTitle = desktop.Values.Where(d => !d.Archived).GroupBy(d => d.Title?.Trim()).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return result
            .Where(i => i.State == SessionState.Running || i.Blocking || now - i.Since <= recent)
            .Select(i => Refine(i, now) with { UniqueTitle = !sameTitle.Contains(i.Title.Trim()) })
            .OrderBy(i => i.State).ThenByDescending(i => i.Blocking).ThenByDescending(i => i.Since)
            .ToList();
    }

    static SessionInfo Refine(SessionInfo s, DateTimeOffset now)
    {
        if (s.State == SessionState.Finished || s.Background)
            return Transcript.OpenQuestion(s.Id, s.Since) is { } question ? s with { State = SessionState.Waiting, Detail = question, Background = false } : s;
        if (s.State != SessionState.Running || now - s.Since < StallAfter) return s;
        try
        {
            return Transcript.LastActivity(s.Id, now - StallAfter) is { } last && now - last >= StallAfter
                ? s with { Stalled = true, Detail = T($"no activity for {(int)(now - last).TotalMinutes} min", $"seit {(int)(now - last).TotalMinutes} Min. keine Aktivität") } : s;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return s; }
    }

    static SessionInfo? Classify(Live s, Desktop? meta, DateTimeOffset now)
    {
        var title = meta?.Title ?? s.Name;
        var since = s.StatusSince ?? now;
        SessionInfo Make(SessionState state, string detail, bool blocking = false) =>
            new(s.SessionId, TitleOr(title, s.Cwd), FolderName(s.Cwd), state, detail, since, blocking, s.HostId, s.Pid);

        switch (s.Status)
        {
            case "waiting": return Make(SessionState.Waiting, WaitingText(s.WaitingFor), true);
            case "busy": return Make(SessionState.Running, "");
        }

        // idle: Hat dieser Prozess schon eine Runde gemacht, gilt sein eigener Zeitstempel.
        // Sonst wurde die Sitzung nur geöffnet, dann zählt das Ende der letzten Runde.
        var end = s.Prompted ? s.StatusSince : meta?.LastEdge;
        if (end is not { } finished) return null;
        // Die Desktop-App schreibt ihre Zusammenfassung kurz nach dem Rundenende; bis dahin gehört sie zur vorigen Runde.
        var current = meta?.LastEdge is { } edge && edge >= finished - TimeSpan.FromSeconds(5);
        if (current && meta!.GoesOn)
        {
            since = finished;
            return Make(SessionState.Running, T("still working in the background", "arbeitet im Hintergrund weiter")) with { Background = true };
        }
        return AfterTurn(s.SessionId, title, s.Cwd, s.HostId, s.Pid, finished, current ? meta!.NeedsAction : null);
    }

    static SessionInfo AfterTurn(string id, string? title, string cwd, string? host, int? pid, DateTimeOffset end, string? needs) =>
        string.IsNullOrWhiteSpace(needs)
            ? new(id, TitleOr(title, cwd), FolderName(cwd), SessionState.Finished, "", end, false, host, pid)
            : new(id, TitleOr(title, cwd), FolderName(cwd), SessionState.Waiting, needs.Trim().TrimStart('-', ' '), end, false, host, pid);

    static string WaitingText(string? reason) => reason switch
    {
        "permission prompt" => T("needs your permission", "braucht deine Freigabe"),
        "input needed" => T("has a question for you", "hat eine Frage an dich"),
        "sandbox request" => T("needs network permission", "braucht eine Netzwerkfreigabe"),
        "worker request" => T("A subagent needs your permission", "Ein Subagent braucht deine Freigabe"),
        "dialog open" => T("A dialog is open", "Ein Dialog ist offen"),
        _ => T("is waiting for your input", "wartet auf deine Eingabe"),
    };

    static string TitleOr(string? title, string cwd) => string.IsNullOrWhiteSpace(title) ? FolderName(cwd) : title;

    static string FolderName(string cwd) =>
        cwd.Contains("scratch-workspaces", StringComparison.OrdinalIgnoreCase) ? T("No folder", "Ohne Ordner")
        : Path.GetFileName(cwd.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : cwd;

    IEnumerable<string> LiveFiles() =>
        Directory.Exists(_sessionsDir) ? Directory.EnumerateFiles(_sessionsDir, "*.json") : [];

    /// <summary>Datenordner der Claude-Desktop-App, je nach Installationsart an anderer Stelle.</summary>
    public static IEnumerable<string> DesktopStores()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var root in new[] { Path.Combine(local, "Claude-Data"), Path.Combine(roaming, "Claude"), Path.Combine(local, "Packages") }.Where(Directory.Exists))
        {
            IEnumerable<string> stores = Path.GetFileName(root) switch
            {
                "Claude-Data" => Directory.EnumerateDirectories(root),
                "Packages" => Directory.EnumerateDirectories(root, "Claude_*").Select(p => Path.Combine(p, "LocalCache", "Roaming", "Claude")),
                _ => [root],
            };
            foreach (var store in stores) yield return store;
        }
    }

    static IEnumerable<string> DesktopFiles() =>
        DesktopStores().Select(s => Path.Combine(s, "claude-code-sessions")).Where(Directory.Exists)
            .SelectMany(s => Directory.EnumerateFiles(s, "local_*.json", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }));

    /// <summary>Parst nur geänderte Dateien. Ist eine gerade halb geschrieben, bleibt der letzte gute Stand gültig.</summary>
    static List<T> ReadFiles<T>(IEnumerable<string> files, Dictionary<string, (DateTime Stamp, T? Value)> cache, Func<JsonElement, T?> parse) where T : class
    {
        var present = new HashSet<string>();
        try
        {
            foreach (var file in files)
            {
                present.Add(file);
                var stamp = File.GetLastWriteTimeUtc(file);
                if (cache.TryGetValue(file, out var hit) && hit.Stamp == stamp) continue;
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var doc = JsonDocument.Parse(stream);
                    cache[file] = (stamp, parse(doc.RootElement));
                }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Values(); }
        foreach (var gone in cache.Keys.Where(k => !present.Contains(k)).ToList()) cache.Remove(gone);
        return Values();

        List<T> Values() => cache.Values.Select(v => v.Value).OfType<T>().ToList();
    }

    static Live? ParseLive(JsonElement j)
    {
        if (Num(j, "pid") is not { } pid || Str(j, "sessionId") is not { } id) return null;
        return new((int)pid, id, Str(j, "hostSessionId"), Str(j, "name"), Str(j, "cwd") ?? "", Str(j, "status"), Str(j, "waitingFor"),
            Time(j, "statusUpdatedAt"), Num(j, "promptedAt") != null, Num(j, "procStart"));
    }

    static Desktop? ParseDesktop(JsonElement j)
    {
        if (Str(j, "sessionId") is not { } id) return null;
        string? needs = null;
        var goesOn = false;
        if (j.TryGetProperty("postTurnSummary", out var sum) && sum.ValueKind == JsonValueKind.Object
            && Str(j, "postTurnSummaryFor") == Str(j, "lastAssistantUuid"))
        {
            needs = Str(sum, "needs_action");
            goesOn = sum.TryGetProperty("goes_on", out var g) && g.ValueKind == JsonValueKind.True;
        }
        return new(id, Str(j, "cliSessionId") ?? id, Str(j, "title"), Str(j, "cwd") ?? "",
            j.TryGetProperty("isArchived", out var a) && a.ValueKind == JsonValueKind.True, Time(j, "lastTurnEdgeAt"), needs, goesOn);
    }

    static string? Str(JsonElement j, string name) =>
        j.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static long? Num(JsonElement j, string name) => !j.TryGetProperty(name, out var v) ? null
        : v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n
        : v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out n) ? n : null;

    static DateTimeOffset? Time(JsonElement j, string name) =>
        Num(j, name) is { } ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime() : null;

    /// <summary>Liegengebliebene Dateien abgestürzter Prozesse aussortieren, auch wenn Windows die PID neu vergeben hat.</summary>
    static bool IsAlive(Live s)
    {
        try
        {
            using var p = Process.GetProcessById(s.Pid);
            return s.ProcStart is not { } start || Math.Abs(p.StartTime.ToFileTimeUtc() - start) < TimeSpan.TicksPerSecond * 2;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }
}
