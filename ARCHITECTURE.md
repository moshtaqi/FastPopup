# Architecture

## Why C# and WPF

The specification proposed Tauri. The stack was reconsidered because almost every hard requirement
in this app is Win32 plumbing, and Tauri contributes nothing to that part: `SendInput`, clipboard
preservation across formats, UI Automation, DPI-aware multi-monitor placement, the tray icon and
the global hotkey all have to be written by hand either way.

.NET gives three of those as supported managed APIs:

| Requirement | .NET | Rust equivalent |
|---|---|---|
| Read a selection without the clipboard | `System.Windows.Automation`, in the framework | Hand-written COM interop |
| Preserve every clipboard format | `Clipboard.GetDataObject` / `SetDataObject` | Raw OLE and HGLOBAL marshalling |
| SendInput, hotkey, monitor work area | Short, well-documented P/Invoke | Comparable |

Those map exactly onto the spec's own top three priorities: a reliable hotkey, reliable capture,
and non-destructive clipboard handling.

The one real risk was Persian typography, since Chromium's bidi engine is flawless and WPF's is
merely good. That was verified first, before anything else was built, against the spec's own test
strings. WPF shapes them correctly, including every zero-width non-joiner case such as `می‌تواند`,
`بی‌نتیجه` and `گذشته‌ی`. Had it not, a WebView2 control could have been dropped into the results
pane while every piece of native code stayed put. That escape hatch does not exist in reverse.

The cost of this choice is cross-platform reach. macOS and Linux were nice-to-have items in the
spec, and they are now out of reach without a rewrite of the presentation layer.

---

## Shape

```
┌──────────────────────────── FastPopup.App (WPF, net10.0-windows) ───────────────────────────┐
│                                                                                             │
│  Views            OverlayWindow · SettingsWindow · HistoryWindow · FirstRunWindow            │
│  ViewModels       OverlayViewModel — query lifecycle, display shapes                         │
│  Tray             TrayIcon (Shell_NotifyIcon + a WPF context menu)                           │
│  Capture          SelectionCaptureService → UiAutomationCapture, ClipboardCapture            │
│  Interop          NativeMethods · GlobalHotkeyService · InputSimulator · ClipboardGuard       │
│                   OverlayPositioner · StaExecutor · HotkeyDefinition                         │
│  Services         Log · ThemeManager · StartupRegistration · ExternalLauncher                │
│  Audio            PronunciationPlayer                                                        │
└────────────────────────────────────────┬────────────────────────────────────────────────────┘
                                         │ only through DictionaryService and the models
┌────────────────────────────────────────▼────────────────────────────────────────────────────┐
│                     FastPopup.Core (net10.0, no UI, no Windows API)                          │
│                                                                                             │
│  DictionaryService   cache → dedupe → rate limit → provider → history → stale fallback       │
│  Providers           IDictionaryProvider → FastdicProvider, MockDictionaryProvider           │
│                      FastdicHtmlParser (the only code that knows Fastdic markup)             │
│  Models              DictionaryEntry · MeaningGroup · Sense · Phonetic · Example             │
│  Storage             AppDatabase (migrations) · CacheStore · HistoryStore · FavoritesStore    │
│  Settings            AppSettings · SettingsStore · AppPaths                                  │
│  Text                QueryNormalizer                                                         │
└─────────────────────────────────────────────────────────────────────────────────────────────┘
```

`FastPopup.Core` targets plain `net10.0` on purpose. It has no reference to WPF or to any Windows
API, which is what makes the provider, parser, cache and normaliser testable without a desktop.

---

## The decisions that shaped the code

### Show the popup before capturing, without taking focus

Capture sends `Ctrl+C` to whatever window is in front. If the overlay took focus first, the copy
would land in our own search box and nothing would ever be captured. But waiting for capture before
showing anything would make the app feel slow.

Both are satisfied by showing the overlay with `WS_EX_NOACTIVATE` set, so Windows leaves focus
where it is, then clearing the style and taking focus once capture has finished. Measured: the
overlay is on screen 57 ms after the shortcut, and the source application keeps focus throughout
the capture.

### Release the modifiers before simulating the copy

The shortcut that triggered capture is almost always still physically held. Sending `Ctrl+C` while
Alt is down delivers `Ctrl+Alt+C`, so the default `Alt+D` binding would copy nothing at all.
`InputSimulator` synthesises key-up for Alt, Shift, Win and Ctrl first, then sends a clean
`Ctrl+C`. On a partial send it releases Ctrl explicitly rather than risk leaving it stuck down.

### Alt is never released on its own

Windows swallows the D of Alt+D, so the source application would see Alt pressed and released alone,
which means "go to the menu bar". Firefox does exactly that, and the simulated copy then reaches the
menu instead of the page. `InputSimulator.MaskMenuKeys` sends one unassigned key as soon as the shortcut
arrives, which cancels it. The copy then waits up to 300 ms for the shortcut to be let go, and is sent a
second time if the first is not answered.

### Waiting must not mean not answering

Restoring the clipboard makes FastPopup its owner, and Windows asks the owner synchronously before
another program may copy. While the capture thread slept waiting for that copy, it could not answer, so
the two waited for each other and every second lookup failed. Waits on the capture threads go through
`StaExecutor.Wait`, which keeps answering.

### Never overwrite a newer clipboard

`ClipboardGuard` snapshots every format it can round-trip, not just text, so copying a spreadsheet
range and then looking up a word does not quietly downgrade the clipboard to plain text. The
restore is gated on the clipboard sequence number: if anything wrote after our copy, that content
wins and the snapshot is discarded. If the sequence number never moved, nothing was copied, so
there is nothing to restore and the clipboard is left untouched. If the clipboard holds only things
that cannot be put back, the copy is never sent.

### Two apartments for capture

UI Automation can block on an unresponsive application. It runs on its own STA thread, separate
from the clipboard strategy's, so a hang in one cannot take the fallback down with it. Both are
wrapped in timeouts, 250 ms and 1.6 s, and neither runs on the dispatcher, so the overlay stays
responsive regardless.

### Position in physical pixels

All placement arithmetic reads cursor position, monitor work area and DPI straight from Win32 and
never goes through WPF's device-independent units. On a desktop where two displays run at different
scale factors, converting through WPF coordinates is precisely where half-off-screen bugs come
from. The overlay flips to the other side of the cursor when it would overflow, then clamps to the
work area, and re-runs on every content resize because the popup grows as results arrive. The notch is simpler: it
is centred against the top of the work area.

### The window never resizes, the shape inside it does

Resizing a transparent window on every frame stutters, because Windows reallocates its surface each
time. So the window has one fixed size and `NotchSurface` draws a black shape inside it. The contents
are laid out once at full width and clipped to the shape, so no text reflows during the animation.
Width, height and corner radius are each driven by a `Spring`, which keeps its speed when the target
changes. A result that arrives halfway through the closed notch's entrance bends the movement instead
of restarting it. Windows passes clicks through the fully transparent part of the window, though not
through the soft shadow.

### Two parsing layers for one provider

`FastdicHtmlParser` reads the rendered result blocks for the full shape, and the page's schema.org
`DefinedTermSet` as a stable second source. The structured data is flatter, carrying no
part-of-speech grouping, but it is published for machine consumers and so is far less likely to
move. If the markup layer returns nothing, the structured layer still produces meanings. If both
return nothing on an HTTP 200, that raises `FormatChanged` rather than an empty result, because
showing nothing would be indistinguishable from "no entry" and would be a wrong answer rather than
a visible failure.

### Senses grouped by consecutive runs

Fastdic interleaves parts of speech. `record` lists verb senses, then noun senses, then an
adjective, then more verb senses. Grouping every occurrence of "verb" together would reorder senses
the provider deliberately kept apart, so only adjacent runs are grouped and document order survives.

### One shared fetch, with per-caller cancellation

Identical concurrent lookups share a single request. That shared request deliberately runs with no
caller's cancellation token: if it inherited one, the first caller to abandon its lookup would
cancel the request every other caller is waiting on. Each caller awaits with `WaitAsync(ct)`
instead, so a superseded query abandons its own wait while the fetch completes and fills the cache.

### Stale beats an error screen

When the provider fails and a cached copy exists, the cached copy is shown with a note saying so.
`CacheStore.TryGet` therefore returns expired entries flagged rather than hiding them, which is
what makes both the offline path and the provider-outage path work.

### Request identity in the view model

Every lookup takes a monotonic id. A response is applied only if its id is still the newest, so a
slow early query can never overwrite a fast later one. Typing is debounced 320 ms; Enter bypasses it.

---

## Data

SQLite at `%LOCALAPPDATA%\FastPopup\fastpopup.db`, WAL mode, four numbered migrations tracked with
`PRAGMA user_version` and applied transactionally.

| Table | Holds |
|---|---|
| `dictionary_cache` | Serialised entries keyed by provider, normalised query and payload schema version |
| `lookup_history` | The query, when, which provider, whether it succeeded. Nothing else |
| `favorites` | Saved words with their entry, plus tags and a mastery counter for a later study mode |

The cache key carries a payload schema version, so an entry written by an older build is never
deserialised into a changed shape; it simply misses.

Settings are JSON at `%APPDATA%\FastPopup\settings.json`, written to a temporary file and moved
into place so an interrupted save cannot truncate them, and validated on load so a hand-edited
file cannot put the app into an unusable state.

---

## Security posture

- Runs `asInvoker`. Elevation is never requested, which is why capture cannot reach elevated
  applications. That trade is deliberate: a permanently elevated dictionary is a worse outcome.
- No keyboard hook. `RegisterHotKey` delivers `WM_HOTKEY` to a message-only window, so the app is
  never told about any key other than the shortcut it registered.
- No clipboard monitoring. The clipboard is read only during an explicit capture.
- Audio URLs are validated twice, in the parser and again before playback: HTTPS only, host must be
  `fastdic.com` or a subdomain.
- Browser launches go through an allowlist. Provider markup can never cause an arbitrary process
  to start.
- Provider responses are parsed into typed fields. No provider HTML or script is ever rendered or
  executed.
- Synthetic keystrokes carry a signature in `dwExtraInfo`, so the app's own input is identifiable.
- Queries are logged only under `--debug`. Clipboard contents, captured text and response bodies
  are never logged at any level.

---

## Testing

87 tests. 86 run offline; one optional test makes a real lookup.

- **Parser** against hand-written pages in Fastdic's layout, in `fixtures/fastdic/`. The optional live
  test is the early warning for a redesign.
- **Provider**: stalled pages, unknown words, rate limits and retries.
- **History trail**: where Alt+Up and Alt+Down go.
- **Normalisation**, including that the zero-width non-joiner survives, since it is a real
  letter-joining control in Persian rather than junk to strip.
- **Service**: cache hit and miss, stale fallback, not-found kept distinct from error, shared
  requests, cancellation isolation, history and cache toggles.
- **Storage**: migrations, expiry, pruning, history cap and deduplication, favourites.
- **Settings**: defaults, clamping, enum repair, corrupt-file recovery.

Selection capture, hotkey registration and overlay placement are verified by hand against the
compatibility matrix, since they depend on other running applications.
