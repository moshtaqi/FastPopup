# Fastdic integration

Research record for the `FastdicProvider`. Investigated on **2026-09-12** against the live public
site using ordinary browser developer tools and plain HTTP requests.

The parser was last checked against the live site on **2026-12-12**.

Re-verify this document before changing the provider. Fastdic can change its pages at any time.

---

## 1. Summary of the decision

| Question | Finding |
|---|---|
| Documented public API? | None found |
| Structured JSON endpoint for free lookup? | None. The word page is fully server rendered |
| Tier chosen | **Tier 2 — ordinary public HTML page parsing** |
| Auth or subscription needed for word lookup? | No |
| Credentials, cookies or tokens shipped? | None. The app sends no cookies and stores no secrets |

Word pages are plain server-rendered HTML served over HTTPS, and each one embeds a
schema.org `DefinedTermSet` block that declares `"isAccessibleForFree": true`. The app issues one
GET per user-initiated lookup, caches aggressively, and rate limits itself.

Nothing in the integration bypasses authentication, a paywall, a rate limit or a bot protection.
Subscriber-only translation and AI features are not touched.

---

## 2. What the website does

Searching a single word loads:

```
GET https://fastdic.com/word/<url-encoded query>
```

The site's own citation block on the page confirms this route, so it is not inferred:

> …from https://fastdic.com/word/contemplate

Observations:

- The response is `text/html; charset=utf-8`, roughly 380–480 KB.
- Loading a word page issues **no XHR or fetch calls at all**. The complete dictionary result is in
  the initial HTML, which is what makes a single plain GET sufficient.
- Only one script bundle is referenced, and it contains no lookup logic.

### Not-found behaviour

An unknown word redirects and answers with a distinct status:

```
GET https://fastdic.com/word/xyzabcqqq
  → 301 → https://fastdic.com/spellcheck?w=xyzabcqqq
  → 410 Gone
```

This matters: it gives an unambiguous not-found signal. The provider treats `410`, or a final URL
under `/spellcheck`, as "no entry", and everything else as a real transport or server error. A
network failure is therefore never reported to the user as "word not found".

### robots.txt

`https://fastdic.com/robots.txt` disallows a number of paths. **`/word/` is not among them.**
The disallowed list covers `/history`, `/translate?…`, `/my-words/…`, `/pricing?…`, `/land`,
`/login-register?…`, `/api/v1/adverts/` and `/go/`. The app requests only `/word/` pages plus
audio files on the CDN, and never crawls or follows links.

---

## 3. The official Chrome extension

The extension was not installed or instrumented. It was unnecessary: the public website already
returns the full free dictionary result in one server-rendered response, which is the least
invasive source available. Inspecting a signed-in extension's traffic would have risked capturing
user-scoped tokens for no additional capability.

---

## 4. Page structure used by the parser

Two layers are parsed. The markup layer gives the full shape; the structured-data layer is the
stable fallback.

### Layer 1 — rendered result blocks

```html
<div class="result">
  <div class="meaning">
    <div class="pos">
      <span class="p" data-tooltip="اسم"> noun </span>
      <span class="countable-uncountable"> countable </span>
      <span class="cefr"> B2 </span>
    </div>
    <p><span class="british-american">موسیقی</span> صفحه (گرامافون)</p>
    <div class="sentences js-sentences">
      <div class="result__sentences">
        <div class="sentence"><p>English sentence</p></div>
        <div class="sentence"><p>ترجمه‌ی فارسی</p></div>
      </div>
    </div>
  </div>
</div>
```

| Field | Selector | Note |
|---|---|---|
| Sense block | `div.result div.meaning` | One per sense. Note the class attribute is `" meaning"` with a leading space |
| Part of speech | `div.pos span.p` | e.g. `noun`, `verb - transitive` |
| CEFR band | `div.pos span.cefr` | `A1`–`C2`, not always present |
| Grammar notes | `div.pos span.countable-uncountable` | Zero or more |
| Persian gloss | direct child `p` of `.meaning` | Direct child only, which is what keeps advertisement and cross-promotion blocks out |
| Domain label | `p > span.british-american` | e.g. موسیقی, ورزش. Lifted out of the gloss |
| Examples | `.sentences .result__sentences` | Paired `div.sentence > p`: English first, Persian second |
| Inflected forms | `div.results__extra div.results__extra-item` | `p` is the label, `strong` the value |
| Synonyms | `.results__english-synonyms_antonyms .synonyms_antonyms--synonyms .synonyms a` | |

Senses are grouped by **runs of consecutive identical parts of speech**. Grouping every occurrence
globally would reorder senses that Fastdic deliberately kept apart; `record`, for example,
interleaves verb and noun senses.

### Layer 2 — schema.org structured data

Each page embeds one `application/ld+json` block:

```json
{
  "@type": "DefinedTermSet",
  "name": "contemplate",
  "isAccessibleForFree": true,
  "hasDefinedTerm": [
    { "@type": "DefinedTerm", "description": "تعمق کردن، ژرف‌اندیشی کردن، …" }
  ],
  "audio": [
    { "@type": "AudioObject",
      "contentUrl": "https://cdn.fastdic.com/c-en-audios/uk/mp3/UKCONTA010.mp3",
      "description": "audio pronunciation of contemplate in British English" }
  ]
}
```

This is markup published for machine consumers, so it is the most stable signal on the page. It is
flatter than the rendered blocks, carrying no part-of-speech grouping, but it is used to fill in
audio URLs and, when the markup layer returns nothing, to produce a usable result anyway.

---

## 5. Pronunciation audio

Phonetics live in the results header:

```html
<span data-url="https://cdn.fastdic.com/" data-src="EUS70983" data-type="us" class="audio js-audio">
  ˈkɑːnt̬əmpleɪt
</span>
```

The element text is the IPA. The audio URL is composed as:

```
{data-url}c-en-audios/{data-type}/mp3/{data-src}.mp3
```

Verified: `https://cdn.fastdic.com/c-en-audios/us/mp3/EUS70983.mp3` → `200`, `audio/mpeg`.
The CDN path is case-insensitive. No Referer, cookie or token is required.

Spans carrying `data-sentence="true"` belong to example sentences and use a different path layout;
they are skipped, since only word pronunciation is in scope.

Every audio URL is validated twice, in the parser and again before playback: HTTPS only, and the
host must be `fastdic.com` or a subdomain. A changed page therefore cannot point playback at
another server.

---

## 6. Request behaviour

| Setting | Value |
|---|---|
| Connect timeout | 3 s |
| Total request timeout | 8 s, covering the whole page and not only its headers |
| Largest page accepted | 4 MB |
| Retries | Timeouts, network errors and 5xx only. Up to two more attempts, 400 ms then 1200 ms |
| Never retried | 400, 401, 403, 404, 410, 429 |
| On 429 | `Retry-After` is read, a friendly message is shown, cached data is used |
| Minimum interval between requests | 500 ms, so at most two lookups per second |
| Typing debounce | 320 ms, with stale requests superseded |
| Identical concurrent lookups | Share one request |
| Cache | Memory, then SQLite, 14-day TTL |
| Compression | gzip, deflate, brotli |
| TLS | Default validation. Never relaxed |

The User-Agent identifies the app honestly rather than impersonating a browser:

```
FastPopup/<version> (independent dictionary utility)
```

---

## 7. Detecting a format change

An HTTP 200 that yields neither a meaning block nor a JSON-LD term raises
`ProviderErrorKind.FormatChanged`, and the overlay says so and offers Fastdic in the browser.

This is deliberate. Silently showing an empty result would be indistinguishable from "no entry",
which would be a wrong answer rather than a visible failure.

Fixtures under `fixtures/fastdic/` are small hand-written pages that copy the layout and none of the
content, so the normal tests run offline. `LiveSiteTests` makes one real lookup when
`FASTPOPUP_LIVE=1` is set; run it before a release to find out whether Fastdic has changed.

---

## 8. Terms

No machine-readable licence or terms page restricting automated access to `/word/` was located
during this research. The choices above are made to be conservative regardless: one request per
user action, aggressive caching, self-imposed rate limiting, no crawling, no authentication, and
no circumvention of anything.

If Fastdic later publishes terms that disallow this use, the provider architecture already
supports the graceful path: drop to Tier 4, where the overlay still opens, still captures the
word, and offers to open it on Fastdic in the browser.

---

## 9. Attribution

The app labels results `Source: Fastdic`, ships none of Fastdic's branding, and states in its
About section:

> FastPopup is an independent utility and is not affiliated with Fastdic.
