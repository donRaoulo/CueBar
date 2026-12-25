using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CueBar;

/// <summary>
/// Erkennt Befehle, die sich schwer rückgängig machen lassen. Das ist nur eine Hilfe gegen Fehlklicks und keine
/// Sicherheitsprüfung: Was hier nicht auffällt, kann trotzdem gefährlich sein.
/// </summary>
public static class Risk
{
    static readonly (Regex Pattern, string Reason)[] Rules =
    [
        (Rx(@"\bgit\s+push\b.*\s(--force\S*|-\w*f\w*|--delete|\+\S+)"), T("overwrites or deletes history on the server", "überschreibt oder löscht Stände auf dem Server")),
        (Rx(@"\bgit\s+(reset\s+--hard|clean\b|checkout\s+(--|\.)|restore\b|branch\s+-D|stash\s+(drop|clear))"), T("discards changes in Git", "verwirft Änderungen in Git")),
        (Rx(@"(^|[\s;&|(""'`])(rm|rmdir|rd|del|erase|unlink|shred|Remove-Item|ri|Clear-Content)(\s|$)|\s-delete\b"), T("deletes files", "löscht Dateien")),
        (Rx(@"\b(drop\s+(table|database|schema)|truncate\s+table|delete\s+from)\b"), T("deletes data in a database", "löscht Daten in einer Datenbank")),
        (Rx(@"\b(format(-volume)?\s+[a-z]:|diskpart|mkfs\S*|dd\s+.*of=|Clear-Disk)"), T("can erase a drive", "kann ein Laufwerk löschen")),
        (Rx(@"\b(shutdown|Restart-Computer|Stop-Computer)\b"), T("restarts or shuts down the PC", "startet den PC neu oder fährt ihn herunter")),
        (Rx(@"\breg(\.exe)?\s+delete\b|\bRemove-ItemProperty\b"), T("deletes registry entries", "löscht Einträge in der Registry")),
        (Rx(@"\b(curl|wget|iwr|irm|Invoke-WebRequest|Invoke-RestMethod)\b.*\|\s*(sudo\s+)?(ba|z|pw)?(sh|iex|Invoke-Expression|python\d?|node)\b"), T("runs code from the internet", "führt Code aus dem Internet aus")),
        (Rx(@"\b(npm|pnpm|yarn|cargo|dotnet\s+nuget|gh\s+release|twine)\s+(publish|push|create|upload|delete)\b"), T("publishes something", "veröffentlicht etwas")),
    ];
    static readonly Regex Tools = Rx(@"(delete|remove|drop|send|publish|merge|purge)");

    static Regex Rx(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string? Of(string tool, JsonObject input)
    {
        if (tool.StartsWith("mcp__") && Tools.IsMatch(tool[(tool.LastIndexOf("__") + 2)..])) return T("deletes, sends or publishes something", "löscht, sendet oder veröffentlicht etwas");
        if (input["command"]?.GetValueKind() != JsonValueKind.String) return null;
        // Zeilenumbrüche mit \ oder ` gehören zum selben Befehl.
        var command = Regex.Replace((string)input["command"]!, @"[\\`]\r?\n", " ");
        return Rules.FirstOrDefault(r => command.Split('\n').Any(r.Pattern.IsMatch)).Reason;
    }
}
