namespace FastPopup.Core.Dictionary;

/// <summary>
/// A dictionary source. Implementations own all transport and parsing for one provider and
/// return only <see cref="DictionaryEntry"/>, so nothing provider-specific escapes this boundary.
/// </summary>
public interface IDictionaryProvider
{
    string Name { get; }

    /// <summary>Throws <see cref="ProviderException"/> for every failure, including not-found.</summary>
    Task<DictionaryEntry> LookupAsync(string query, CancellationToken ct = default);

    /// <summary>The public page a user can open in their browser for this query.</summary>
    Uri BuildPublicUrl(string query);
}
