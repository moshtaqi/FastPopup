using FastPopup.Core.Text;

namespace FastPopup.Core.Tests;

public class QueryNormalizerTests
{
    [Theory]
    [InlineData("  contemplate  ", "contemplate")]
    [InlineData("inconclusive\r\n", "inconclusive")]
    [InlineData("well-known", "well-known")]
    [InlineData("don't", "don't")]
    [InlineData("ambiguous,", "ambiguous")]
    [InlineData("(ambiguous)", "ambiguous")]
    [InlineData("\"quoted\"", "quoted")]
    [InlineData("multiple   spaces", "multiple spaces")]
    [InlineData("line\nbreak", "line break")]
    [InlineData("tab\tseparated", "tab separated")]
    public void Normalises_expected_shapes(string input, string expected) =>
        Assert.Equal(expected, QueryNormalizer.Normalize(input).Display);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("\r\n\t")]
    public void Treats_blank_input_as_empty(string? input) =>
        Assert.True(QueryNormalizer.Normalize(input).IsEmpty);

    [Fact]
    public void Preserves_case_for_display_and_lowercases_the_cache_key()
    {
        var result = QueryNormalizer.Normalize("Contemplate");

        Assert.Equal("Contemplate", result.Display);
        Assert.Equal("contemplate", result.CacheKey);
    }

    [Fact]
    public void Keeps_the_zero_width_non_joiner_because_Persian_needs_it()
    {
        // U+200C separates the parts of می‌تواند. Stripping it would change the word.
        var result = QueryNormalizer.Normalize("می‌تواند");

        Assert.Contains('‌', result.Display);
    }

    [Theory]
    [InlineData('​')] // zero width space
    [InlineData('﻿')] // byte order mark
    [InlineData('­')] // soft hyphen
    [InlineData('‎')] // left-to-right mark
    public void Removes_invisible_characters_that_carry_no_meaning(char junk)
    {
        var result = QueryNormalizer.Normalize($"word{junk}");

        Assert.Equal("word", result.Display);
    }

    [Fact]
    public void Caps_length_without_cutting_mid_word()
    {
        var input = string.Join(' ', Enumerable.Repeat("alphabet", 60));

        var result = QueryNormalizer.Normalize(input);

        Assert.True(result.Display.Length <= QueryNormalizer.MaxLength);
        Assert.EndsWith("alphabet", result.Display);
    }

    [Fact]
    public void Gives_up_on_trimming_rather_than_returning_nothing()
    {
        // Everything here is trimmable punctuation. Returning empty would lose the query entirely.
        var result = QueryNormalizer.Normalize("...");

        Assert.False(result.IsEmpty);
    }

    [Theory]
    [InlineData("contemplate", true)]
    [InlineData("take off", false)]
    public void Detects_single_words(string query, bool expected) =>
        Assert.Equal(expected, QueryNormalizer.IsSingleWord(query));
}
