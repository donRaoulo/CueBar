using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CueBar;

/// <summary>
/// Zeigt, worauf eine Sitzung wartet, und schickt die Antwort zurück. Wartet der Hook noch auf Antwort, geht das direkt.
/// Ist die Runde beendet, tippt ClaudeSender die Antwort in Claude ein; bei Terminal-Sitzungen wird sie nur kopiert.
/// </summary>
public partial class AnswerWindow : Window
{
    readonly RequestServer _server;
    readonly ClaudeSender _sender = new();
    List<SessionInfo> _latest = [];
    readonly IntPtr _handle;
    SessionInfo? _session;
    PendingRequest? _request;
    Native.Rect _anchor;
    bool _moved, _sent;
    DateTime _lostSince, _shownAt;
    readonly List<ToggleButton> _choices = [];
    Button? _submit;

    /// <summary>Der Benutzer hat eine offene Bitte als erledigt abgehakt.</summary>
    public event Action<SessionInfo>? Dismissed;

    public AnswerWindow(RequestServer server)
    {
        InitializeComponent();
        Title = T("Answer Claude", "Claude antworten");
        CloseButton.ToolTip = T("Close (Esc)", "Schließen (Esc)");
        System.Windows.Automation.AutomationProperties.SetName(CloseButton, T("Close", "Schließen"));
        _server = server;
        _handle = new WindowInteropHelper(this).EnsureHandle();
        Native.MakeToolWindow(_handle, noActivate: false);
        Native.RoundCorners(_handle);
        SizeChanged += (_, _) => Place();
        CloseButton.Click += (_, _) => Hide();
        Header.MouseLeftButtonDown += (_, _) => { _moved = true; DragMove(); };
        PreviewKeyDown += OnKey;
    }

    internal void Open(SessionInfo session, Native.Rect anchor)
    {
        _anchor = anchor;
        _moved = false;
        var request = _server.Next(session.Id);
        Render(session, request);
        Show();
        Place();
        Activate();
        // Bei Freigaben bekommt bewusst kein Knopf den Fokus, sonst würde ein Druck auf Enter genügen.
        if (_choices.Count > 0) _choices[0].Focus();
        else if (request == null) Descendants<TextBox>(Body).FirstOrDefault(t => !t.IsReadOnly)?.Focus();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Hide(); return; }
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && _submit is { IsEnabled: true })
        {
            _submit.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is TextBox || Keyboard.Modifiers != ModifierKeys.None) return;
        var number = e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1 : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
        if (number < 0 || number >= _choices.Count) return;
        var choice = _choices[number];
        choice.IsChecked = choice is RadioButton || choice.IsChecked != true;
        choice.Focus();
        e.Handled = true;
    }

    /// <summary>Hält das offene Fenster aktuell, wenn inzwischen in Claude geantwortet wurde oder die nächste Frage da ist.</summary>
    public void Update(List<SessionInfo> sessions)
    {
        _latest = sessions;
        if (!IsVisible || _session is not { } shown || _sent) return;
        if (_request != null && _server.IsPending(_request)) return;

        var next = _server.Next(shown.Id);
        if (next != null && next != _request) { Render(sessions.Find(s => s.Id == shown.Id) ?? shown, next); return; }

        var current = sessions.Find(s => s.Id == shown.Id);
        if (current?.State == SessionState.Waiting)
        {
            if (_request == null) return;
            // Verbindung weg, Claude wartet laut Status aber noch: kurz abwarten, dann auf T("Open in Claude", "In Claude öffnen") umstellen.
            if (_lostSince == default) _lostSince = DateTime.UtcNow;
            else if (DateTime.UtcNow - _lostSince > TimeSpan.FromSeconds(3)) Render(current, null);
            return;
        }
        if (Descendants<TextBox>(Body).Any(t => !t.IsReadOnly && t.Text.Length > 0)) ShowStatus(T("The session has moved on in the meantime.", "Die Sitzung ist inzwischen weitergegangen."));
        else Hide();
    }

    void Render(SessionInfo session, PendingRequest? request)
    {
        _session = session;
        _request = request;
        _sent = false;
        _lostSince = default;
        _shownAt = DateTime.UtcNow;
        _submit = null;
        _choices.Clear();
        LeftButtons.Children.Clear();
        Theme.Apply(Resources, Theme.Dark("AppsUseLightTheme"));
        SessionTitle.Text = session.Title;
        SessionInfoLine.Text = T($"{session.Folder} · waiting · {FlyoutWindow.Ago(session.Since)}", $"{session.Folder} · wartet seit {FlyoutWindow.Ago(session.Since)}");
        Body.Children.Clear();
        Buttons.Children.Clear();
        Status.Visibility = Visibility.Collapsed;

        if (request is { Tool: "AskUserQuestion" }) ShowQuestions(request.Input, request);
        else if (request is { Tool: "ExitPlanMode" }) ShowPlan(request);
        else if (request != null) ShowPermission(request);
        else if (session.Blocking) ShowOffline(session);
        else ShowFinishedTurn(session);
    }

    void ShowQuestions(JsonObject input, PendingRequest? request)
    {
        var answers = new List<(string Question, Func<string> Answer)>();
        Button? send = null;
        void Check() { if (send != null) send.IsEnabled = answers.All(a => a.Answer().Length > 0); }

        foreach (var q in (input["questions"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var question = Str(q["question"]);
            var multi = q["multiSelect"]?.GetValueKind() == JsonValueKind.True;
            Body.Children.Add(Paragraph(question, 14, weight: FontWeights.SemiBold, bottom: multi ? 2 : 8));
            if (multi) Body.Children.Add(Paragraph(T("You can choose more than one", "Mehrere Antworten möglich"), 12, "Muted"));

            var options = new List<(string Label, ToggleButton Box)>();
            var group = "q" + Body.Children.Count;
            foreach (var o in (q["options"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var text = new StackPanel();
                text.Children.Add(Paragraph(Str(o["label"]), 13, weight: FontWeights.SemiBold, bottom: 0));
                if (Str(o["description"]) is { Length: > 0 } description) text.Children.Add(Paragraph(description, 12, "Muted", bottom: 0));
                ToggleButton box = multi ? new CheckBox() : new RadioButton { GroupName = group };
                box.Style = (Style)FindResource("Option");
                box.Content = request == null ? text : Numbered(text, _choices.Count + 1);
                if (request != null) _choices.Add(box);
                box.IsHitTestVisible = box.Focusable = request != null;
                System.Windows.Automation.AutomationProperties.SetName(box, Str(o["label"]));
                options.Add((Str(o["label"]), box));
                Body.Children.Add(box);
            }
            if (request == null) continue;

            var own = Field(T("Your own answer", "Eigene Antwort"), 1);
            Body.Children.Add(own);
            own.TextChanged += (_, _) =>
            {
                if (!multi && own.Text.Trim().Length > 0) foreach (var (_, box) in options) box.IsChecked = false;
                Check();
            };
            foreach (var (_, box) in options)
            {
                box.Checked += (_, _) => { if (!multi) own.Text = ""; Check(); };
                box.Unchecked += (_, _) => Check();
            }
            answers.Add((question, () => string.Join(", ", options.Where(o => o.Box.IsChecked == true).Select(o => o.Label).Append(own.Text.Trim()).Where(t => t.Length > 0))));
        }

        AddOpenButton();
        if (request == null) return;
        send = AddButton(T("Send", "Senden"), primary: true, () => Send(() => request.Answer(answers.Select(a => KeyValuePair.Create(a.Question, a.Answer())))));
        send.IsDefault = true;
        Check();
    }

    void ShowPermission(PendingRequest request)
    {
        Body.Children.Add(Paragraph(T($"Claude wants to {ToolName(request.Tool)}", $"Claude möchte {ToolName(request.Tool)}"), 14, weight: FontWeights.SemiBold));
        if (Str(request.Input["description"]) is { Length: > 0 } description) Body.Children.Add(Paragraph(description, 13, "Muted"));
        // Alles zeigen, was freigegeben würde, nichts kürzen.
        foreach (var (key, value) in request.Input)
        {
            if (key == "description") continue;
            var text = value?.GetValueKind() == JsonValueKind.String ? Str(value) : value?.ToJsonString(Readable) ?? "";
            if (request.Input.Count > 1 && key != "command") Body.Children.Add(Paragraph(FieldName(key), 12, "Muted", bottom: 2));
            Body.Children.Add(Code(text));
        }
        var reason = Field(T("Reason for denying (optional)", "Grund fürs Ablehnen (optional)"), 1);
        Body.Children.Add(reason);

        AddOpenButton();
        AddButton(T("Deny", "Ablehnen"), primary: false, () => Send(() => request.Deny(reason.Text.Trim())));
        var allow = new Button { Content = T("Allow", "Erlauben") };
        LeftButtons.Children.Add(allow);
        if (Risk.Of(request.Tool, request.Input) is not { } risk) { allow.Click += (_, _) => Send(request.Allow); return; }
        var warning = Paragraph(T($"Caution: {risk}.", $"Vorsicht: {risk}."), 13, "Waiting", FontWeights.SemiBold);
        Body.Children.Insert(1, warning);
        allow.Content = T("Allow (press and hold)", "Erlauben (gedrückt halten)");
        HoldToConfirm(allow, () => Send(request.Allow));
    }

    void ShowPlan(PendingRequest request)
    {
        Body.Children.Add(Paragraph(T("Claude has a plan for you to approve", "Claude hat einen Plan zur Freigabe"), 14, weight: FontWeights.SemiBold));
        if (Str(request.Input["plan"]) is { Length: > 0 } plan) Body.Children.Add(Paragraph(Plain(plan), 13));
        ShowStatus(T("Approve plans in Claude, because that is where you also choose the mode.", "Pläne gibst du in Claude frei, weil du dort auch den Modus dafür wählst."));
        AddOpenButton(primary: true);
    }

    void ShowOffline(SessionInfo session)
    {
        if (Transcript.Read(session.Id).Question is { } question) ShowQuestions(question, null);
        else { Body.Children.Add(Paragraph($"Claude {session.Detail}.", 14, weight: FontWeights.SemiBold)); AddOpenButton(); }
        ShowStatus(T("This can't be answered here, please answer in Claude.", "Hier lässt sich das nicht direkt beantworten, bitte antworte in Claude."));
    }

    void ShowFinishedTurn(SessionInfo session)
    {
        var turn = Transcript.Read(session.Id);
        Body.Children.Add(Paragraph(turn.Ask ?? session.Detail, 14, weight: FontWeights.SemiBold));
        if (turn.Recap is { Length: > 0 } recap) Body.Children.Add(Paragraph(recap, 13));
        if (turn.Message is { Length: > 0 } message)
        {
            var full = Paragraph(Plain(message), 12, "Muted");
            var toggle = new Button { Content = T("Show last message", "Letzte Nachricht anzeigen"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 0, 10), FontSize = 12 };
            toggle.Click += (_, _) =>
            {
                // WPF verbietet es, ein belegtes Kind direkt zu überschreiben.
                var index = Body.Children.IndexOf(toggle);
                Body.Children.RemoveAt(index);
                // Eigener Rollbereich, damit das Antwortfeld sichtbar bleibt
                var box = Code(Plain(message));
                box.FontFamily = FontFamily;
                Body.Children.Insert(index, box);
            };
            // Eine lange Nachricht würde das Antwortfeld aus dem Fenster schieben.
            Body.Children.Add(turn.Recap is { Length: > 0 } || message.Length > 300 ? toggle : full);
        }

        // Ohne eindeutigen Titel wäre nicht sicher, dass die Antwort in der richtigen Sitzung landet.
        var direct = session is { HostId: not null, UniqueTitle: true };
        var reply = Field(T("Your answer", "Deine Antwort"), 3);
        if (turn.Replies.Count > 0)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
            foreach (var text in turn.Replies)
            {
                var chip = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8) };
                chip.Click += (_, _) =>
                {
                    if (direct) { SendMessage(session, text); return; }
                    reply.Text = text;
                    reply.CaretIndex = text.Length;
                    reply.Focus();
                };
                row.Children.Add(chip);
            }
            Body.Children.Add(row);
        }
        Body.Children.Add(reply);
        AddOpenButton();
        var done = new Button { Content = T("Done", "Erledigt"), ToolTip = T("Stop showing as waiting until the session continues", "Nicht mehr als wartend anzeigen, bis die Sitzung weitermacht") };
        done.Click += (_, _) => { Hide(); Dismissed?.Invoke(session); };
        LeftButtons.Children.Add(done);
        var submit = _submit = AddButton(direct ? T("Send", "Senden") : T("Copy and open", "Kopieren und öffnen"), primary: true, () =>
        {
            if (direct) { SendMessage(session, reply.Text.Trim()); return; }
            try { Clipboard.SetDataObject(reply.Text.Trim(), true); }
            catch (ExternalException) { ShowStatus(T("The clipboard is busy. Please try again.", "Die Zwischenablage ist gerade belegt. Bitte noch einmal versuchen.")); return; }
            Hide();
            FlyoutWindow.OpenSession(session);
        });
        submit.ToolTip = direct ? T("Ctrl+Enter", "Strg+Enter") : T("Ctrl+Enter. Then paste in Claude with Ctrl+V and send with Enter", "Strg+Enter. Danach in Claude mit Strg+V einfügen und mit Enter senden");
        submit.IsEnabled = false;
        reply.TextChanged += (_, _) => submit.IsEnabled = reply.Text.Trim().Length > 0;
        if (!direct) ShowStatus(T("Your answer goes to the clipboard. Paste it in Claude with Ctrl+V.", "Die Antwort landet in der Zwischenablage. Füge sie in Claude mit Strg+V ein."));
    }

    async void SendMessage(SessionInfo session, string text)
    {
        if (_sent || DateTime.UtcNow - _shownAt < TimeSpan.FromMilliseconds(700)) return;
        _sent = true;
        ButtonBar.IsEnabled = Body.IsEnabled = false;
        ShowStatus(T("Sending… please don't type for a moment.", "Wird gesendet … bitte kurz nichts tippen."));
        string? problem;
        try
        {
            problem = await _sender.Send(session.Title, text, () => FlyoutWindow.OpenSession(session),
                () => _latest.Find(s => s.Id == session.Id) is { } now && (now.State == SessionState.Running || now.Since > session.Since + TimeSpan.FromSeconds(30)));
            if (_session == session) ShowStatus(problem ?? T("✓ Sent", "✓ Gesendet"));
            if (problem == null) await Task.Delay(900);
        }
        finally { ButtonBar.IsEnabled = Body.IsEnabled = true; }
        if (_session != session) return; // Inzwischen wurde eine andere Sitzung geöffnet
        _sent = false;
        if (problem == null) Hide();
    }

    async void Send(Action decide)
    {
        if (_request is not { } request || !_server.IsPending(request)) { ShowStatus(T("This was already answered in Claude.", "Das wurde inzwischen schon in Claude beantwortet.")); return; }
        // Ein Doppelklick auf die vorige Anfrage darf nicht gleich die nächste beantworten.
        if (DateTime.UtcNow - _shownAt < TimeSpan.FromMilliseconds(700)) return;
        decide();
        _sent = true;
        ButtonBar.IsEnabled = Body.IsEnabled = false;
        ShowStatus(T("✓ Sent", "✓ Gesendet"));
        await Task.Delay(900);
        ButtonBar.IsEnabled = Body.IsEnabled = true;
        if (_request != request) return; // Inzwischen wurde eine andere Sitzung geöffnet
        if (_server.Next(request.SessionId) is { } next && _session != null) Render(_session, next);
        else { _sent = false; Hide(); }
    }

    void AddOpenButton(bool primary = false) => AddButton(T("Open in Claude", "In Claude öffnen"), primary, () => { Hide(); if (_session != null) FlyoutWindow.OpenSession(_session); });

    Button AddButton(string text, bool primary, Action action)
    {
        var button = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0) };
        if (primary) button.Style = (Style)FindResource("Primary");
        button.Click += (_, _) => action();
        Buttons.Children.Add(button);
        return button;
    }

    /// <summary>Löst erst aus, wenn Maus oder Leertaste/Enter 1,2 Sekunden gehalten wurde; die Farbe füllt den Knopf solange auf.</summary>
    void HoldToConfirm(Button button, Action action)
    {
        var fill = ((SolidColorBrush)Resources["Waiting"]).Color;
        fill.A = 0x90;
        var empty = ((SolidColorBrush)Resources["Hover"]).Color;
        var edge = new GradientStop(fill, 0);
        var rest = new GradientStop(empty, 0);
        button.Background = new LinearGradientBrush([edge, rest], new Point(0, 0), new Point(1, 0));
        var attempt = 0;

        void Start()
        {
            var current = ++attempt;
            var animation = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1.2));
            animation.Completed += (_, _) => { if (current == attempt) { Stop(); action(); } };
            edge.BeginAnimation(GradientStop.OffsetProperty, animation);
            rest.BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1.2)));
        }
        void Stop()
        {
            attempt++;
            edge.BeginAnimation(GradientStop.OffsetProperty, null);
            rest.BeginAnimation(GradientStop.OffsetProperty, null);
        }

        button.PreviewMouseLeftButtonDown += (_, _) => Start();
        button.PreviewMouseLeftButtonUp += (_, _) => Stop();
        button.MouseLeave += (_, _) => Stop();
        button.LostKeyboardFocus += (_, _) => Stop();
        button.PreviewKeyDown += (_, e) => { if (e.Key is Key.Space or Key.Enter) { if (!e.IsRepeat) Start(); e.Handled = true; } };
        button.PreviewKeyUp += (_, e) => { if (e.Key is Key.Space or Key.Enter) { Stop(); e.Handled = true; } };
        button.Click += (_, _) => ShowStatus(T("Press and hold the button to allow.", "Zum Erlauben den Knopf gedrückt halten."));
    }

    static UIElement Numbered(UIElement content, int number)
    {
        var row = new DockPanel();
        var hint = Paragraph(number <= 9 ? number.ToString() : "", 12, "Muted", bottom: 0);
        hint.Width = 18;
        hint.Margin = new Thickness(0, 1, 0, 0);
        row.Children.Add(hint);
        row.Children.Add(content);
        return row;
    }

    void ShowStatus(string text)
    {
        Status.Text = text;
        Status.Visibility = Visibility.Visible;
    }

    void Place()
    {
        if (IsVisible && !_moved) Native.PlaceAbove(_handle, _anchor);
    }

    static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static string Str(JsonNode? n) => n?.GetValueKind() == JsonValueKind.String ? (string)n! : "";

    static string ToolName(string tool) => tool switch
    {
        "Bash" or "PowerShell" => T("run a command", "einen Befehl ausführen"),
        "Edit" or "MultiEdit" or "NotebookEdit" => T("edit a file", "eine Datei ändern"),
        "Write" => T("write a file", "eine Datei schreiben"),
        "Read" => T("read a file", "eine Datei lesen"),
        "WebFetch" => T("fetch a web page", "eine Webseite abrufen"),
        _ => T($"use the tool {tool}", $"das Werkzeug {tool} benutzen"),
    };

    static string FieldName(string key) => key switch
    {
        "file_path" or "notebook_path" => T("File", "Datei"),
        "old_string" => T("Before", "Bisher"),
        "new_string" => T("After", "Neu"),
        "replace_all" => T("Replace all occurrences", "Alle Vorkommen ersetzen"),
        "content" => T("Content", "Inhalt"),
        "url" => T("Address", "Adresse"),
        "prompt" => T("Task", "Auftrag"),
        _ => key,
    };

    /// <summary>Entfernt die auffälligsten Markdown-Zeichen; eine echte Darstellung gibt es in Claude.</summary>
    static string Plain(string markdown) => string.Join('\n', markdown.Replace("**", "").Replace("`", "").Split('\n').Select(l => l.TrimStart('#').TrimStart(' ') is var t && l.StartsWith('#') ? t : l)).Trim();

    static TextBlock Paragraph(string text, double size, string brush = "Text", FontWeight? weight = null, double bottom = 10)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, bottom) };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    static TextBox Field(string hint, int lines) => new()
    {
        Tag = hint, AcceptsReturn = lines > 1, MinLines = lines, MaxLines = 6, Margin = new Thickness(0, 2, 0, 12),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    static TextBox Code(string text) => new()
    {
        Text = text, IsReadOnly = true, MaxHeight = 220, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12,
        Margin = new Thickness(0, 0, 0, 10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }
}
