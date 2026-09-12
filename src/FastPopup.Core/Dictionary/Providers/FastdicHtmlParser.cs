using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace FastPopup.Core.Dictionary.Providers;

/// <summary>
/// Turns a public Fastdic word page into a <see cref="DictionaryEntry"/>.
///
/// Two layers, deliberately. The markup layer reads the rendered result blocks and is the only
/// place that knows Fastdic class names; it yields the full shape including part-of-speech
/// grouping, CEFR bands and examples. The JSON-LD layer reads the schema.org
/// <c>DefinedTermSet</c> the page publishes for search engines; it is flatter but far more
/// stable, so it both validates the markup layer and stands in for it after a redesign.
/// </summary>
public static class FastdicHtmlParser
{
    private static readonly HtmlParser Parser = new();

    /// <summary>Only audio from this host is ever referenced, regardless of page content.</summary>
    private const string AudioHostSuffix = "fastdic.com";

    public static DictionaryEntry Parse(string html, string query, Uri sourceUrl)
    {
        var doc = Parser.ParseDocument(html);
        var ld = ReadJsonLd(doc);

        var groups = ReadGroups(doc);

        // Markup layer came back empty. Fall back to the structured data before declaring failure.
        if (groups.Count == 0 && ld?.Meanings.Count > 0)
        {
            groups =
            [
                new MeaningGroup
                {
                    PartOfSpeech = null,
                    Senses = [.. ld.Meanings.Select(m => new Sense { MeaningFa = m })],
                }
            ];
        }

        if (groups.Count == 0)
        {
            // A 200 response that yields nothing usable means the page shape moved under us.
            // Surfacing this is required: showing an empty result would look like "no entry".
            throw new ProviderException(
                ProviderErrorKind.FormatChanged,
                $"Parsed a 200 response for '{query}' but found no meaning blocks or JSON-LD terms.");
        }

        return new DictionaryEntry
        {
            Query = query,
            CanonicalWord = ld?.Name ?? ReadHeadword(doc) ?? query,
            Phonetics = ReadPhonetics(doc, ld),
            Groups = groups,
            Synonyms = ReadSynonyms(doc),
            Forms = ReadForms(doc),
            Provider = FastdicProvider.ProviderName,
            SourceUrl = sourceUrl.ToString(),
            FetchedAt = DateTimeOffset.UtcNow,
        };
    }

    // ---------------------------------------------------------------- meanings

    /// <summary>
    /// Reads every sense in document order, then groups runs of consecutive senses that share a
    /// part of speech. Grouping only adjacent runs keeps Fastdic's own ordering intact; collapsing
    /// every "verb" on the page into one block would reorder senses the provider kept apart.
    /// </summary>
    private static List<MeaningGroup> ReadGroups(IHtmlDocument doc)
    {
        var groups = new List<MeaningGroup>();
        var current = new List<Sense>();
        string? currentPos = null;
        var started = false;

        foreach (var block in doc.QuerySelectorAll("div.result div.meaning, div.result > .meaning"))
        {
            var pos = Clean(block.QuerySelector("div.pos span.p")?.TextContent);
            var sense = ReadSense(block);
            if (sense is null) continue;

            if (started && !string.Equals(pos, currentPos, StringComparison.OrdinalIgnoreCase))
            {
                groups.Add(new MeaningGroup { PartOfSpeech = currentPos, Senses = current });
                current = [];
            }

            currentPos = pos;
            started = true;
            current.Add(sense);
        }

        if (current.Count > 0)
            groups.Add(new MeaningGroup { PartOfSpeech = currentPos, Senses = current });

        return groups;
    }

    private static Sense? ReadSense(IElement block)
    {
        // The gloss is the meaning block's own direct <p>. Taking only a direct child keeps
        // promotional banners and example sentences, which live deeper, out of the result.
        var glossNode = block.Children.FirstOrDefault(c => c.TagName == "P");
        if (glossNode is null) return null;

        // A domain label such as music or sport sits in its own span ahead of the gloss.
        var categoryNode = glossNode.QuerySelector("span.british-american");
        var category = Clean(categoryNode?.TextContent);

        var gloss = glossNode.TextContent;
        if (category is not null)
            gloss = gloss.Replace(categoryNode!.TextContent, " ", StringComparison.Ordinal);

        gloss = Clean(gloss) ?? string.Empty;
        if (gloss.Length == 0) return null;

        var posBox = block.QuerySelector("div.pos");

        return new Sense
        {
            MeaningFa = gloss,
            CefrLevel = Clean(posBox?.QuerySelector("span.cefr")?.TextContent),
            Category = category,
            Notes = posBox is null
                ? []
                : [.. posBox.QuerySelectorAll("span.countable-uncountable")
                          .Select(n => Clean(n.TextContent))
                          .Where(n => n is not null)
                          .Select(n => n!)],
            Examples = ReadExamples(block),
        };
    }

    /// <summary>
    /// Each example is a pair of <c>div.sentence</c> siblings: the English sentence first, its
    /// Persian translation second. A trailing unpaired sentence keeps a null translation.
    /// </summary>
    private static List<Example> ReadExamples(IElement block)
    {
        var examples = new List<Example>();

        foreach (var pair in block.QuerySelectorAll("div.sentences div.result__sentences"))
        {
            var lines = pair.QuerySelectorAll("div.sentence > p")
                            .Select(p => Clean(p.TextContent))
                            .Where(t => t is not null)
                            .Select(t => t!)
                            .ToList();

            if (lines.Count == 0) continue;
            examples.Add(new Example(lines[0], lines.Count > 1 ? lines[1] : null));
        }

        return examples;
    }

    // -------------------------------------------------------------- phonetics

    /// <summary>
    /// Word pronunciations live in the results header as spans carrying the CDN id in
    /// <c>data-src</c> and the accent in <c>data-type</c>. Spans marked <c>data-sentence</c>
    /// belong to example sentences and are skipped.
    /// </summary>
    private static List<Phonetic> ReadPhonetics(IHtmlDocument doc, JsonLdEntry? ld)
    {
        var phonetics = new List<Phonetic>();

        foreach (var node in doc.QuerySelectorAll("div.results__header--audios .js-audio, div.results__header--audios .audio"))
        {
            if (node.HasAttribute("data-sentence")) continue;

            var type = node.GetAttribute("data-type");
            var src = node.GetAttribute("data-src");
            var baseUrl = node.GetAttribute("data-url");

            var ipa = Clean(node.TextContent);
            var audio = BuildAudioUrl(baseUrl, type, src);

            if (ipa is null && audio is null) continue;

            phonetics.Add(new Phonetic
            {
                Region = NormalizeRegion(type),
                Ipa = ipa,
                AudioUrl = audio,
            });
        }

        // Structured data carries explicit audio URLs. Use them to fill gaps, never to duplicate.
        if (ld is not null)
        {
            foreach (var (region, url) in ld.Audio)
            {
                if (phonetics.Any(p => string.Equals(p.AudioUrl, url, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (phonetics.Any(p => p.Region == region && p.AudioUrl is not null))
                    continue;

                var slot = phonetics.FindIndex(p => p.Region == region && p.AudioUrl is null);
                if (slot >= 0)
                    phonetics[slot] = phonetics[slot] with { AudioUrl = url };
                else
                    phonetics.Add(new Phonetic { Region = region, AudioUrl = url });
            }
        }

        return phonetics;
    }

    /// <summary>
    /// Composes the CDN path Fastdic uses for word audio. Returns null unless the resulting URL is
    /// HTTPS on a Fastdic host, so a changed page can never point playback at somewhere else.
    /// </summary>
    private static string? BuildAudioUrl(string? baseUrl, string? type, string? src)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(src)) return null;

        var accent = NormalizeRegion(type)?.ToLowerInvariant();
        if (accent is null) return null;

        // Sentence audio uses a different layout; only word ids are handled here.
        if (src.Contains('/') || src.Equals("english-sentence", StringComparison.OrdinalIgnoreCase))
            return null;

        if (!Uri.TryCreate($"{baseUrl.TrimEnd('/')}/c-en-audios/{accent}/mp3/{src}.mp3", UriKind.Absolute, out var uri))
            return null;

        var hostOk = uri.Host.Equals(AudioHostSuffix, StringComparison.OrdinalIgnoreCase)
                     || uri.Host.EndsWith("." + AudioHostSuffix, StringComparison.OrdinalIgnoreCase);

        return uri.Scheme == Uri.UriSchemeHttps && hostOk ? uri.ToString() : null;
    }

    private static string? NormalizeRegion(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "us" => "US",
        "uk" => "UK",
        _ => null,
    };

    // ------------------------------------------------------- extras and header

    private static string? ReadHeadword(IHtmlDocument doc) =>
        Clean(doc.QuerySelector("header.results__header h1")?.TextContent);

    private static List<string> ReadSynonyms(IHtmlDocument doc) =>
    [
        .. doc.QuerySelectorAll(".results__english-synonyms_antonyms .synonyms_antonyms--synonyms .synonyms a")
              .Select(a => Clean(a.TextContent))
              .Where(t => t is not null)
              .Select(t => t!)
              .Distinct(StringComparer.OrdinalIgnoreCase)
              .Take(24)
    ];

    private static List<WordForm> ReadForms(IHtmlDocument doc)
    {
        var forms = new List<WordForm>();

        foreach (var item in doc.QuerySelectorAll("div.results__extra div.results__extra-item"))
        {
            var label = Clean(item.QuerySelector("p")?.TextContent)?.TrimEnd(':', '：');
            var value = Clean(item.QuerySelector("strong")?.TextContent);
            if (label is null || value is null) continue;
            forms.Add(new WordForm(label, value));
        }

        return forms;
    }

    // ----------------------------------------------------------------- JSON-LD

    private sealed record JsonLdEntry(string? Name, List<string> Meanings, List<(string? Region, string Url)> Audio);

    /// <summary>
    /// Reads the schema.org <c>DefinedTermSet</c> the page embeds. This is published markup meant
    /// for machine consumers, which makes it the most stable signal on the page.
    /// </summary>
    private static JsonLdEntry? ReadJsonLd(IHtmlDocument doc)
    {
        foreach (var script in doc.QuerySelectorAll("script[type='application/ld+json']"))
        {
            JsonDocument json;
            try
            {
                json = JsonDocument.Parse(script.TextContent);
            }
            catch (JsonException)
            {
                continue;
            }

            using (json)
            {
                foreach (var node in Flatten(json.RootElement))
                {
                    if (!node.TryGetProperty("@type", out var type) ||
                        type.ValueKind != JsonValueKind.String ||
                        type.GetString() != "DefinedTermSet")
                        continue;

                    var name = node.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString()
                        : null;

                    var meanings = new List<string>();
                    if (node.TryGetProperty("hasDefinedTerm", out var terms) && terms.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var term in terms.EnumerateArray())
                        {
                            if (term.TryGetProperty("description", out var d) &&
                                d.ValueKind == JsonValueKind.String &&
                                Clean(d.GetString()) is { } gloss)
                                meanings.Add(gloss);
                        }
                    }

                    var audio = new List<(string?, string)>();
                    if (node.TryGetProperty("audio", out var audios) && audios.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in audios.EnumerateArray())
                        {
                            if (!item.TryGetProperty("contentUrl", out var u) || u.ValueKind != JsonValueKind.String)
                                continue;

                            var url = u.GetString()!;
                            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
                                parsed.Scheme != Uri.UriSchemeHttps ||
                                !(parsed.Host.Equals(AudioHostSuffix, StringComparison.OrdinalIgnoreCase) ||
                                  parsed.Host.EndsWith("." + AudioHostSuffix, StringComparison.OrdinalIgnoreCase)))
                                continue;

                            // The description names the accent; the path also carries /us/ or /uk/.
                            var description = item.TryGetProperty("description", out var dsc) ? dsc.GetString() ?? "" : "";
                            string? region = null;
                            if (description.Contains("American", StringComparison.OrdinalIgnoreCase) ||
                                parsed.AbsolutePath.Contains("/us/", StringComparison.OrdinalIgnoreCase))
                                region = "US";
                            else if (description.Contains("British", StringComparison.OrdinalIgnoreCase) ||
                                     parsed.AbsolutePath.Contains("/uk/", StringComparison.OrdinalIgnoreCase))
                                region = "UK";

                            audio.Add((region, url));
                        }
                    }

                    if (name is not null || meanings.Count > 0 || audio.Count > 0)
                        return new JsonLdEntry(name, meanings, audio);
                }
            }
        }

        return null;
    }

    /// <summary>Yields every object in a JSON-LD payload, which may be an object, an array or a @graph.</summary>
    private static IEnumerable<JsonElement> Flatten(JsonElement root)
    {
        switch (root.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in root.EnumerateArray())
                    foreach (var nested in Flatten(item))
                        yield return nested;
                break;

            case JsonValueKind.Object:
                yield return root;
                if (root.TryGetProperty("@graph", out var graph))
                    foreach (var nested in Flatten(graph))
                        yield return nested;
                break;
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Collapses whitespace and returns null for anything blank, so callers can use ??.</summary>
    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var joined = string.Join(' ', parts).Trim();
        return joined.Length == 0 ? null : joined;
    }
}
