# claudvis

A small pixel robot that lives on your Windows desktop. It shows what your Claude Code sessions are doing, takes typed or spoken requests, and carries out tasks on your PC.

![The robot's moods: idle, working, needs you, done, asleep and being dragged](docs/moods.png)

## What it does

- **Shows your sessions.** It types on a laptop while a session is working, waves when one needs you, celebrates when one finishes and falls asleep when things are quiet.
- **Click it** to jump to the active session in the desktop app, VS Code or a terminal.
- **Hover over it** to type a request or record a voice note. The box appears straight away and goes when you move off it, unless you have half-written text, a recording or a question open.
- **Say "Hey Claude"** followed by a request, such as "open the calculator" or "what's the news in Leeds?". It can search the web and speaks its answers out loud.
- **Ask about what's on your screen**, such as "what does this error mean?" or "where do I click to export?". It looks at the moment you ask, and puts a ring around the thing you need. Turn on **See my screen when I ask** in the right-click menu first.
- **To stop it talking**, click it or say "Hey Claude, stop". Untick **Speak answers** in the right-click menu to keep it quiet.
- **Drag it** anywhere. Right-click for size, startup, listening and quit.

## Requirements

- Windows 10 or 11, 64-bit. The C# compiler it uses comes with Windows.
- [Claude Code](https://code.claude.com/docs), installed and signed in. Requests count towards your plan's usage.
- For voice: Python 3.9 or later with [faster-whisper](https://github.com/SYSTRAN/faster-whisper).

## Install

Build it into a folder you want to keep it in:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -OutDir "$HOME\ClaudeBuddy"
```

Set up voice (optional). The last command downloads the speech model, about 480 MB:

```powershell
py -m venv "$HOME\ClaudeBuddy\voice"
& "$HOME\ClaudeBuddy\voice\Scripts\pip" install faster-whisper
& "$HOME\ClaudeBuddy\voice\Scripts\python" -c "from faster_whisper import WhisperModel; WhisperModel('small.en')"
```

Run `ClaudeBuddy.exe` once, quit it from the right-click menu, then add the full path to that Python to the `settings.txt` it created next to itself:

```
whisperPython=C:\path\to\ClaudeBuddy\voice\Scripts\python.exe
```

Start it again and it's ready.

On first run it adds itself to Windows startup and, once voice is set up, listens for "Hey Claude" all the time. Both can be turned off in the right-click menu.

## Settings

`settings.txt` holds one `key=value` per line. Quit the robot before editing it.

| Key | Meaning |
|---|---|
| `whisperPython` | Python that has faster-whisper installed |
| `claudePath` | `claude.exe`, if it isn't found automatically |
| `listen` | `1` to listen for "Hey Claude", `0` to stay muted |
| `speak` | `1` to speak answers, `0` for text only |
| `size` | `1`, `2` or `3` |
| `see` | `1` to let it look at your screen when you ask for help (off at first; also in the right-click menu) |
| `private` | Extra words, separated by commas. Windows with one in their title or program name are blacked out of pictures |
| `hideFullScreen` | `1` to hide during full-screen apps |

## Safety and privacy

- Opening installed apps, games and websites happens straight away. So do commands that only look things up, such as `ipconfig` or listing a folder.
- Everything else needs a click on the robot: uninstalling, reading or changing files, and any command it doesn't recognise as a plain lookup. A spoken "yes" is never accepted.
- Apps can only be opened or uninstalled if Windows lists them as installed.
- Speech is recognised on your PC. Always-on audio stays in memory; voice notes are deleted once they've been turned into text. The text of a request is sent to Claude, except for "open" requests that clearly name one installed app. The time, memory and disk space, how long the PC has been on and its local IP address go with it, so questions about them are answered faster.
- Web pages can contain planted instructions, so once a request has used the web, commands on the PC need a click for the rest of that request, even lookups.
- Looking at your screen is off until you turn it on. After that, a request that sounds like it's about the screen sends one picture of the screen you're using to Claude, and Claude can take another while it works on a request. It never looks between requests, and pictures aren't saved on your PC.
- Windows that look like private browsing, password managers or banking are blacked out, going by their title and program name. That can miss some: Chrome doesn't always mark Incognito windows, and only a browser's open tab is in its title. Add your own words with `private`.
- Once it has seen your screen, it asks before using any web address longer than a plain site name, until it starts a fresh conversation. It can still search the web.
- The ring only points. It never clicks or types for you.
- Answers are spoken by Windows' own voice, on your PC. Headlines come from Google News and forecasts from [Open-Meteo](https://open-meteo.com), which see the place or subject asked about.
- `listen.log` records when the wake word was heard, never what was said.

## How it fits together

| File | Role |
|---|---|
| `src/Buddy.cs` | The robot's window, moods, hover and menu |
| `src/Robot.cs` | Draws each frame of the robot |
| `src/PromptPanel.cs` | The hover box and approval buttons |
| `src/Agent.cs` | Runs requests and passes permission questions to the user |
| `src/Ahead.cs` | Looks up news, weather and PC facts before Claude has to ask |
| `src/Eyes.cs` | Takes pictures of the screen and blacks out private windows |
| `src/Pointer.cs` | The ring that shows where to click |
| `src/LookOnly.cs` | Decides which commands only look things up; checked by `tests/look-only.ps1` |
| `src/Pc.cs` | Finds, opens and uninstalls apps and fetches headlines, served as MCP tools |
| `src/Sessions.cs`, `src/Links.cs` | Read session status and jump to a session |
| `src/WakeWord.cs`, `src/listen.py` | Microphone and wake word |
| `src/Voice.cs`, `src/transcribe.py` | Voice notes |
| `src/Speech.cs` | Speaks answers |
| `src/Sheet.cs` | Renders every mood to one image, for working on the art |
