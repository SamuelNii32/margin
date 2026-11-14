using Margin.Api.Domain;
using Margin.Api.Vocabulary;

namespace Margin.Api.Tests;

public sealed class VocabularySourceContextTests
{
    [Fact]
    public void Exact_occurrence_and_nearby_context_are_derived_from_stored_paragraphs()
    {
        var paragraphs = Paragraphs("Earlier context is useful.", "Liquidity matters here. It helps a firm meet current obligations.", "Later context follows.");
        var text = paragraphs[1].Text;
        var start = text.IndexOf("Liquidity", StringComparison.Ordinal);

        var source = VocabularySourceContext.Create(paragraphs, paragraphs[1].Id, start, start + "Liquidity".Length, "Liquidity");

        Assert.Equal("Liquidity matters here.", source.OriginalSentence);
        Assert.Contains("Earlier context", source.SurroundingContext);
        Assert.Contains("Later context", source.SurroundingContext);
        Assert.Equal(64, source.ContextHash.Length);
    }

    [Fact]
    public void Repeated_words_are_distinguished_by_utf16_offsets()
    {
        var paragraphs = Paragraphs("Trust can build trust when trust is earned.");
        var second = paragraphs[0].Text.IndexOf("trust", 1, StringComparison.Ordinal);

        var source = VocabularySourceContext.Create(paragraphs, paragraphs[0].Id, second, second + 5, "trust");

        Assert.Equal(second, source.StartOffset);
        Assert.Equal("Trust can build trust when trust is earned.", source.OriginalSentence);
    }

    [Fact]
    public void Unicode_apostrophes_hyphens_and_combining_characters_are_supported()
    {
        var paragraphs = Paragraphs("A co‑operative author’s cafe\u0301 remained open.");
        var phrase = "co‑operative author’s cafe\u0301";
        var start = paragraphs[0].Text.IndexOf(phrase, StringComparison.Ordinal);

        var source = VocabularySourceContext.Create(paragraphs, paragraphs[0].Id, start, start + phrase.Length, phrase);

        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(source.SelectedText, @"[\p{L}\p{N}]+(?:['’\-‐‑][\p{L}\p{N}]+)*").Count);
    }

    [Fact]
    public void Splitting_a_unicode_text_element_is_rejected()
    {
        var paragraphs = Paragraphs("A cafe\u0301 is nearby.");
        var accentOffset = paragraphs[0].Text.IndexOf('\u0301');

        var error = Assert.Throws<ArgumentException>(() =>
            VocabularySourceContext.Create(paragraphs, paragraphs[0].Id, accentOffset, accentOffset + 1, "\u0301"));

        Assert.Contains("Unicode character", error.Message);
    }

    [Fact]
    public void More_than_twelve_words_or_160_characters_is_rejected()
    {
        var words = string.Join(' ', Enumerable.Range(1, 13).Select(x => $"word{x}"));
        var paragraphs = Paragraphs(words);
        Assert.Throws<ArgumentException>(() => VocabularySourceContext.Create(paragraphs, paragraphs[0].Id, 0, words.Length, words));

        var longWord = new string('a', 161);
        paragraphs = Paragraphs(longWord);
        Assert.Throws<ArgumentException>(() => VocabularySourceContext.Create(paragraphs, paragraphs[0].Id, 0, longWord.Length, longWord));
    }

    [Theory]
    [InlineData("success", 0, 3, "suc")]
    [InlineData("lasting success matters", 8, 11, "suc")]
    [InlineData("an author's view", 3, 9, "author")]
    [InlineData("a well-being practice", 2, 6, "well")]
    public void Partial_word_and_compound_selections_are_rejected(string text, int start, int end, string selected)
    {
        var paragraphs = Paragraphs(text);

        var error = Assert.Throws<ArgumentException>(() =>
            VocabularySourceContext.Create(paragraphs, paragraphs[0].Id, start, end, selected));

        Assert.Contains("complete word", error.Message);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("author's")]
    [InlineData("well-being")]
    [InlineData("I am")]
    public void Complete_short_apostrophe_and_hyphenated_terms_are_accepted(string selected)
    {
        var text = $"Consider {selected} in context.";
        var paragraphs = Paragraphs(text);
        var start = text.IndexOf(selected, StringComparison.Ordinal);

        var source = VocabularySourceContext.Create(paragraphs, paragraphs[0].Id, start, start + selected.Length, selected);

        Assert.Equal(selected, source.SelectedText);
    }

    private static List<Paragraph> Paragraphs(params string[] values) => values.Select((text, order) => new Paragraph
    {
        Id = Guid.NewGuid(), BookId = Guid.NewGuid(), ReadingOrder = order, PageNumber = order + 1, PageParagraphIndex = 0, Text = text
    }).ToList();
}
