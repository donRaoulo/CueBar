using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace CueBar;

/// <summary>Liste der Sitzungen, öffnet sich über der Anzeige und schließt beim Klick daneben.</summary>
public partial class FlyoutWindow : Window
{
    static readonly (SessionState State, string Header, string Glyph, string Brush)[] Groups =
    [
        (SessionState.Waiting, T("Waiting for you", "Wartet auf dich"), "\uE7BA", "Waiting"),
        (SessionState.Running, T("Running", "Läuft gerade"), "\uE768", "Running"),
        (SessionState.Finished, T("Recently finished", "Vor Kurzem fertig"), "\uE73E", "Finished"),
    ];

    readonly IntPtr _handle;
    List<SessionInfo> _sessions = [];
    double _recentHours;
    Usage? _usage;
    string _shown = "";
    Native.Rect _anchor;

    public FlyoutWindow()
    {
        InitializeComponent();
        _handle = new WindowInteropHelper(this).EnsureHandle();
        Native.MakeToolWindow(_handle, noActivate: false);
        Native.RoundCorners(_handle);
        Deactivated += (_, _) => Hide();
        SizeChanged += (_, _) => Place();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
    }

    /// <summary>Klick auf eine wartende Sitzung.</summary>
    public event Action<SessionInfo>? AnswerRequested;

    public void Update(List<SessionInfo> sessions, double recentHours, Usage? usage)
    {
        _usage = usage;
        _sessions = sessions;
        _recentHours = recentHours;
        if (IsVisible) Render();
    }

    internal void Open(Native.Rect anchor)
    {
        _anchor = anchor;
        _shown = "";
        Render();
        Show();
        Place();
        Activate();
    }

    void Place()
    {
        if (IsVisible) Native.PlaceAbove(_handle, _anchor);
    }

    void Render()
    {
        var dark = Theme.Dark("AppsUseLightTheme");
        var key = dark + $"{_usage}{_usage?.Outdated}" + string.Join("|", _sessions.Select(s => $"{s.Id}{s.Title}{s.State}{s.Detail}{Ago(s.Since)}"));
        if (key == _shown) return;
        _shown = key;
        Theme.Apply(Resources, dark);
        var focused = (Keyboard.FocusedElement as FrameworkElement)?.Tag as string;
        List.Children.Clear();
        RenderUsage();

        foreach (var group in Groups)
        {
            var items = _sessions.Where(s => s.State == group.State).ToList();
            if (items.Count == 0) continue;
            List.Children.Add(Text(group.Header, "Muted", 12, new Thickness(10, 10, 10, 4), FontWeights.SemiBold));
            foreach (var s in items) List.Children.Add(s.Stalled ? Row(s, "\uE823", "Waiting") : Row(s, group.Glyph, group.Brush));
        }
        if (List.Children.Count == 0)
            List.Children.Add(Text(T($"No active sessions, and none finished in the last {_recentHours:0} h.", $"Keine Sitzung aktiv. In den letzten {_recentHours:0} Std. ist auch keine fertig geworden."), "Muted", 13, new Thickness(10, 14, 10, 10), wrap: true));

        if (focused != null) List.Children.OfType<Button>().FirstOrDefault(b => (string)b.Tag == focused)?.Focus();
    }

    void RenderUsage()
    {
        UsageGrid.Children.Clear();
        UsageGrid.ColumnDefinitions.Clear();
        UsageBar.Visibility = _usage == null ? Visibility.Collapsed : Visibility.Visible;
        if (_usage is not { } usage) return;
        if (usage.Outdated)
        {
            // Ein alter Wert sieht als Balken wie der aktuelle Stand aus.
            var at = usage.At.Date == DateTime.Today ? $"{usage.At:HH:mm}" : T(usage.At.ToString("MMM d, HH:mm", System.Globalization.CultureInfo.InvariantCulture), $"{usage.At:dd.MM. HH:mm}");
            var hint = Text(T($"Usage unknown, last updated {at}. The Claude app is not providing a new value right now.", $"Verbrauch unbekannt, letzter Stand {at}. Die Claude-App liefert gerade keinen neuen Wert."), "Muted", 12, default);
            hint.TextWrapping = TextWrapping.Wrap;
            UsageGrid.Children.Add(hint);
            UsageGrid.ToolTip = null;
            return;
        }
        var limits = new List<(string Name, int Percent)> { (T("Week", "Woche"), usage.Week) };
        if (usage.FiveHours is { } five) limits.Insert(0, (T("5 hours", "5 Stunden"), five));
        foreach (var (name, percent) in limits)
        {
            var cell = new StackPanel { Margin = new Thickness(UsageGrid.ColumnDefinitions.Count == 0 ? 0 : 16, 0, 0, 0) };
            cell.Children.Add(Text(T($"{name}: {percent}% used", $"{name}: {percent} % verbraucht"), "Muted", 12, new Thickness(0, 0, 0, 5)));
            var bar = new ProgressBar { Value = percent, Height = 4, BorderThickness = new Thickness(0) };
            bar.SetResourceReference(BackgroundProperty, "Line");
            bar.SetResourceReference(ForegroundProperty, percent >= 80 ? "Waiting" : "Running");
            cell.Children.Add(bar);
            Grid.SetColumn(cell, UsageGrid.ColumnDefinitions.Count);
            UsageGrid.ColumnDefinitions.Add(new ColumnDefinition());
            UsageGrid.Children.Add(cell);
        }
        UsageGrid.ToolTip = T($"Claude usage as of {usage.At.ToString("MMM d, HH:mm", System.Globalization.CultureInfo.InvariantCulture)}. The Claude app updates this about every 15 minutes.", $"Claude-Kontingent, Stand {usage.At:dd.MM. HH:mm}. Die Claude-App aktualisiert den Wert etwa alle 15 Minuten.");
    }

    Button Row(SessionInfo s, string glyph, string brush)
    {
        var icon = Text(glyph, brush, 15, new Thickness(0, 2, 12, 0));
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "Icons");
        var title = Text(s.Title, "Text", 13.5, default, FontWeights.SemiBold);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var time = Text(Ago(s.Since), "Muted", 12, new Thickness(12, 1, 0, 0));
        var detail = Text(s.Detail == "" ? s.Folder : $"{s.Folder} · {s.Detail}", "Muted", 12, new Thickness(0, 2, 0, 0));
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        if (s.State == SessionState.Waiting && !s.Blocking)
        {
            // Offene Bitte im Klartext: darf umbrechen, der ganze Text steht im Tooltip.
            detail.Text = s.Detail;
            detail.TextWrapping = TextWrapping.Wrap;
            detail.MaxHeight = 34;
        }

        var grid = new Grid();
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Add(icon, 0, 0); Add(title, 0, 1); Add(time, 0, 2); Add(detail, 1, 1);
        Grid.SetColumnSpan(detail, 2);

        var row = new Button { Style = (Style)FindResource("Row"), Content = grid, Tag = s.Id, ToolTip = $"{s.Title}\n{(s.Detail == "" ? "" : s.Detail + "\n")}{s.Folder}" };
        AutomationProperties.SetName(row, $"{Groups.First(g => g.State == s.State).Header}: {s.Title}, {s.Detail}, {s.Folder}, {Ago(s.Since)}");
        row.Click += (_, _) =>
        {
            Hide();
            if (s.State == SessionState.Waiting) AnswerRequested?.Invoke(s); else OpenSession(s);
        };
        return row;

        void Add(UIElement e, int r, int c) { Grid.SetRow(e, r); Grid.SetColumn(e, c); grid.Children.Add(e); }
    }

    static TextBlock Text(string text, string brush, double size, Thickness margin, FontWeight? weight = null, bool wrap = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, Margin = margin, FontWeight = weight ?? FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    internal static void OpenSession(SessionInfo s)
    {
        if (s.HostId != null) Process.Start(new ProcessStartInfo($"claude://claude.ai/epitaxy/{s.HostId}") { UseShellExecute = true });
        else if (s.Pid is { } pid) Native.FocusHostWindow(pid);
    }

    internal static string Ago(DateTimeOffset since)
    {
        var span = DateTimeOffset.Now - since;
        return span.TotalMinutes < 1 ? T("just now", "gerade eben")
            : span.TotalHours < 1 ? T($"{(int)span.TotalMinutes} min", $"{(int)span.TotalMinutes} Min.")
            : span.TotalDays < 1 ? T($"{(int)span.TotalHours} h", $"{(int)span.TotalHours} Std.")
            : (int)span.TotalDays == 1 ? T("1 day", "1 Tag") : T($"{(int)span.TotalDays} days", $"{(int)span.TotalDays} Tage");
    }
}
