# FastPopup 0.3.1

- Fixed Alt+D opening an empty popup although a word was selected, in Firefox and other apps where the
  word has to be copied. There were two causes. Letting go of Alt moved
  some apps to their menu before the copy arrived, and after one such lookup FastPopup itself blocked
  the next copy.
- Highlighted words are also found on pages that keep focus in an empty field, as Google Docs does.
- Holding the shortcut down no longer risks typing a letter into the app you are in.

# FastPopup 0.3.0

- The popup is now a notch. It hangs from the top of the screen, shows the word while it looks it up,
  and opens into the result. Copies that used the old default place, beside the cursor, move to the
  notch once; Settings can move them back.
- Pure black and white throughout. The blue accent is gone, and so is the old icon.
- The search box is also the title, so the word is no longer written twice.
- Synonyms can be clicked to look them up.
- The last result stays visible, dimmed, while the next one loads, so the popup no longer collapses
  between words.
- Closing the popup gives the keyboard back to the app you were in.

# FastPopup 0.2.0

## Fixed

- `Alt+Up` and `Alt+Down` now walk through recent lookups. They did nothing before.
- A page that stalls part way gives up after 8 seconds. It used to spin forever.
- Starting FastPopup twice no longer crashes the second copy.
- Password fields are recognised and skipped.
- The clipboard is left alone when its contents could not be put back.
- Words answered from the cache appear in history, and the star is right for words you type.
- Short Persian lines start at the right edge, and faint text is easier to read.
- `Enter` on a focused button presses that button.

# FastPopup 0.1.0

First version. A system-wide English to Persian popup dictionary for Windows.

## What works

- **Global shortcut**, `Alt+D` by default, rebindable from Settings without restarting. A clash
  with another application is reported rather than silently failing.
- **Selection capture** from any application, tried as UI Automation first and a simulated copy
  second. Measured at 25 to 50 ms through UI Automation in Chrome, with the clipboard untouched.
- **Clipboard preservation** across every format that can be round-tripped, gated on the clipboard
  sequence number so newer content is never overwritten.
- **Overlay** near the cursor, borderless, always on top, out of the taskbar and Alt+Tab, aware of
  per-monitor DPI and of the work area. Visible 57 ms after the shortcut.
- **Fastdic lookup** through ordinary public word pages, with parts of speech kept separate,
  phonetics, US and UK pronunciation audio, CEFR bands, inflected forms, example sentences with
  translations, and synonyms.
- **Persian rendering** verified against the specification's own test strings, including every
  zero-width non-joiner case.
- Copy, save, open on Fastdic, and full keyboard navigation.
- SQLite cache and local history, a stale-cache fallback when Fastdic is unreachable, and an
  offline state that explains itself.
- Tray menu, settings, first-run window, light, dark and system themes.
- Per-user installer that needs no administrator rights.

## Measurements

| | |
|---|---|
| Shortcut to overlay visible | 57 ms |
| Selection capture, UI Automation | 25 to 50 ms |
| Installer size | 44.5 MB |
| Private memory, idle | 64 MB |

## Known limitations

- Capture does not work in applications running as administrator. FastPopup deliberately does not
  run elevated.
- Applications that draw their own text with no accessibility surface and no copy support cannot
  be read.
- No OCR, so text has to be selectable.
- Longer phrases may return no dictionary entry. The app says so rather than routing to a paid
  translation service.
- Example sentence audio is parsed but not played; only word pronunciation is.
- Windows only. The presentation layer would need rewriting for macOS or Linux.

## Not included

Favourites are stored and exportable, but the TOEFL study mode, spaced repetition, Anki export,
OCR capture and contextual sentence capture are deliberately left for later.
