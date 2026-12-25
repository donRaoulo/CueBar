using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace CueBar;

public partial class App : Application
{
    Mutex? _single;

    string _lastError = "";

    void LogError(Exception error)
    {
        var text = error.ToString();
        if (text == _lastError) return; // Wiederkehrende Fehler aus den Timern nicht jede Sekunde schreiben
        _lastError = text;
        try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "error.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\n\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--dump", var target])
        {
            var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() } };
            File.WriteAllText(target, JsonSerializer.Serialize(new SessionMonitor().Read(TimeSpan.FromHours(Settings.Load().RecentHours)), options));
            Shutdown();
            return;
        }

        // Ein Fehler in einem Fenster soll nicht die ganze Anzeige beenden.
        DispatcherUnhandledException += (_, error) => { LogError(error.Exception); error.Handled = true; };

        var show = new EventWaitHandle(false, EventResetMode.AutoReset, "CueBar.Show");
        _single = new Mutex(true, "CueBar.Instance", out var first);
        if (!first) { show.Set(); Shutdown(); return; }

        var pill = new PillWindow();
        pill.Show();
        new Thread(() => { while (show.WaitOne()) Dispatcher.BeginInvoke(pill.OpenFlyout); }) { IsBackground = true }.Start();
    }
}

public static class Theme
{
    public static bool Dark(string valueName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue(valueName) is 0;
    }

    /// <summary>Setzt die Farben als Ressourcen; dunkle und helle Töne sind so gewählt, dass die Symbole auf beidem lesbar bleiben.</summary>
    public static void Apply(ResourceDictionary r, bool dark)
    {
        void Set(string key, string color) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!; b.Freeze(); r[key] = b; }
        Set("Back", dark ? "#2C2C2C" : "#F9F9F9");
        Set("Field", dark ? "#1F1F1F" : "#FFFFFF");
        Set("OnAccent", dark ? "#10202E" : "#FFFFFF");
        Set("Line", dark ? "#454545" : "#D6D6D6");
        Set("Text", dark ? "#FFFFFF" : "#1B1B1B");
        Set("Muted", dark ? "#B4B4B4" : "#5F5F5F");
        Set("Hover", dark ? "#14FFFFFF" : "#0F000000");
        Set("Waiting", dark ? "#FFB547" : "#A85B00");
        Set("Running", dark ? "#6CB8FF" : "#0063B8");
        Set("Finished", dark ? "#7FD18B" : "#1B7A32");
    }
}
