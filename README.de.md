<p align="center"><img src="docs/images/icon.png" width="96" alt=""></p>
<h1 align="center">CueBar</h1>
<p align="center">Zeigt in der Windows-11-Taskleiste, welche Claude-Code-Sitzungen dich brauchen, und lässt dich gleich dort antworten.</p>
<p align="center"><a href="README.md">English</a> · <b>Deutsch</b></p>
<p align="center"><img src="docs/images/taskbar-de.png" height="52" alt="CueBar in der Taskleiste: 2 warten, 2 laufen, 1 fertig"></p>

Im Theater zeigt ein „Cue Light“ den Leuten hinter der Bühne, wann sie dran sind. CueBar macht das für Claude Code: Es
zählt, wie viele Sitzungen auf dich warten, noch laufen oder vor Kurzem fertig wurden.

| Alle Sitzungen auf einen Blick | Auf eine fertige Runde antworten |
|---|---|
| <img src="docs/images/list-de.png" alt="Liste der wartenden, laufenden und fertigen Sitzungen"> | <img src="docs/images/answer-de.png" alt="Antwortfenster mit der Frage von Claude und Antwortvorschlägen"> |
| **Eine Frage beantworten** | **Einen Befehl erlauben oder ablehnen** |
| <img src="docs/images/question-de.png" alt="Frage mit zwei Antworten zur Auswahl"> | <img src="docs/images/permission-de.png" alt="Freigabe mit Warnung vor gelöschten Dateien"> |

*Die Projekte auf den Bildern sind erfunden.*

## Funktionen

- **Direkt antworten:** auf Fragen, Freigaben und fertige Runden. Der Dialog in Claude bleibt bedienbar, die erste Antwort zählt.
- **Schutz vor Fehlklicks:** Bei riskanten Befehlen wie Löschen oder Force-Push musst du „Erlauben“ gedrückt halten.
- **Tastenkürzel:** `Strg+Alt+W` öffnet die dringendste Sitzung. Das Kürzel lässt sich ändern.
- **Benachrichtigungen:** wenn Claude auf dich wartet oder nach langer Arbeit fertig ist, aber nicht, solange du Claude vor dir hast.
- **Hängende Sitzungen:** Eine orange Uhr markiert Sitzungen, die seit 15 Minuten nichts geschrieben haben. Auch der Pfeil in der Taskleiste wird dann orange.
- **Kontingent:** zeigt, wie viel du vom 5-Stunden- und vom Wochenlimit verbraucht hast.
- **Sprache:** wie Windows. Deutsch bei deutschem Windows, sonst Englisch.

## Installation

Du brauchst Windows 11 (x64) und die Claude-Desktop-App. Sitzungen im Terminal werden auch angezeigt, aber mit weniger
Funktionen.

1. Installiere zwei kostenlose Laufzeiten von Microsofts [.NET-11-Seite](https://dotnet.microsoft.com/download/dotnet/11.0),
   beide für Windows x64: die **.NET Desktop Runtime** und die **ASP.NET Core Runtime**. Lade dann `CueBar-win-x64.zip` aus
   dem [neuesten Release](https://github.com/donRaoulo/CueBar/releases/latest) herunter, entpacke es in einen Ordner deiner
   Wahl und starte `CueBar.exe`. Die App ist nicht signiert, deshalb kann Windows beim ersten Start warnen.

2. Damit du Fragen und Freigaben in der Taskleiste beantworten kannst, trägst du diesen Hook in
   `%USERPROFILE%\.claude\settings.json` ein. Gibt es dort schon einen Abschnitt `hooks`, ergänzt du nur den Teil
   `PermissionRequest`. Das Kennwort legt CueBar beim ersten Start an. Es steht als `Token` in `settings.json` neben `CueBar.exe`.

   ```json
   {
     "hooks": {
       "PermissionRequest": [
         {
           "hooks": [
             {
               "type": "http",
               "url": "http://127.0.0.1:47823/permission",
               "timeout": 43200,
               "headers": { "X-CueBar-Token": "DEIN_TOKEN" }
             }
           ]
         }
       ]
     }
   }
   ```

Auch ohne den Hook zeigt CueBar alle Sitzungen an und kann auf fertige Runden antworten.

## Selbst bauen

Du brauchst das [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0).

```powershell
git clone https://github.com/donRaoulo/CueBar.git
cd CueBar
dotnet publish src -c Release -o publish
.\publish\CueBar.exe
```

## Bedienung

| Aktion | Wirkung |
|---|---|
| Klick auf CueBar | Öffnet die Liste |
| Klick auf eine wartende Sitzung | Öffnet das Antwortfenster |
| Klick auf eine andere Sitzung | Öffnet sie in Claude |
| CueBar ziehen | Verschiebt die Anzeige auf der Taskleiste |
| Rechtsklick auf CueBar | Einstellungen, Tastenkürzel, Autostart, Beenden |
| `1`–`9`, `Strg+Enter`, `Esc` im Antwortfenster | Antwort wählen, senden, schließen |

## Datenschutz und Grenzen

- CueBar läuft nur auf deinem PC und sendet nichts ins Internet. Es liest die lokalen Dateien von Claude Code und der
  Claude-Desktop-App, und sein Server nimmt nur Verbindungen von deinem eigenen PC an.
- **Fertige Runden:** Dafür hat Claude Code keinen Hook. CueBar öffnet die Sitzung in Claude, fügt deine Antwort ein und
  drückt Enter, aber nur, wenn das richtige Fenster vorn ist und genau deine Antwort im Eingabefeld steht. Sonst bleibt
  sie in der Zwischenablage.
- **Der Verbrauch** kommt aus der Claude-App. Sie aktualisiert ihn nur, wenn ihr Symbol neben der Uhr in den letzten
  24 Stunden mit rechts angeklickt wurde. CueBar schickt ihr diesen Klick deshalb einmal am Tag im Hintergrund. Fehlt ein
  aktueller Wert, sagt CueBar das.
- **Pläne** werden angezeigt, aber du gibst sie in Claude frei.
- **Die Warnung vor riskanten Befehlen** sucht nach bekannten Mustern. Sie ist keine Sicherheitsprüfung.
- **Die gelesenen Dateien sind nicht dokumentiert.** Ein Update von Claude kann CueBar stören. Anzupassen sind dann
  `SessionMonitor.cs`, `Transcript.cs` und `ClaudeSender.cs` im Ordner `src`.

**Etwas klappt nicht?** Fehler stehen in `error.log` neben `CueBar.exe`. `CueBar.exe --dump status.json` speichert, was
CueBar gerade erkennt. Beide Dateien können Projektnamen enthalten, also sieh sie durch, bevor du sie weitergibst.

---

Veröffentlicht unter der [MIT-Lizenz](LICENSE).

CueBar ist ein unabhängiges Projekt und steht in keiner Verbindung zu Anthropic. Claude ist eine Marke von Anthropic.
