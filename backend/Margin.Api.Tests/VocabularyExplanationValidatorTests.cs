using System.Text.Json;
using Margin.Api.Vocabulary;

namespace Margin.Api.Tests;

public sealed class VocabularyExplanationValidatorTests
{
    [Fact]
    public void RejectsAnExampleDuplicatedInsideTheExplanation()
    {
        var json = Explained(
            "The phrase describes a careful response in this passage. She handled the fragile vase gingerly.",
            "She handled the fragile vase gingerly.",
            "He gingerly stepped across the loose stones.");

        var error = Assert.Throws<InvalidDataException>(() => VocabularyExplanationValidator.Parse(json, "gingerly", "She moved gingerly through the crowded room."));

        Assert.Contains("only in the examples fields", error.Message);
    }

    [Fact]
    public void RejectsExampleLabelsInsideTheExplanation()
    {
        var json = Explained(
            "It means she moved carefully. Example: He gingerly opened the old box.",
            "He gingerly opened the old box.",
            "They gingerly carried the cracked frame.");

        var error = Assert.Throws<InvalidDataException>(() => VocabularyExplanationValidator.Parse(json, "gingerly", "She moved gingerly through the crowded room."));

        Assert.Contains("example labels", error.Message);
    }

    [Fact]
    public void AcceptsAPassageExplanationThatPreservesAHypotheticalQualifier()
    {
        var json = Explained(
            "Here, ‘as if’ marks a comparison: the narrator describes how he appeared, without claiming that he truly knew the outcome.",
            "She spoke as if she had already seen the result.",
            "The room looked as if nobody had entered for years.");

        var result = VocabularyExplanationValidator.Parse(json, "as if", "He smiled as if he knew what would happen next.");

        Assert.Contains("without claiming", result.PlainEnglishExplanation);
        Assert.Equal(2, result.Examples.Count);
    }

    [Fact]
    public void AcceptsAWordUsedInTheSourceMeaningRatherThanAnotherCommonMeaning()
    {
        var json = JsonSerializer.Serialize(new
        {
            status = "explained",
            contextualMeaning = "the land beside a river",
            plainEnglishExplanation = "Here, the hikers are resting at the river's edge, not visiting a financial business.",
            examples = new[] { "We ate lunch on the grassy bank beside the stream.", "Wildflowers covered the river bank in spring." },
            reason = (string?)null
        });

        var result = VocabularyExplanationValidator.Parse(json, "bank", "The hikers rested on the bank and watched the water.");

        Assert.Equal("the land beside a river", result.ContextualMeaning);
    }

    [Fact]
    public void AcceptsAPhraseAndARegularlyInflectedUse()
    {
        var json = Explained(
            "The phrase means that her friendly question makes the first conversation feel easier.",
            "A simple game can break the ice at a neighborhood party.",
            "His warm introduction breaks the ice before the meeting begins.");

        var result = VocabularyExplanationValidator.Parse(json, "break the ice", "Her question helped break the ice with the new volunteers.");

        Assert.Equal(2, result.Examples.Count);
    }

    [Fact]
    public void AcceptsRecognizableInflectionsOfASelectedWord()
    {
        var json = Explained(
            "The word shows that she spent time quietly focusing her mind before work.",
            "I meditate for ten minutes before breakfast.",
            "They were meditating quietly when the rain began.");

        var result = VocabularyExplanationValidator.Parse(json, "meditated", "She meditated before beginning the difficult conversation.");

        Assert.Equal(2, result.Examples.Count);
    }

    [Fact]
    public void RejectsExamplesThatReplaceTheTargetWithSynonyms()
    {
        var json = Explained(
            "Here, meditation is a deliberate period of quiet mental focus.",
            "Quiet reflection helped her settle before the interview.",
            "A few minutes of contemplation made the room feel calmer.");

        var error = Assert.Throws<InvalidDataException>(() => VocabularyExplanationValidator.Parse(
            json, "meditation", "Daily meditation gave him a quiet moment before work."));

        Assert.Contains("must use the selected word or phrase", error.Message);
    }

    [Fact]
    public void RejectsTargetLettersThatAppearOnlyInsideAnotherWord()
    {
        var json = Explained(
            "Here, art means creative work made to be seen.",
            "The partial result was available by noon.",
            "She joined the party after work.");

        var error = Assert.Throws<InvalidDataException>(() => VocabularyExplanationValidator.Parse(
            json, "art", "The gallery displayed art made by local students."));

        Assert.Contains("complete word expression", error.Message);
    }

    [Fact]
    public void RequiresExactlyTwoNonemptyExamples()
    {
        var oneExample = JsonSerializer.Serialize(new
        {
            status = "explained",
            contextualMeaning = "quiet mental focus",
            plainEnglishExplanation = "Here, the word describes a deliberate period of quiet focus before work.",
            examples = new[] { "Morning meditation helped her settle before work." },
            reason = (string?)null
        });
        var blankExample = Explained(
            "Here, the word describes a deliberate period of quiet focus before work.",
            "Morning meditation helped her settle before work.", "   ");

        Assert.Contains("Exactly two", Assert.Throws<InvalidDataException>(() => VocabularyExplanationValidator.Parse(
            oneExample, "meditation", "Daily meditation gave him a quiet moment before work.")).Message);
        Assert.Contains("missing", Assert.Throws<InvalidDataException>(() => VocabularyExplanationValidator.Parse(
            blankExample, "meditation", "Daily meditation gave him a quiet moment before work.")).Message);
    }

    private static string Explained(string explanation, string firstExample, string secondExample) => JsonSerializer.Serialize(new
    {
        status = "explained",
        contextualMeaning = "A meaning fitted to this passage.",
        plainEnglishExplanation = explanation,
        examples = new[] { firstExample, secondExample },
        reason = (string?)null
    });
}
