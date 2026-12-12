# FastPopup

A system-wide English to Persian popup dictionary for Windows.

Select an English word in any application, press `Alt+D`, and its Persian meaning drops from a
black notch at the top of the screen. No browser tab, no window switching.

```
SELECT WORD  →  Alt+D  →  PERSIAN MEANING
```

FastPopup runs in the notification area and stays out of the way until you need it.

![The popup closed, as a small black notch showing the word "contemplate", and open, with its Persian meanings](docs/screenshots/overlay.png)

*Left: while it looks the word up. Right: the result. The text in this picture is sample data, not Fastdic content.*

---

## Requirements

- Windows 10 or 11, x64
- No administrator rights, and none are requested

To build it yourself you also need the [.NET 10 SDK](https://dotnet.microsoft.com/download).
End users need neither the SDK nor .NET installed: the release build is self-contained.

---

## Install

Download `FastPopup-Setup` from the [latest release](https://github.com/moshtaqi/FastPopup/releases/latest)
and run it, or [build it yourself](#development). The installer puts the app in your user profile, adds a Start Menu entry and registers a normal uninstall entry. Settings and
saved words survive an update.

The installer is not code-signed, so Windows SmartScreen will warn about it. Choose **More info**, then
**Run anyway**.

---

## Using it

| Action | Shortcut |
|---|---|
| Look up the selected word | `Alt+D` |
| Close the popup | `Esc` |
| Search what you typed | `Enter` |
| Focus the search box | `Ctrl+L` |
| Copy the Persian meanings | `Ctrl+C` |
| Save the word | `Ctrl+S` |
| Play pronunciation | `Ctrl+P` |
| Open on Fastdic | `Ctrl+O` |
| Previous, next lookup | `Alt+Up`, `Alt+Down` |

Pressing `Alt+D` with nothing selected opens the popup with the search box focused, so you can
just type. With a word already captured, start typing to replace it.

Left-click the tray icon to search. Right-click it for history, settings and quit. Closing the
popup does not quit the app; only tray **Quit** does.

Click a synonym to look it up.

### Where it appears

The popup hangs from the top centre of whichever screen the cursor is on. If you would rather have it
beside the cursor, in the centre, or where it last was, choose that in Settings. It is pure black in
every theme. If Windows' animation effects are off, it appears without moving.

### Changing the shortcut

Settings, then click the shortcut box and press the combination you want. It rebinds immediately.
If another application already holds that combination, FastPopup says so and keeps the old one
rather than leaving you without a working shortcut.

---

## How it captures text

Two strategies, tried in order.

1. **UI Automation** reads the selection directly from the focused control. Nothing is copied and
   your clipboard is never touched. This works in Chrome, Edge, Firefox, Notepad, Word, VS Code
   and most standard controls, usually in well under a tenth of a second.
2. **Simulated copy** sends `Ctrl+C` and watches the clipboard sequence number. This is the
   compatibility path for applications that expose nothing to UI Automation.

When the second path runs, your clipboard is saved in every format that can be preserved and put
back afterwards. If it holds something that cannot be put back, FastPopup does not copy at all. If
another program writes to the clipboard in the meantime, that newer content is left alone.

You can force one strategy in Settings if you prefer.

---

## Known limitations

- **Applications running as administrator.** Windows blocks a normal-privilege app from reading
  their selection or sending them keystrokes. FastPopup deliberately does not run elevated, so
  capture will not work there. Type the word into the popup instead.
- **Canvas-drawn and custom controls.** Some applications draw their own text with no accessibility
  surface and no copy support. Nothing can read a selection there.
- **Password fields.** Recognised and skipped, by design.
- **Images and scanned PDFs.** There is no OCR. Text has to be selectable.
- **Phrases.** Fastdic answers best for single words. Longer phrases may return no dictionary
  entry, and FastPopup says so rather than silently routing you to a paid translation service.
- **Sentence audio.** Only word pronunciation is played, not the example sentences.

---

## Privacy

FastPopup sends the word or phrase you search to Fastdic, and nothing else. Not the surrounding
document, not the application you were in, not your clipboard, not screenshots.

Search history is stored locally on this computer when history is enabled, and holds only the
queries themselves. Nothing is synced anywhere. There is no analytics, no telemetry, no account,
no keylogging and no clipboard monitoring. The only key the app listens for is the shortcut you
registered.

Clear history and cache any time from Settings, then Data.

Data locations:

```
%APPDATA%\FastPopup\settings.json          settings
%LOCALAPPDATA%\FastPopup\fastpopup.db      cache, history, saved words
%LOCALAPPDATA%\FastPopup\logs\             logs, kept for 7 days
```

---

## Development

```bash
dotnet restore
dotnet build
dotnet run --project src/FastPopup.App
```

Run the tests:

```bash
dotnet test
```

Run against sample data, without touching the network (Debug builds only):

```bash
dotnet run --project src/FastPopup.App -- --mock
```

Keep a development copy apart from an installed one, with its own settings, history and lock:

```powershell
$env:FASTPOPUP_HOME = "C:\some\folder"
```

Check that Fastdic's pages still look the way the parser expects. This makes one real request:

```powershell
$env:FASTPOPUP_LIVE = 1; dotnet test
```

Verbose logging, which is the only mode that records query text:

```bash
dotnet run --project src/FastPopup.App -- --debug
```

Build a release:

```bash
dotnet publish src/FastPopup.App -c Release -r win-x64 --self-contained true -p:DebugType=none -o dist/FastPopup
```

Build the installer, which requires [Inno Setup](https://jrsoftware.org/isdl.php):

```bash
iscc installer/FastPopup.iss
```

### Layout

```
src/FastPopup.Core/     Provider, parsing, cache, history, settings. No UI, no Windows API
src/FastPopup.App/      WPF overlay, tray, hotkey, selection capture, Win32 interop
tests/                  Unit and integration tests
fixtures/fastdic/       Small hand-written pages in Fastdic's layout, for the parser tests
docs/                   Architecture and the Fastdic integration research record
```

See [ARCHITECTURE.md](ARCHITECTURE.md) for how the pieces fit together, and
[docs/FASTDic_INTEGRATION.md](docs/FASTDic_INTEGRATION.md) for exactly how Fastdic is read and why.

---

## Attribution

Dictionary content comes from [Fastdic](https://fastdic.com/) and is shown with the label
`Source: Fastdic`. It remains the property of its owners and is not covered by the licence below.

FastPopup is an independent utility and is not affiliated with Fastdic. It ships none of Fastdic's
branding, bundles no credentials, and bypasses no access control. Only ordinary free word lookup
is used.

## Licence

MIT. See [LICENSE](LICENSE).
