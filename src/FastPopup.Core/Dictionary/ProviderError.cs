namespace FastPopup.Core.Dictionary;

public enum ProviderErrorKind
{
    /// <summary>The provider answered correctly and has no entry for this query. Not an error condition.</summary>
    NotFound,
    Network,
    Timeout,
    RateLimited,
    /// <summary>HTTP 200 but the document no longer contains the fields we rely on.</summary>
    FormatChanged,
    Server,
    InvalidQuery,
    Unknown,
}

/// <summary>
/// Thrown by providers. Carries a kind so the UI can pick a message without string matching,
/// and keeps technical detail in <see cref="Exception.Message"/> for the log only.
/// </summary>
public sealed class ProviderException : Exception
{
    public ProviderException(ProviderErrorKind kind, string message, Exception? inner = null)
        : base(message, inner) => Kind = kind;

    public ProviderErrorKind Kind { get; }

    public TimeSpan? RetryAfter { get; init; }

    /// <summary>Short, non-technical text suitable for the overlay.</summary>
    public string UserMessage => Kind switch
    {
        ProviderErrorKind.NotFound => "No dictionary entry found.",
        ProviderErrorKind.Network => "No internet connection.",
        ProviderErrorKind.Timeout => "The lookup timed out.",
        ProviderErrorKind.RateLimited => "Too many requests. Try again shortly.",
        ProviderErrorKind.FormatChanged => "Fastdic changed its page format.",
        ProviderErrorKind.Server => "Fastdic is temporarily unavailable.",
        ProviderErrorKind.InvalidQuery => "That query cannot be looked up.",
        _ => "Lookup failed.",
    };
}
