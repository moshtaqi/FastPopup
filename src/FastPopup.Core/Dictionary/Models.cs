namespace FastPopup.Core.Dictionary;

/// <summary>A single example sentence and, when the provider supplies one, its Persian translation.</summary>
public sealed record Example(string SourceText, string? TranslationFa);

/// <summary>
/// One dictionary sense: a single Persian gloss line plus the metadata that qualifies it.
/// Fastdic emits one of these per <c>div.meaning</c>.
/// </summary>
public sealed record Sense
{
    public required string MeaningFa { get; init; }

    /// <summary>CEFR band such as <c>A2</c> or <c>C1</c>, when the provider grades the sense.</summary>
    public string? CefrLevel { get; init; }

    /// <summary>Domain label such as music or sport, shown as a small chip.</summary>
    public string? Category { get; init; }

    /// <summary>Grammar notes such as countable / uncountable.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public IReadOnlyList<Example> Examples { get; init; } = [];
}

/// <summary>All senses that share one part of speech. Never merge groups the provider kept apart.</summary>
public sealed record MeaningGroup
{
    public string? PartOfSpeech { get; init; }
    public IReadOnlyList<Sense> Senses { get; init; } = [];
}

public sealed record Phonetic
{
    /// <summary>Normalised to <c>US</c> or <c>UK</c> where the provider distinguishes them.</summary>
    public string? Region { get; init; }

    public string? Ipa { get; init; }
    public string? AudioUrl { get; init; }
}

/// <summary>Inflected forms, e.g. past simple or present participle.</summary>
public sealed record WordForm(string Label, string Value);

/// <summary>
/// Provider-neutral lookup result. The UI binds to this and never to provider markup,
/// so a second dictionary source can be added without touching the views.
/// </summary>
public sealed record DictionaryEntry
{
    public required string Query { get; init; }
    public string? CanonicalWord { get; init; }
    public IReadOnlyList<Phonetic> Phonetics { get; init; } = [];
    public IReadOnlyList<MeaningGroup> Groups { get; init; } = [];
    public IReadOnlyList<string> Synonyms { get; init; } = [];
    public IReadOnlyList<WordForm> Forms { get; init; } = [];
    public required string Provider { get; init; }
    public string? SourceUrl { get; init; }
    public DateTimeOffset FetchedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>True when this came from cache after a failed or skipped network call.</summary>
    public bool IsCached { get; init; }

    public bool HasMeanings => Groups.Any(g => g.Senses.Count > 0);

    /// <summary>Flattened Persian glosses in display order, used by the copy action.</summary>
    public IEnumerable<string> AllMeanings =>
        Groups.SelectMany(g => g.Senses).Select(s => s.MeaningFa);
}
