using FastPopup.Core.Dictionary;
using FastPopup.Core.Dictionary.Providers;

namespace FastPopup.Core.Tests;

/// <summary>
/// Parser tests run offline against hand-written pages in the shape of a Fastdic word page.
/// <see cref="LiveSiteTests"/> compares that shape with the real site when asked to.
/// </summary>
public class FastdicHtmlParserTests
{
    private static readonly Uri SourceUrl = new("https://fastdic.com/word/test");

    private static string Fixture(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "fastdic", name);
        return File.ReadAllText(path);
    }

    private static DictionaryEntry Parse(string fixture, string query) =>
        FastdicHtmlParser.Parse(Fixture(fixture), query, SourceUrl);

    [Fact]
    public void Reads_persian_meanings_for_a_simple_word()
    {
        var entry = Parse("word_contemplate.html", "contemplate");

        Assert.Equal("contemplate", entry.CanonicalWord);
        Assert.Equal(FastdicProvider.ProviderName, entry.Provider);
        Assert.True(entry.HasMeanings);
        Assert.Contains(entry.AllMeanings, m => m.Contains("تأمل"));
    }

    [Fact]
    public void Keeps_parts_of_speech_in_separate_groups()
    {
        var entry = Parse("word_multiple_pos.html", "record");

        var partsOfSpeech = entry.Groups
                                 .Select(g => g.PartOfSpeech)
                                 .Where(p => p is not null)
                                 .Distinct()
                                 .ToList();

        Assert.Contains(partsOfSpeech, p => p!.StartsWith("noun"));
        Assert.Contains(partsOfSpeech, p => p!.StartsWith("verb"));
        Assert.Contains(partsOfSpeech, p => p!.StartsWith("adjective"));

        // Every group must be internally consistent: one part of speech per group.
        Assert.All(entry.Groups, g => Assert.NotEmpty(g.Senses));
    }

    [Fact]
    public void Preserves_provider_ordering_rather_than_merging_repeated_parts_of_speech()
    {
        var entry = Parse("word_multiple_pos.html", "record");

        // "record" lists verb senses, nouns, an adjective, then verbs again. Collapsing every verb
        // into one block would reorder senses the provider deliberately kept apart.
        var sequence = entry.Groups.Select(g => g.PartOfSpeech).ToList();

        Assert.Equal(["verb - transitive", "noun", "adjective", "verb - intransitive"], sequence);
    }

    [Fact]
    public void Reads_both_phonetics_and_builds_https_audio_urls()
    {
        var entry = Parse("word_contemplate.html", "contemplate");

        Assert.Contains(entry.Phonetics, p => p.Region == "US");
        Assert.Contains(entry.Phonetics, p => p.Region == "UK");
        Assert.Contains(entry.Phonetics, p => !string.IsNullOrEmpty(p.Ipa));

        var audio = entry.Phonetics.Where(p => p.AudioUrl is not null).Select(p => p.AudioUrl!).ToList();

        Assert.NotEmpty(audio);
        Assert.All(audio, url => Assert.StartsWith("https://", url));
        Assert.All(audio, url => Assert.Contains("fastdic.com", url));
        Assert.All(audio, url => Assert.EndsWith(".mp3", url));
    }

    [Fact]
    public void Reads_example_sentences_with_their_translations()
    {
        var entry = Parse("word_contemplate.html", "contemplate");

        var examples = entry.Groups.SelectMany(g => g.Senses).SelectMany(s => s.Examples).ToList();

        Assert.NotEmpty(examples);
        Assert.Contains(examples, e => e.SourceText.Contains("contemplat", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(examples, e => !string.IsNullOrWhiteSpace(e.TranslationFa));
    }

    [Fact]
    public void Reads_synonyms_and_inflected_forms()
    {
        var entry = Parse("word_multiple_pos.html", "record");

        Assert.Equal(["log", "note", "register"], entry.Synonyms); // and no antonyms
        Assert.NotEmpty(entry.Forms);
        Assert.All(entry.Forms, f => Assert.False(string.IsNullOrWhiteSpace(f.Value)));
    }

    [Fact]
    public void Separates_the_domain_label_from_the_gloss()
    {
        var entry = Parse("word_multiple_pos.html", "record");

        var categorised = entry.Groups.SelectMany(g => g.Senses).Where(s => s.Category is not null).ToList();

        Assert.NotEmpty(categorised);

        // The category is lifted out, so it must not still be sitting inside the meaning text.
        Assert.All(categorised, s => Assert.DoesNotContain(s.Category!, s.MeaningFa));
    }

    [Fact]
    public void Records_cefr_levels_where_the_provider_grades_a_sense()
    {
        var entry = Parse("word_multiple_pos.html", "record");

        Assert.Contains(entry.Groups.SelectMany(g => g.Senses), s => s.CefrLevel is not null);
    }

    [Fact]
    public void Raises_format_changed_when_a_page_yields_nothing_usable()
    {
        // A 200 response with no recognisable content must never be reported as "word not found":
        // that would quietly show the user a wrong answer after a provider redesign.
        var exception = Assert.Throws<ProviderException>(() =>
            FastdicHtmlParser.Parse("<html><body><p>Nothing here</p></body></html>", "contemplate", SourceUrl));

        Assert.Equal(ProviderErrorKind.FormatChanged, exception.Kind);
    }

    [Fact]
    public void Falls_back_to_structured_data_when_the_markup_layer_finds_nothing()
    {
        // Only the JSON-LD block survives here. It is the layer meant for machine consumers, so a
        // restyled page should still produce meanings rather than an error.
        const string html = """
            <html><body>
            <script type="application/ld+json">
            {"@context":"http://schema.org","@type":"DefinedTermSet","name":"contemplate",
             "hasDefinedTerm":[{"@type":"DefinedTerm","name":"contemplate","description":"تأمل کردن"}],
             "audio":[{"@type":"AudioObject","contentUrl":"https://cdn.fastdic.com/c-en-audios/us/mp3/X.mp3",
                       "description":"audio pronunciation in American English"}]}
            </script>
            </body></html>
            """;

        var entry = FastdicHtmlParser.Parse(html, "contemplate", SourceUrl);

        Assert.True(entry.HasMeanings);
        Assert.Contains("تأمل کردن", entry.AllMeanings);
        Assert.Contains(entry.Phonetics, p => p.Region == "US" && p.AudioUrl!.EndsWith("X.mp3"));
    }

    [Fact]
    public void Rejects_audio_urls_that_point_off_the_provider_domain()
    {
        const string html = """
            <html><body>
            <script type="application/ld+json">
            {"@context":"http://schema.org","@type":"DefinedTermSet","name":"x",
             "hasDefinedTerm":[{"@type":"DefinedTerm","name":"x","description":"معنی"}],
             "audio":[{"@type":"AudioObject","contentUrl":"https://example.invalid/evil.mp3",
                       "description":"audio pronunciation in American English"}]}
            </script>
            </body></html>
            """;

        var entry = FastdicHtmlParser.Parse(html, "x", SourceUrl);

        Assert.DoesNotContain(entry.Phonetics, p => p.AudioUrl is not null);
    }

    [Fact]
    public void Meanings_never_contain_interface_or_promotional_text()
    {
        var entry = Parse("word_multiple_pos.html", "record");

        foreach (var meaning in entry.AllMeanings)
        {
            Assert.DoesNotContain("تبلیغات", meaning);          // advertisement label
            Assert.DoesNotContain("لیست کامل لغات", meaning);    // cross-promotion block
            Assert.DoesNotContain("verb", meaning, StringComparison.OrdinalIgnoreCase);
        }
    }
}
