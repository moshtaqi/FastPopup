using FastPopup.Core.Dictionary.Providers;
using FastPopup.Core.Http;

namespace FastPopup.Core.Tests;

/// <summary>
/// One real lookup, to find out whether Fastdic has changed its pages. Off by default so the test
/// suite stays offline. Set FASTPOPUP_LIVE=1 to run it, for example before a release.
/// </summary>
public class LiveSiteTests
{
    private sealed class LiveFactAttribute : FactAttribute
    {
        public LiveFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FASTPOPUP_LIVE") != "1")
                Skip = "Uses the network. Set FASTPOPUP_LIVE=1 to run it.";
        }
    }

    [LiveFact]
    public async Task The_real_site_still_has_the_shape_the_parser_expects()
    {
        using var http = FastPopupHttpClient.Create("0.0.0");
        var entry = await new FastdicProvider(http).LookupAsync("record");

        Assert.Contains(entry.Groups, g => g.PartOfSpeech?.StartsWith("noun") == true);
        Assert.Contains(entry.Groups, g => g.PartOfSpeech?.StartsWith("verb") == true);
        Assert.Contains(entry.Groups.SelectMany(g => g.Senses), s => s.Examples.Count > 0);
        Assert.Contains(entry.Phonetics, p => p.Region == "US" && p.AudioUrl is not null && p.Ipa is not null);
        Assert.NotEmpty(entry.Forms);
        Assert.NotEmpty(entry.Synonyms);
        Assert.DoesNotContain(entry.AllMeanings, m => m.Contains("تبلیغات"));
    }
}
