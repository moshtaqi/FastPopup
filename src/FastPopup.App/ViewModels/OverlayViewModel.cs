using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using FastPopup.Core.Dictionary;
using FastPopup.Core.Settings;

namespace FastPopup.App.ViewModels;

public enum OverlayState
{
    /// <summary>Nothing searched yet: the search box is focused and waiting.</summary>
    Idle,
    Capturing,
    Loading,
    Result,
    NotFound,
    Error,
}

public sealed record PhoneticView(string Region, string? Ipa, string? AudioUrl)
{
    public bool CanPlay => !string.IsNullOrEmpty(AudioUrl);
    public string Label => Region;
    public string AccessibleName => $"Play {Region} pronunciation";
}

public sealed record ExampleView(string Source, string? TranslationFa)
{
    public bool HasTranslation => !string.IsNullOrWhiteSpace(TranslationFa);
}

public sealed record SenseView(
    int Number,
    string MeaningFa,
    string? Cefr,
    string? Category,
    string? Notes,
    IReadOnlyList<ExampleView> Examples)
{
    public bool HasCefr => !string.IsNullOrWhiteSpace(Cefr);
    public bool HasCategory => !string.IsNullOrWhiteSpace(Category);
    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);
    public bool HasExamples => Examples.Count > 0;

    /// <summary>True when the sense has any qualifier worth a row of its own above the gloss.</summary>
    public bool HasMeta => HasCefr || HasCategory || HasNotes;

    /// <summary>
    /// The ordinal as rendered inline, ahead of the Persian text. No trailing full stop: inside a
    /// right-to-left paragraph the bidi algorithm would place it to the left of the digit.
    /// </summary>
    public string Ordinal => Number.ToString();
}

public sealed record GroupView(string? PartOfSpeech, IReadOnlyList<SenseView> Senses)
{
    public bool HasPartOfSpeech => !string.IsNullOrWhiteSpace(PartOfSpeech);
}

/// <summary>
/// Drives the overlay. Owns the query lifecycle: debouncing what the user types, superseding
/// in-flight lookups, and translating a <see cref="LookupResult"/> into display shapes so the view
/// never touches provider models directly.
/// </summary>
public sealed class OverlayViewModel : ObservableObject
{
    /// <summary>Typing pause before a lookup fires. Enter bypasses it.</summary>
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(320);

    private readonly DictionaryService _dictionary;
    private readonly Func<AppSettings> _settings;
    private readonly DispatcherTimer _debounce;

    private CancellationTokenSource? _inFlight;

    /// <summary>
    /// Monotonic id for each lookup. A response is only applied if its id is still the newest,
    /// which is what stops a slow early query from overwriting a fast later one.
    /// </summary>
    private long _requestId;

    private string _query = string.Empty;
    private bool _suppressDebounce;

    private OverlayState _state = OverlayState.Idle;
    private string _headword = string.Empty;
    private string? _statusNote;
    private string _errorTitle = string.Empty;
    private string? _errorDetail;
    private bool _canRetry;
    private bool _isSaved;
    private bool _isBusy;

    public OverlayViewModel(DictionaryService dictionary, Func<AppSettings> settings)
    {
        _dictionary = dictionary;
        _settings = settings;

        _debounce = new DispatcherTimer { Interval = DebounceDelay };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            _ = SearchAsync();
        };

        SearchCommand = new RelayCommand(() => _ = SearchAsync(force: false));
        RetryCommand = new RelayCommand(() => _ = SearchAsync(force: true));
        CopyCommand = new RelayCommand(() => CopyRequested?.Invoke(this, BuildCopyText()), () => HasResult);
        SaveCommand = new RelayCommand(() => SaveRequested?.Invoke(this, EventArgs.Empty), () => HasResult);
        OpenExternallyCommand = new RelayCommand(() => OpenExternallyRequested?.Invoke(this, EventArgs.Empty));
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        LookUpCommand = new RelayCommand(parameter =>
        {
            if (parameter is not string word) return;
            SetQuerySilently(word);
            _ = SearchAsync();
        });
        PlayCommand = new RelayCommand(parameter =>
        {
            if (parameter is PhoneticView { CanPlay: true } phonetic)
                PlayRequested?.Invoke(this, phonetic);
        });
    }

    // ------------------------------------------------------------------- events

    public event EventHandler<string>? CopyRequested;
    public event EventHandler? SaveRequested;
    public event EventHandler? OpenExternallyRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler<PhoneticView>? PlayRequested;

    /// <summary>Raised once a lookup is on screen. True when it came from stepping through history.</summary>
    public event EventHandler<bool>? ResultShown;

    /// <summary>Raised after content changes so the window can resize and stay on screen.</summary>
    public event EventHandler? ContentChanged;

    // --------------------------------------------------------------- observables

    public ObservableCollection<GroupView> Groups { get; } = [];
    public ObservableCollection<PhoneticView> Phonetics { get; } = [];
    public ObservableCollection<string> Synonyms { get; } = [];
    public ObservableCollection<string> Forms { get; } = [];

    public string Query
    {
        get => _query;
        set
        {
            if (!Set(ref _query, value)) return;

            Raise(nameof(HasQuery));
            Raise(nameof(ShowHeadword));

            if (_suppressDebounce) return;

            _debounce.Stop();
            if (!string.IsNullOrWhiteSpace(value)) _debounce.Start();
        }
    }

    public bool HasQuery => !string.IsNullOrWhiteSpace(Query);

    public OverlayState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;

            Raise(nameof(IsLoading));
            Raise(nameof(HasResult));
            Raise(nameof(ShowHeadword));
            Raise(nameof(ShowEmptyState));
            Raise(nameof(ShowError));
            Raise(nameof(ShowNotFound));
            CommandStateChanged();
        }
    }

    public bool IsLoading => State is OverlayState.Loading or OverlayState.Capturing;
    /// <summary>
    /// The last result stays on screen, dimmed, while the next word loads. Clearing it would make
    /// the popup shrink and grow again for every word typed.
    /// </summary>
    public bool HasResult => State == OverlayState.Result || (State == OverlayState.Loading && CurrentEntry is not null);

    /// <summary>Shown only when the dictionary files the word under another form, such as records under record.</summary>
    public bool ShowHeadword => HasResult && !string.Equals(Headword, Query?.Trim(), StringComparison.OrdinalIgnoreCase);
    public bool ShowEmptyState => State == OverlayState.Idle;
    public bool ShowError => State == OverlayState.Error;
    public bool ShowNotFound => State == OverlayState.NotFound;

    public string Headword
    {
        get => _headword;
        private set
        {
            if (Set(ref _headword, value)) Raise(nameof(ShowHeadword));
        }
    }

    /// <summary>Small note under the header, for example when a cached copy is being shown.</summary>
    public string? StatusNote
    {
        get => _statusNote;
        private set
        {
            if (Set(ref _statusNote, value)) Raise(nameof(HasStatusNote));
        }
    }

    public bool HasStatusNote => !string.IsNullOrWhiteSpace(StatusNote);

    public string ErrorTitle
    {
        get => _errorTitle;
        private set => Set(ref _errorTitle, value);
    }

    public string? ErrorDetail
    {
        get => _errorDetail;
        private set
        {
            if (Set(ref _errorDetail, value)) Raise(nameof(HasErrorDetail));
        }
    }

    public bool HasErrorDetail => !string.IsNullOrWhiteSpace(ErrorDetail);

    public bool CanRetry
    {
        get => _canRetry;
        private set => Set(ref _canRetry, value);
    }

    public bool IsSaved
    {
        get => _isSaved;
        set => Set(ref _isSaved, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => Set(ref _isBusy, value);
    }

    public bool ShowPhonetics => _settings().ShowPhonetics && Phonetics.Count > 0;
    public bool ShowSynonyms => _settings().ShowSynonyms && Synonyms.Count > 0;
    public bool ShowForms => Forms.Count > 0;

    // ------------------------------------------------------------------ commands

    public ICommand SearchCommand { get; }
    public ICommand RetryCommand { get; }
    public ICommand CopyCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand OpenExternallyCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand PlayCommand { get; }

    /// <summary>Searches the word given as the parameter, used by the synonyms.</summary>
    public ICommand LookUpCommand { get; }

    // ------------------------------------------------------------------- actions

    /// <summary>Puts text into the box without starting the debounce timer.</summary>
    public void SetQuerySilently(string text)
    {
        _suppressDebounce = true;
        _debounce.Stop();
        Query = text;
        _suppressDebounce = false;
    }

    /// <summary>Resets to the empty state, used when the overlay opens with no selection.</summary>
    public void ResetToIdle(string? query = null)
    {
        CancelInFlight();
        SetQuerySilently(query ?? string.Empty);
        ClearResult();
        State = OverlayState.Idle;
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    public void EnterCapturingState()
    {
        CancelInFlight();
        ClearResult();
        State = OverlayState.Capturing;
        IsBusy = true;
    }

    public async Task SearchAsync(bool force = false, bool fromHistory = false)
    {
        _debounce.Stop();

        var query = Query?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            ResetToIdle();
            return;
        }

        CancelInFlight();

        var cancellation = new CancellationTokenSource();
        _inFlight = cancellation;
        var id = Interlocked.Increment(ref _requestId);

        State = OverlayState.Loading;
        IsBusy = true;
        StatusNote = null;
        ContentChanged?.Invoke(this, EventArgs.Empty);

        LookupResult result;

        try
        {
            result = await _dictionary.LookupAsync(query, force, cancellation.Token, record: !fromHistory).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return; // Superseded. The newer request owns the UI now.
        }
        catch (Exception ex)
        {
            if (Interlocked.Read(ref _requestId) != id) return;
            ShowFailure("Lookup failed.", ex.Message, canRetry: true);
            return;
        }
        finally
        {
            if (Interlocked.Read(ref _requestId) == id) IsBusy = false;
        }

        // A slower earlier response must never replace a newer one.
        if (Interlocked.Read(ref _requestId) != id) return;

        Apply(result);
        ResultShown?.Invoke(this, fromHistory);
    }

    private void Apply(LookupResult result)
    {
        switch (result.Outcome)
        {
            case LookupOutcome.Success:
            case LookupOutcome.StaleFromCache:
                Populate(result.Entry!);
                State = OverlayState.Result;
                StatusNote = result.Outcome == LookupOutcome.StaleFromCache
                    ? "Cached result. Fastdic could not be reached."
                    : result.FromCache ? "Cached result" : null;
                break;

            case LookupOutcome.NotFound:
                ClearResult();
                Headword = result.Query;
                State = OverlayState.NotFound;
                ErrorTitle = $"No dictionary entry found for “{result.Query}”.";
                ErrorDetail = null;
                CanRetry = false;
                break;

            default:
                ClearResult();
                Headword = result.Query;
                ShowFailure(
                    result.Error?.UserMessage ?? "Lookup failed.",
                    result.Error?.Kind == ProviderErrorKind.FormatChanged
                        ? "Open Fastdic in your browser, or update FastPopup."
                        : null,
                    canRetry: result.Error?.Kind != ProviderErrorKind.InvalidQuery);
                break;
        }

        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowFailure(string title, string? detail, bool canRetry)
    {
        ErrorTitle = title;
        ErrorDetail = detail;
        CanRetry = canRetry;
        State = OverlayState.Error;
        IsBusy = false;
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Populate(DictionaryEntry entry)
    {
        var settings = _settings();

        Headword = entry.CanonicalWord ?? entry.Query;
        CurrentEntry = entry;

        Groups.Clear();
        var number = 0;

        foreach (var group in entry.Groups)
        {
            var senses = new List<SenseView>(group.Senses.Count);

            foreach (var sense in group.Senses)
            {
                senses.Add(new SenseView(
                    ++number,
                    sense.MeaningFa,
                    sense.CefrLevel,
                    sense.Category,
                    sense.Notes.Count > 0 ? string.Join(" · ", sense.Notes) : null,
                    settings.ShowExamples
                        ? [.. sense.Examples.Select(e => new ExampleView(e.SourceText, e.TranslationFa))]
                        : []));
            }

            Groups.Add(new GroupView(settings.ShowPartsOfSpeech ? group.PartOfSpeech : null, senses));
        }

        Phonetics.Clear();
        foreach (var phonetic in entry.Phonetics)
        {
            if (phonetic.Ipa is null && phonetic.AudioUrl is null) continue;
            Phonetics.Add(new PhoneticView(phonetic.Region ?? "", phonetic.Ipa, phonetic.AudioUrl));
        }

        Synonyms.Clear();
        foreach (var synonym in entry.Synonyms.Take(12)) Synonyms.Add(synonym);

        Forms.Clear();
        foreach (var form in entry.Forms.Take(6)) Forms.Add($"{form.Label}: {form.Value}");

        Raise(nameof(ShowPhonetics));
        Raise(nameof(ShowSynonyms));
        Raise(nameof(ShowForms));
    }

    public DictionaryEntry? CurrentEntry { get; private set; }

    private void ClearResult()
    {
        CurrentEntry = null;
        Groups.Clear();
        Phonetics.Clear();
        Synonyms.Clear();
        Forms.Clear();
        Headword = string.Empty;
        StatusNote = null;
        ErrorDetail = null;
        IsSaved = false;

        Raise(nameof(ShowPhonetics));
        Raise(nameof(ShowSynonyms));
        Raise(nameof(ShowForms));
    }

    private void CancelInFlight()
    {
        _debounce.Stop();
        var previous = Interlocked.Exchange(ref _inFlight, null);
        previous?.Cancel();
        previous?.Dispose();
    }

    /// <summary>
    /// The Persian glosses on their own, one per line, with no interface labels mixed in.
    /// </summary>
    public string BuildCopyText()
    {
        if (CurrentEntry is null) return string.Empty;

        var lines = CurrentEntry.AllMeanings.ToList();
        return lines.Count == 0 ? string.Empty : string.Join(Environment.NewLine, lines);
    }

    private void CommandStateChanged()
    {
        (CopyCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (SaveCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }
}
