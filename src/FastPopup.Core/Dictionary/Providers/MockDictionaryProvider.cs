namespace FastPopup.Core.Dictionary.Providers;

/// <summary>
/// Fixed responses for developing the overlay and for tests. The app only registers this provider
/// in Debug builds, so a release can never serve invented definitions.
/// </summary>
public sealed class MockDictionaryProvider : IDictionaryProvider
{
    public const string ProviderName = "mock";

    private readonly TimeSpan _delay;

    public MockDictionaryProvider(TimeSpan? delay = null) => _delay = delay ?? TimeSpan.FromMilliseconds(180);

    public string Name => ProviderName;

    public Uri BuildPublicUrl(string query) => new($"https://fastdic.com/word/{Uri.EscapeDataString(query)}");

    public async Task<DictionaryEntry> LookupAsync(string query, CancellationToken ct = default)
    {
        await Task.Delay(_delay, ct).ConfigureAwait(false);

        if (query.Equals("notfound", StringComparison.OrdinalIgnoreCase))
            throw new ProviderException(ProviderErrorKind.NotFound, "Mock not-found.");

        if (query.Equals("boom", StringComparison.OrdinalIgnoreCase))
            throw new ProviderException(ProviderErrorKind.Server, "Mock server failure.");

        return query.Equals("record", StringComparison.OrdinalIgnoreCase)
            ? MultiPartOfSpeech(query)
            : Simple(query);
    }

    private DictionaryEntry Simple(string query) => new()
    {
        Query = query,
        CanonicalWord = query,
        Provider = ProviderName,
        SourceUrl = BuildPublicUrl(query).ToString(),
        Phonetics =
        [
            new Phonetic { Region = "US", Ipa = "ˈkɑːntəmpleɪt", AudioUrl = "https://cdn.fastdic.com/sample-us.mp3" },
            new Phonetic { Region = "UK", Ipa = "ˈkɒntəmpleɪt", AudioUrl = "https://cdn.fastdic.com/sample-uk.mp3" },
        ],
        Forms = [new WordForm("گذشته‌ی ساده", query + "d")],
        Synonyms = ["consider", "ponder", "reflect upon", "deliberate"],
        Groups =
        [
            new MeaningGroup
            {
                PartOfSpeech = "verb - intransitive",
                Senses =
                [
                    new Sense
                    {
                        MeaningFa = "تأمل کردن، به فکر فرو رفتن",
                        CefrLevel = "C1",
                        Examples = [new Example("We sat by the lake and contemplated in silence.", "کنار دریاچه نشستیم و در سکوت به فکر فرو رفتیم.")],
                    },
                    new Sense { MeaningFa = "موضوعی را سبک‌سنگین کردن، درباره‌ی چیزی اندیشیدن" },
                ],
            },
            new MeaningGroup
            {
                PartOfSpeech = "verb - transitive",
                Senses =
                [
                    new Sense
                    {
                        MeaningFa = "به انجام کاری فکر کردن",
                        Notes = ["transitive"],
                        Examples = [new Example("My sister contemplates a move every spring.", "خواهرم هر بهار به اسباب‌کشی فکر می‌کند.")],
                    },
                ],
            },
        ],
    };

    private DictionaryEntry MultiPartOfSpeech(string query) => new()
    {
        Query = query,
        CanonicalWord = query,
        Provider = ProviderName,
        SourceUrl = BuildPublicUrl(query).ToString(),
        Phonetics = [new Phonetic { Region = "US", Ipa = "ˈrekərd" }, new Phonetic { Region = "UK", Ipa = "rɪˈkɔːd" }],
        Groups =
        [
            new MeaningGroup
            {
                PartOfSpeech = "noun",
                Senses =
                [
                    new Sense { MeaningFa = "گزارش، شرح، ثبت", CefrLevel = "B2", Notes = ["countable", "uncountable"] },
                    new Sense { MeaningFa = "صفحه (گرامافون)", CefrLevel = "B1", Category = "موسیقی" },
                    new Sense { MeaningFa = "رکورد", CefrLevel = "B1", Category = "ورزش" },
                ],
            },
            new MeaningGroup
            {
                PartOfSpeech = "verb - transitive",
                Senses =
                [
                    new Sense { MeaningFa = "ضبط کردن (صدا یا فیلم)", CefrLevel = "A2" },
                    new Sense { MeaningFa = "ثبت کردن (اطلاعات و غیره)", CefrLevel = "B2" },
                ],
            },
            new MeaningGroup
            {
                PartOfSpeech = "adjective",
                Senses = [new Sense { MeaningFa = "بی‌سابقه، رکوردشکن" }],
            },
        ],
    };
}
