using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CueBar;

/// <summary>Kleine Anzeige, die links neben dem Infobereich auf der Taskleiste liegt.</summary>
public partial class PillWindow : Window
{
    static readonly (SessionState State, string Glyph, string Brush, string One, string Many)[] Kinds =
    [
        (SessionState.Waiting, "\uE7BA", "Waiting", T("waiting for you", "wartet auf dich"), T("waiting for you", "warten auf dich")),
        (SessionState.Running, "\uE768", "Running", T("running", "läuft"), T("running", "laufen")),
        (SessionState.Finished, "\uE73E", "Finished", T("finished", "fertig"), T("finished", "fertig")),
    ];

    readonly Settings _settings = Settings.Load();
    readonly SessionMonitor _monitor = new();
    readonly Native.WinEventProc _onForeground;
    readonly FlyoutWindow _flyout;
    readonly RequestServer _server;
    readonly AnswerWindow _answer;
    readonly Notifier _notifier;
    readonly Dictionary<string, DateTimeOffset> _dismissed = [];
    Usage? _usage;
    bool _hotkeyActive;
    ShortcutWindow? _shortcutWindow;
    IntPtr _handle;
    List<SessionInfo> _sessions = [];
    string _shown = "";
    bool? _dark;
    bool _reading;
    int? _dragStartX;
    int _dragStartOffset;
    bool _dragged;

    public PillWindow()
    {
        InitializeComponent();
        Title = "CueBar";
        if (_settings.Token == "") { _settings.Token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)); _settings.Save(); }
        _server = new RequestServer(_settings.Token);
        _server.Changed += () => Dispatcher.BeginInvoke(Refresh);
        _answer = new AnswerWindow(_server);
        _flyout = new FlyoutWindow();
        _flyout.AnswerRequested += OpenAnswer;
        _answer.Dismissed += s => { _dismissed[s.Id] = s.Since; Refresh(); };
        _notifier = new Notifier(OpenFromNotification, OpenFlyout);
        StartServer();
        // Das Delegate muss als Feld leben, sonst räumt der GC es weg, während Windows es noch aufruft.
        _onForeground = (_, _, _, _, _, _, _) => Place();
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            Native.MakeToolWindow(_handle, noActivate: true);
            HwndSource.FromHwnd(_handle)!.AddHook(OnMessage);
            UpdateHotkey();
            Native.SetWinEventHook(3, 3, IntPtr.Zero, _onForeground, 0, 0, 0);
        };
        SizeChanged += (_, _) => Place();
        MouseEnter += (_, _) => Surface.Background = (Brush)Resources["Hover"];
        MouseLeave += (_, _) => Surface.Background = new SolidColorBrush(Color.FromArgb(1, 128, 128, 128));
        MouseLeftButtonDown += StartDrag;
        MouseMove += Drag;
        MouseLeftButtonUp += EndDrag;
        MouseRightButtonUp += (_, _) => OpenMenu();

        Every(TimeSpan.FromMilliseconds(300), Place);
        Every(TimeSpan.FromSeconds(1), Refresh);
        Every(TimeSpan.FromSeconds(30), () => ClaudeTray.OpenDaily(_settings));
        Refresh();
    }

    static void Every(TimeSpan interval, Action action)
    {
        var timer = new DispatcherTimer { Interval = interval };
        timer.Tick += (_, _) => action();
        timer.Start();
    }

    async void StartServer()
    {
        // Ist der Port belegt, läuft die Anzeige trotzdem; geantwortet wird dann in Claude.
        try { await _server.Start(); } catch (System.IO.IOException) { }
    }

    async void Refresh()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            var recent = TimeSpan.FromHours(_settings.RecentHours);
            (var sessions, _usage) = await Task.Run(() => (_monitor.Read(recent), Usage.Read()));
            _sessions = sessions.Select(s => s is { State: SessionState.Waiting, Blocking: false } && _dismissed.TryGetValue(s.Id, out var at) && at == s.Since
                ? s with { State = SessionState.Finished, Detail = "" } : s).ToList();
            Render();
        }
        finally { _reading = false; }
    }

    void Render()
    {
        var dark = Theme.Dark("SystemUsesLightTheme");
        if (dark != _dark) { _dark = dark; Theme.Apply(Resources, dark); _shown = ""; }
        _flyout.Update(_sessions, _settings.RecentHours, _usage);
        _notifier.Update(_sessions, _settings.Notify);
        _server.DropStale(_sessions);
        _answer.Update(_sessions);

        var counts = Kinds.Select(k => _sessions.Count(s => s.State == k.State)).ToArray();
        var stalled = _sessions.Count(s => s.Stalled);
        var key = string.Join(",", counts) + "/" + stalled;
        if (key == _shown) return;
        _shown = key;

        Counters.Children.Clear();
        for (var i = 0; i < Kinds.Length; i++)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 0, 7, 0), Opacity = counts[i] == 0 ? 0.45 : 1 };
            var icon = new TextBlock { Text = Kinds[i].Glyph, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(TextBlock.FontFamilyProperty, "Icons");
            icon.SetResourceReference(TextBlock.ForegroundProperty, counts[i] == 0 ? "Muted" : Kinds[i].State == SessionState.Running && stalled > 0 ? "Waiting" : Kinds[i].Brush);
            var number = new TextBlock { Text = counts[i].ToString(), Margin = new Thickness(5, 0, 0, 0), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            number.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            item.Children.Add(icon);
            item.Children.Add(number);
            Counters.Children.Add(item);
        }
        var summary = "Claude: " + string.Join(", ", Kinds.Select((k, i) => $"{counts[i]} {(counts[i] == 1 ? k.One : k.Many)}"));
        if (stalled > 0) summary += T($" ({stalled} without activity)", $", davon {stalled} ohne Aktivität");
        AutomationProperties.SetName(this, summary);
        Surface.ToolTip = summary;
    }

    /// <summary>Folgt der Taskleiste: Größe, automatisches Ausblenden, Vollbild und ein Neustart des Explorers.</summary>
    void Place()
    {
        if (_handle == IntPtr.Zero) return;
        var taskbar = Native.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero || !Native.GetWindowRect(taskbar, out var bar)) { Hidden(true); return; }
        var monitor = Native.MonitorRect(taskbar);
        if (bar.Top > monitor.Bottom - bar.Height / 2 || Native.FullscreenAppOn(taskbar)) { Hidden(true); return; }
        Hidden(false);

        var height = bar.Height * 96.0 / Native.GetDpiForWindow(taskbar);
        if (Math.Abs(Height - height) > 0.5) Height = height;
        var right = Native.GetWindowRect(Native.NotificationArea(taskbar), out var tray) ? tray.Left : bar.Right;
        Native.GetWindowRect(_handle, out var me);
        var x = Math.Clamp(right - me.Width - _settings.Offset, bar.Left, Math.Max(bar.Left, right - me.Width));
        if (me.Left != x || me.Top != bar.Top) Native.MoveTopmost(_handle, x, bar.Top);
        else Native.RaiseAbove(_handle, taskbar);
    }

    void Hidden(bool hidden)
    {
        var target = hidden ? Visibility.Hidden : Visibility.Visible;
        if (Visibility != target) Visibility = target;
    }

    void StartDrag(object sender, MouseButtonEventArgs e)
    {
        _dragStartX = CursorX();
        _dragStartOffset = _settings.Offset;
        _dragged = false;
        CaptureMouse();
    }

    void Drag(object sender, MouseEventArgs e)
    {
        if (_dragStartX is not { } start) return;
        var delta = CursorX() - start;
        if (!_dragged && Math.Abs(delta) < 8) return;
        _dragged = true;
        _flyout.Hide();
        _settings.Offset = Math.Max(0, _dragStartOffset - delta);
        Place();
    }

    void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (_dragStartX == null) return;
        _dragStartX = null;
        ReleaseMouseCapture();
        if (_dragged) _settings.Save();
        else if (_flyout.IsVisible) _flyout.Hide();
        else OpenFlyout();
    }

    int CursorX() => (int)PointToScreen(Mouse.GetPosition(this)).X;

    void OpenAnswer(SessionInfo session)
    {
        _flyout.Hide();
        Native.GetWindowRect(_handle, out var me);
        _answer.Open(session, me);
    }

    void OpenFromNotification(SessionInfo announced)
    {
        // Seit der Meldung kann sich der Stand geändert haben.
        var current = _sessions.Find(s => s.Id == announced.Id) ?? announced;
        if (current.State == SessionState.Waiting) OpenAnswer(current); else FlyoutWindow.OpenSession(current);
    }

    const int HotkeyId = 1, HotkeyMessage = 0x312;

    void UpdateHotkey()
    {
        Shortcut.Unregister(_handle, HotkeyId);
        _hotkeyActive = _settings.Hotkey && _shortcutWindow == null && _settings.Shortcut.Register(_handle, HotkeyId);
    }

    void ChangeShortcut()
    {
        if (_shortcutWindow != null) { _shortcutWindow.Activate(); return; }
        // Beim Ändern muss das alte Kürzel ruhen, sonst gälte es als belegt und der Tastendruck käme nicht im Fenster an.
        Shortcut.Unregister(_handle, HotkeyId);
        Native.GetWindowRect(_handle, out var me);
        var window = _shortcutWindow = new ShortcutWindow(_settings.Shortcut, me, chosen =>
        {
            _settings.Shortcut = chosen;
            _settings.Hotkey = true;
            _settings.Save();
            Resume();
        });
        window.Closed += (_, _) => Resume();
        window.Show();
        window.Activate();

        void Resume()
        {
            if (_shortcutWindow == null) return;
            _shortcutWindow = null;
            UpdateHotkey();
        }
    }

    IntPtr OnMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message != HotkeyMessage || w != HotkeyId) return IntPtr.Zero;
        handled = true;
        // Wer Claude wirklich aufhält, kommt zuerst, danach wer am längsten wartet.
        var next = _sessions.Where(s => s.State == SessionState.Waiting).OrderByDescending(s => s.Blocking).ThenBy(s => s.Since).FirstOrDefault();
        if (next != null) OpenAnswer(next); else OpenFlyout();
        return IntPtr.Zero;
    }

    public void OpenFlyout()
    {
        Native.GetWindowRect(_handle, out var me);
        _flyout.Open(me);
    }

    void OpenMenu()
    {
        _flyout.Hide();
        var menu = BuildMenu();
        menu.PlacementTarget = this;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        var fluent = Theme.Dark("AppsUseLightTheme") ? "Dark" : "Light";
        menu.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.{fluent}.xaml") });
        var recent = new MenuItem();
        void ShowRecent() => recent.Header = T("Show finished for: ", "Fertige anzeigen für: ") + Hours(_settings.RecentHours);
        ShowRecent();
        foreach (var hours in new[] { 1.0, 4, 12, 24 })
        {
            var choice = Item(Hours(hours), () => { _settings.RecentHours = hours; _settings.Save(); ShowRecent(); Refresh(); });
            choice.StaysOpenOnClick = true;
            recent.Items.Add(choice);
        }
        menu.Items.Add(recent);
        menu.Items.Add(Switch(T("Notifications", "Benachrichtigungen"), () => OnOff(_settings.Notify), () =>
        {
            _settings.Notify = !_settings.Notify;
            _settings.Save();
            if (_settings.Notify) _notifier.Confirm();
        }));
        menu.Items.Add(Switch(T($"Shortcut {_settings.Shortcut}", $"Tastenkürzel {_settings.Shortcut}"), () => _settings.Hotkey && !_hotkeyActive ? T("used by another program", "von anderem Programm belegt") : OnOff(_settings.Hotkey), () =>
        {
            _settings.Hotkey = !_settings.Hotkey;
            _settings.Save();
            UpdateHotkey();
        }));
        menu.Items.Add(Item(T("Change shortcut…", "Tastenkürzel ändern …"), ChangeShortcut));
        menu.Items.Add(Switch(T("Start with Windows", "Mit Windows starten"), () => OnOff(Autostart.Enabled), () => Autostart.Enabled = !Autostart.Enabled));
        if (_settings.Offset != 0) menu.Items.Add(Item(T("Reset position", "Position zurücksetzen"), () => { _settings.Offset = 0; _settings.Save(); Place(); }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(T("Quit", "Beenden"), Application.Current.Shutdown));
        return menu;

        static string Hours(double hours) => hours == 1 ? T("1 hour", "1 Stunde") : T($"{hours} hours", $"{hours} Stunden");
        static string OnOff(bool on) => on ? T("on", "an") : T("off", "aus");

        // Das Menü bleibt offen und zeigt den neuen Stand, sonst wirkt der Klick folgenlos.
        static MenuItem Switch(string text, Func<string> state, Action toggle)
        {
            var item = new MenuItem { StaysOpenOnClick = true };
            void Show() => item.Header = $"{text}: {state()}";
            item.Click += (_, _) => { toggle(); Show(); };
            Show();
            return item;
        }

        static MenuItem Item(string text, Action action)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => action();
            return item;
        }
    }
}
