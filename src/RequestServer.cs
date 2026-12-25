using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace CueBar;

/// <summary>Eine Frage oder Freigabe, auf deren Antwort Claude Code gerade wartet.</summary>
public sealed class PendingRequest(string sessionId, string tool, JsonObject input)
{
    public string SessionId => sessionId;
    public string Tool => tool;
    public JsonObject Input => input;
    public DateTimeOffset Arrived { get; } = DateTimeOffset.Now;
    internal TaskCompletionSource<JsonObject?> Decision { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Ohne updatedInput: Mitgeschickten Input prüft Claude Code erneut gegen die Nachfrage-Regeln und lehnt ihn dann ab.</summary>
    public void Allow() => Decide(new() { ["behavior"] = "allow" });

    public void Deny(string reason)
    {
        var decision = new JsonObject { ["behavior"] = "deny" };
        if (reason.Length > 0) decision["message"] = reason;
        Decide(decision);
    }

    /// <param name="answers">Fragetext → gewählte Antwort; mehrere Antworten sind durch Kommas getrennt.</param>
    public void Answer(IEnumerable<KeyValuePair<string, string>> answers)
    {
        var updated = (JsonObject)input.DeepClone();
        updated["answers"] = new JsonObject(answers.Select(a => KeyValuePair.Create(a.Key, (JsonNode?)a.Value)));
        Decide(new() { ["behavior"] = "allow", ["updatedInput"] = updated });
    }

    void Decide(JsonObject decision) => Decision.TrySetResult(new()
    {
        ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PermissionRequest", ["decision"] = decision },
    });
}

/// <summary>
/// Nimmt den PermissionRequest-Hook von Claude Code entgegen (nur von diesem PC) und hält die Verbindung offen, bis
/// hier oder in Claude geantwortet wird. Der Dialog in Claude bleibt solange bedienbar; die erste Antwort zählt.
/// </summary>
public sealed class RequestServer(string token)
{
    public const int Port = 47823;
    /// <summary>Der zweite Name stammt aus der Zeit vor der Umbenennung und steht noch in alten Hook-Einträgen.</summary>
    static readonly string[] TokenHeaders = ["X-CueBar-Token", "X-Claude-Sitzungen"];

    readonly List<PendingRequest> _pending = [];

    /// <summary>Kommt aus einem Hintergrund-Thread.</summary>
    public event Action? Changed;

    public PendingRequest? Next(string sessionId)
    {
        lock (_pending) return _pending.Find(r => r.SessionId == sessionId);
    }

    public bool IsPending(PendingRequest request)
    {
        lock (_pending) return _pending.Contains(request);
    }

    public async Task Start()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, Port));
        var app = builder.Build();
        app.Run(Handle);
        await app.StartAsync();
    }

    async Task Handle(HttpContext http)
    {
        // Ohne das Kennwort aus dem Hook-Eintrag könnten z. B. Webseiten im Browser gefälschte Anfragen einblenden.
        if (http.Request.Method != "POST" || !TokenHeaders.Any(h => http.Request.Headers[h] == token)) { http.Response.StatusCode = 403; return; }
        JsonNode? body;
        try { body = await JsonNode.ParseAsync(http.Request.Body); }
        catch (JsonException) { http.Response.StatusCode = 400; return; }
        if ((string?)body?["session_id"] is not { } session || (string?)body["tool_name"] is not { } tool) { http.Response.StatusCode = 400; return; }

        var request = new PendingRequest(session, tool, body["tool_input"] as JsonObject ?? []);
        lock (_pending) _pending.Add(request);
        Changed?.Invoke();
        try
        {
            var decision = await request.Decision.Task.WaitAsync(http.RequestAborted);
            http.Response.ContentType = "application/json; charset=utf-8";
            await http.Response.WriteAsync(decision?.ToJsonString() ?? "{}", Encoding.UTF8);
        }
        catch (OperationCanceledException) { } // In Claude beantwortet oder Sitzung beendet
        finally
        {
            lock (_pending) _pending.Remove(request);
            Changed?.Invoke();
        }
    }

    /// <summary>Gibt Anfragen frei, deren Sitzung laut Status nicht mehr wartet, falls Claude die Verbindung nicht selbst schließt.</summary>
    public void DropStale(IEnumerable<SessionInfo> sessions)
    {
        var waiting = sessions.Where(s => s.Blocking).Select(s => s.Id).ToHashSet();
        List<PendingRequest> stale;
        lock (_pending) stale = _pending.FindAll(r => !waiting.Contains(r.SessionId) && DateTimeOffset.Now - r.Arrived > TimeSpan.FromSeconds(5));
        foreach (var r in stale) r.Decision.TrySetResult(null);
    }
}
