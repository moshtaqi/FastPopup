namespace FastPopup.Core.Storage;

/// <summary>
/// Walks back and forth through recent lookups, newest first, the way Alt+Up and Alt+Down do.
/// </summary>
public sealed class HistoryTrail
{
    private List<string> _words = [];
    private int _index = -1;

    /// <summary>Starts again from the newest word. Repeats of a word are visited once.</summary>
    public void Reset(IEnumerable<string> newestFirst)
    {
        _words = [.. newestFirst.Distinct(StringComparer.OrdinalIgnoreCase)];
        _index = -1;
    }

    /// <summary>One lookup further back, or null when there is nothing older.</summary>
    public string? Older(string? current)
    {
        // The word on screen is usually the newest entry, so going back must skip past it.
        if (_index < 0 && _words.Count > 0 && string.Equals(_words[0], current?.Trim(), StringComparison.OrdinalIgnoreCase))
            _index = 0;

        return MoveTo(_index + 1);
    }

    /// <summary>One lookup closer to now, or null when already at the newest.</summary>
    public string? Newer() => MoveTo(_index - 1);

    private string? MoveTo(int index)
    {
        if (index < 0 || index >= _words.Count) return null;

        _index = index;
        return _words[index];
    }
}
