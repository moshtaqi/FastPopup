using System.Globalization;
using System.Text;

namespace FastPopup.Core.Text;

/// <summary>The cleaned query: what we show the user and what we key the cache on.</summary>
public sealed record NormalizedQuery(string Display, string CacheKey)
{
    public bool IsEmpty => Display.Length == 0;
}

/// <summary>
/// Turns raw captured text into something safe to look up. Deliberately conservative:
/// it never strips punctuation that could belong to the word itself.
/// </summary>
public static class QueryNormalizer
{
    public const int MaxLength = 200;

    /// <summary>
    /// Invisible characters that carry no meaning in a lookup. U+200C (zero width non-joiner)
    /// is intentionally absent because it is a real letter-joining control in Persian.
    /// </summary>
    private static readonly char[] InvisibleJunk =
    [
        '\u200B', // zero width space
        '\u200E', // left-to-right mark
        '\u200F', // right-to-left mark
        '\u2060', // word joiner
        '\uFEFF', // byte order mark
        '\u00AD', // soft hyphen
    ];

    /// <summary>
    /// Punctuation safe to strip from the outside of a query. Apostrophe and hyphen are excluded
    /// so that "don't" and "well-known" survive untouched.
    /// </summary>
    private const string TrimmablePunctuation = ".,;:!?\"()[]{}<>«»…“”‘’*|/\\";

    public static NormalizedQuery Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new NormalizedQuery(string.Empty, string.Empty);

        var sb = new StringBuilder(raw.Length);
        var pendingSpace = false;

        foreach (var ch in raw)
        {
            if (Array.IndexOf(InvisibleJunk, ch) >= 0)
                continue;

            // Newlines and tabs become a single space: a lookup is always one line.
            if (ch is '\r' or '\n' or '\t' || char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0) pendingSpace = true;
                continue;
            }

            // Drop other control characters outright.
            if (char.IsControl(ch))
                continue;

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(ch);
        }

        var text = sb.ToString();
        text = TrimOuterPunctuation(text);

        if (text.Length > MaxLength)
        {
            text = text[..MaxLength];
            // Avoid cutting mid-word when a space is close to the cut.
            var lastSpace = text.LastIndexOf(' ');
            if (lastSpace > MaxLength - 30) text = text[..lastSpace];
            text = TrimOuterPunctuation(text);
        }

        return text.Length == 0
            ? new NormalizedQuery(string.Empty, string.Empty)
            : new NormalizedQuery(text, text.ToLower(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Strips bracketing and trailing punctuation, but gives up rather than returning nothing.
    /// </summary>
    private static string TrimOuterPunctuation(string text)
    {
        var trimmed = text.Trim().Trim(TrimmablePunctuation.ToCharArray()).Trim();
        return trimmed.Length == 0 ? text.Trim() : trimmed;
    }

    /// <summary>True when the query is a single token, which is what dictionaries answer best.</summary>
    public static bool IsSingleWord(string display) => !display.Contains(' ');
}
