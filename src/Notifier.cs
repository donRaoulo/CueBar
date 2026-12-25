using System.Windows;
using Forms = System.Windows.Forms;

namespace CueBar;

/// <summary>
/// Windows-Benachrichtigungen über ein Symbol im Infobereich. Windows unterdrückt sie selbst bei Vollbild und "Bitte nicht stören".
/// </summary>
public sealed class Notifier
{
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(5), LongWork = TimeSpan.FromMinutes(5);

    readonly Forms.NotifyIcon _icon;
    readonly Dictionary<string, DateTimeOffset> _runningSince = [], _announced = [], _firstSeen = [];
    SessionInfo? _last;
    bool _primed;

    public Notifier(Action<SessionInfo> open, Action showList)
    {
        // Genau die Größe des Infobereichs laden, ein verkleinertes Bild wäre unscharf.
        var image = System.Drawing.Icon.ExtractIcon(Environment.ProcessPath!, 0, Forms.SystemInformation.SmallIconSize.Width) ?? System.Drawing.SystemIcons.Application;
        _icon = new Forms.NotifyIcon { Text = "CueBar", Icon = image, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) showList(); };
        _icon.BalloonTipClicked += (_, _) => { if (_last != null) open(_last); else showList(); };
        // Sonst bleibt nach dem Beenden ein totes Symbol stehen.
        Application.Current.Exit += (_, _) => _icon.Dispose();
    }

    public void Update(List<SessionInfo> sessions, bool enabled)
    {
        foreach (var s in sessions)
        {
            if (s.State == SessionState.Running) { _runningSince.TryAdd(s.Id, s.Since); _firstSeen.Remove(s.Id); continue; }
            // Derselbe Rundenabschluss trägt je nach Quelle leicht andere Zeitstempel.
            if (_announced.TryGetValue(s.Id, out var done) && (done - s.Since).Duration() < TimeSpan.FromSeconds(30)) continue;
            if (!_primed) { _announced[s.Id] = s.Since; continue; }
            // Kurz warten: Oft wird sofort in Claude geantwortet, und eine Abschlussfrage steht erst Sekunden später fest.
            if (!_firstSeen.TryGetValue(s.Id, out var seen)) { _firstSeen[s.Id] = DateTimeOffset.Now; continue; }
            if (DateTimeOffset.Now - seen < Settle) continue;

            _firstSeen.Remove(s.Id);
            _announced[s.Id] = s.Since;
            var worked = _runningSince.TryGetValue(s.Id, out var start) ? s.Since - start : TimeSpan.Zero;
            if (s.State == SessionState.Finished) _runningSince.Remove(s.Id);
            if (!enabled || Native.ClaudeInForeground()) continue;
            if (s.State == SessionState.Waiting) Show(s, T("Claude is waiting for you", "Claude wartet auf dich"), $"{s.Title}\n{s.Detail}");
            else if (worked >= LongWork) Show(s, T("Claude is done", "Claude ist fertig"), T($"{s.Title}\nafter {(int)worked.TotalMinutes} minutes", $"{s.Title}\nnach {(int)worked.TotalMinutes} Minuten"));
        }
        _primed = true;
    }

    /// <summary>Zeigt beim Einschalten gleich, wie eine Meldung aussieht.</summary>
    public void Confirm()
    {
        _last = null;
        _icon.ShowBalloonTip(10000, T("Notifications are on", "Benachrichtigungen sind an"), T("This is how the app tells you that Claude is waiting for you or has finished a long task.", "So meldet sich die App, wenn Claude auf dich wartet oder nach langer Arbeit fertig ist."), Forms.ToolTipIcon.None);
    }

    void Show(SessionInfo session, string title, string text)
    {
        _last = session;
        _icon.ShowBalloonTip(10000, title, text.Length > 240 ? text[..239] + "…" : text, Forms.ToolTipIcon.None);
    }
}
