using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CueBar;

/// <summary>Nimmt ein neues Tastenkürzel auf, indem der Benutzer es drückt.</summary>
public partial class ShortcutWindow : Window
{
    const int ProbeId = 2;

    readonly IntPtr _handle;
    readonly Action<Shortcut> _save;
    readonly Native.Rect _anchor;
    Shortcut _chosen;

    internal ShortcutWindow(Shortcut current, Native.Rect anchor, Action<Shortcut> save)
    {
        InitializeComponent();
        Title = Heading.Text = T("Change shortcut", "Tastenkürzel ändern");
        Intro.Text = T("Press the keys you want to use.", "Drück jetzt die Tasten, die du benutzen willst.");
        ResetButton.Content = T("Default", "Standard");
        CancelButton.Content = T("Cancel", "Abbrechen");
        SaveButton.Content = T("Save", "Speichern");
        (_save, _anchor) = (save, anchor);
        Theme.Apply(Resources, Theme.Dark("AppsUseLightTheme"));
        _handle = new WindowInteropHelper(this).EnsureHandle();
        Native.MakeToolWindow(_handle, noActivate: false);
        Native.RoundCorners(_handle);
        SizeChanged += (_, _) => Native.PlaceAbove(_handle, _anchor);
        PreviewKeyDown += OnKey;
        PreviewKeyUp += (_, _) => { if (!SaveButton.IsEnabled && Keyboard.Modifiers == ModifierKeys.None && Keys.Text.EndsWith("+…")) Choose(_chosen); };
        ResetButton.Click += (_, _) => Choose(Settings.DefaultShortcut);
        CancelButton.Click += (_, _) => Close();
        SaveButton.Click += (_, _) => Save();
        Choose(current);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, _ => e.Key };
        // Ohne Zusatztaste bleiben Esc, Tab, Enter und Leertaste für die Bedienung des Fensters.
        if (Keyboard.Modifiers == ModifierKeys.None && key == Key.Escape) { Close(); return; }
        if (Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift && key is Key.Tab or Key.Enter or Key.Space) return;
        e.Handled = true;
        // ModifierKeys hat dieselben Werte wie RegisterHotKey; die Windows-Taste gehört dem System.
        Press((uint)(Keyboard.Modifiers & ~ModifierKeys.Windows), key);
    }

    void Press(uint modifiers, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            Keys.Text = Shortcut.ModifierText(modifiers) + "…";
            ShowStatus(T("Keep holding and press one more key, for example a letter.", "Halten und noch eine Taste dazu drücken, zum Beispiel einen Buchstaben."), "Muted");
            SaveButton.IsEnabled = false;
            return;
        }
        Choose(new Shortcut(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key)));
    }

    void Choose(Shortcut shortcut)
    {
        _chosen = shortcut;
        var problem = shortcut.Problem();
        if (problem == null)
        {
            if (shortcut.Register(_handle, ProbeId)) Shortcut.Unregister(_handle, ProbeId);
            else problem = T("Another program already uses this shortcut.", "Dieses Kürzel benutzt schon ein anderes Programm.");
        }
        Keys.Text = shortcut.ToString() is var text && text.EndsWith('+') ? text + "?" : text;
        ShowStatus(problem ?? T("Available. It works everywhere in Windows, so other programs will no longer receive it.", "Frei. Das Kürzel gilt überall in Windows, andere Programme bekommen es dann nicht mehr."), problem == null ? "Muted" : "Waiting");
        SaveButton.IsEnabled = problem == null;
        // Danach genügt Enter zum Speichern.
        if (problem == null) SaveButton.Focus();
    }

    void Save()
    {
        _save(_chosen);
        PreviewKeyDown -= OnKey;
        SaveButton.IsEnabled = ResetButton.IsEnabled = CancelButton.IsEnabled = false;
        ShowStatus(T($"Saved. {_chosen} now opens the waiting session.", $"Gespeichert. {_chosen} öffnet ab jetzt die wartende Sitzung."), "Finished");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        timer.Tick += (_, _) => { timer.Stop(); Close(); };
        timer.Start();
    }

    void ShowStatus(string text, string brush)
    {
        Status.Text = text;
        Status.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, brush);
    }
}
