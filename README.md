<p align="center"><img src="docs/images/icon.png" width="96" alt=""></p>
<h1 align="center">CueBar</h1>
<p align="center">See on the Windows 11 taskbar which Claude Code sessions need you, and answer them right there.</p>
<p align="center"><b>English</b> · <a href="README.de.md">Deutsch</a></p>
<p align="center"><img src="docs/images/taskbar-de.png" height="52" alt="CueBar on the taskbar: 2 waiting, 2 running, 1 finished"></p>

In the theater, a cue light tells people backstage when it is their turn. CueBar does the same for Claude Code: it
counts the sessions that are waiting for you, still running, or recently finished.

| All sessions at a glance | Answer a finished turn |
|---|---|
| <img src="docs/images/list-en.png" alt="List of waiting, running and finished sessions"> | <img src="docs/images/answer-en.png" alt="Answer window with Claude's question and suggested answers"> |
| **Answer a question** | **Allow or deny a command** |
| <img src="docs/images/question-en.png" alt="Question with two options"> | <img src="docs/images/permission-en.png" alt="Permission request with a warning about deleted files"> |

*The projects in these pictures are made up.*

## Features

- **Answer from the taskbar:** questions, permissions and finished turns. The dialog in Claude stays usable, and the first answer counts.
- **Protection against misclicks:** for risky commands such as deleting or force-pushing, you have to press and hold "Allow".
- **Keyboard shortcut:** `Ctrl+Alt+W` opens the most urgent session. You can change the shortcut.
- **Notifications:** when Claude is waiting for you or has finished a long task, but not while you are looking at Claude.
- **Stalled sessions:** an orange clock marks sessions that have not written anything for 15 minutes. The arrow on the taskbar then turns orange too.
- **Usage:** shows how much of your 5-hour and weekly limits you have used.
- **Language:** follows Windows. German on a German Windows, English everywhere else.

## Installation

You need Windows 11 (x64) and the Claude desktop app. Sessions in a terminal are shown too, but with fewer features.

1. Install two free runtimes from Microsoft's [.NET 11 page](https://dotnet.microsoft.com/download/dotnet/11.0), both for
   Windows x64: the **.NET Desktop Runtime** and the **ASP.NET Core Runtime**. Then download `CueBar-win-x64.zip` from the
   [latest release](https://github.com/donRaoulo/CueBar/releases/latest), extract it to a folder of your choice and start
   `CueBar.exe`. The app is not signed, so Windows may show a warning on the first start.

2. To answer questions and permissions from the taskbar, add this hook to `%USERPROFILE%\.claude\settings.json`.
   If the file already has a `hooks` section, add only the `PermissionRequest` part to it.
   CueBar creates the token on its first start. You find it as `Token` in `settings.json` next to `CueBar.exe`.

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
               "headers": { "X-CueBar-Token": "YOUR_TOKEN" }
             }
           ]
         }
       ]
     }
   }
   ```

Without the hook, CueBar still shows all sessions and can answer finished turns.

## Build it yourself

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0).

```powershell
git clone https://github.com/donRaoulo/CueBar.git
cd CueBar
dotnet publish src -c Release -o publish
.\publish\CueBar.exe
```

## Usage

| Action | Result |
|---|---|
| Click CueBar | Opens the list |
| Click a waiting session | Opens the answer window |
| Click any other session | Opens it in Claude |
| Drag CueBar | Moves it along the taskbar |
| Right-click CueBar | Settings, shortcut, start with Windows, quit |
| `1`–`9`, `Ctrl+Enter`, `Esc` in the answer window | Choose an answer, send, close |

## Privacy and limits

- CueBar runs only on your PC and sends nothing to the internet. It reads the local files of Claude Code and the Claude
  desktop app, and its server accepts connections from your own PC only.
- **Finished turns:** Claude Code has no hook for these. CueBar opens the session in Claude, pastes your answer and
  presses Enter, but only if the right window is in front and exactly your answer is in the message box. Otherwise the
  answer stays on the clipboard.
- **Usage** comes from the Claude app, which stops updating it unless its icon next to the clock was right-clicked within
  the last 24 hours. CueBar therefore sends the app that click once a day, in the background. If there is no recent value,
  CueBar says so.
- **Plans** are shown, but you approve them in Claude.
- **The warning for risky commands** looks for known patterns. It is not a security check.
- **The files it reads are not documented.** An update to Claude can break CueBar. `SessionMonitor.cs`, `Transcript.cs`
  and `ClaudeSender.cs` in `src` are the places to look.

**Something not working?** Errors are written to `error.log` next to `CueBar.exe`. `CueBar.exe --dump status.json` saves
what CueBar currently detects. Both files can contain project names, so check them before you share them.

---

Released under the [MIT License](LICENSE).

CueBar is an independent project and is not affiliated with or endorsed by Anthropic. Claude is a trademark of Anthropic.
