using Margin.Api.VocabularyPractice;

namespace Margin.Api.Tests;

public sealed class WrittenAssessmentValidatorTests
{
    [Fact]
    public void Accepts_separate_meaning_usage_and_minor_grammar_feedback()
    {
        var result = WrittenAssessmentValidator.Parse("""{"meaningUnderstood":true,"meaningFeedback":"Accurate paraphrase.","usageCorrect":true,"usageFeedback":"The phrase has the intended sense.","grammarCorrect":false,"grammarFeedback":"Capitalize the first word.","suggestedCorrection":"I sat on the river bank.","sentenceMeaningful":true}""");
        Assert.True(result.MeaningUnderstood); Assert.True(result.UsageCorrect); Assert.False(result.GrammarCorrect);
    }

    [Fact]
    public void Preserves_partial_meaning_without_treating_an_associated_idea_as_understood()
    {
        var result = WrittenAssessmentValidator.Parse("""{"meaningStatus":"partial","meaningUnderstood":false,"meaningFeedback":"That is related, but it misses the essential feature.","usageCorrect":true,"usageFeedback":"The target is used in the intended sense.","grammarCorrect":true,"grammarFeedback":"Clear sentence.","suggestedCorrection":null,"sentenceMeaningful":true}""");
        Assert.Null(result.MeaningUnderstood);
        Assert.Equal("partial", result.MeaningStatus);
    }

    [Fact]
    public void Meaningless_writing_cannot_receive_an_invented_correction_or_correct_usage()
    {
        Assert.Throws<InvalidDataException>(() => WrittenAssessmentValidator.Parse("""{"meaningStatus":"understood","meaningUnderstood":true,"meaningFeedback":"The meaning is clear.","usageCorrect":false,"usageFeedback":"Write a meaningful sentence using the target.","grammarCorrect":false,"grammarFeedback":"Grammar cannot be assessed yet.","suggestedCorrection":"The learner wrote a better sentence.","sentenceMeaningful":false}"""));
        var result = WrittenAssessmentValidator.Parse("""{"meaningStatus":"not_understood","meaningUnderstood":false,"meaningFeedback":"Try again.","usageCorrect":false,"usageFeedback":"Write a meaningful sentence using the target.","grammarCorrect":false,"grammarFeedback":"Grammar cannot be assessed yet.","suggestedCorrection":null,"sentenceMeaningful":false}""");
        Assert.False(result.UsageCorrect);
        Assert.Null(result.SuggestedCorrection);
    }

    [Fact]
    public void Rejects_unknown_meaning_status()
    {
        Assert.Throws<InvalidDataException>(() => WrittenAssessmentValidator.Parse("""{"meaningStatus":"close_enough","meaningUnderstood":true,"meaningFeedback":"ok","usageCorrect":true,"usageFeedback":"ok","grammarCorrect":true,"grammarFeedback":"ok","suggestedCorrection":null,"sentenceMeaningful":true}"""));
    }

    [Fact]
    public void Preserves_a_wrong_sense_usage_assessment_separately_from_grammar()
    {
        var result = WrittenAssessmentValidator.Parse("""{"meaningStatus":"understood","meaningUnderstood":true,"meaningFeedback":"The meaning is paraphrased accurately.","usageCorrect":false,"usageFeedback":"The target is used in a different sense here.","grammarCorrect":true,"grammarFeedback":"The sentence is grammatical.","suggestedCorrection":null,"sentenceMeaningful":true}""");
        Assert.True(result.MeaningUnderstood);
        Assert.False(result.UsageCorrect);
        Assert.True(result.GrammarCorrect);
    }

    [Fact]
    public void Accepts_a_usage_correction_when_grammar_is_correct_and_writing_is_meaningful()
    {
        var result = WrittenAssessmentValidator.Parse("""{"meaningStatus":"understood","meaningUnderstood":true,"meaningFeedback":"The meaning is paraphrased accurately.","usageCorrect":false,"usageFeedback":"The target is used in a different sense here.","grammarCorrect":true,"grammarFeedback":"The sentence is grammatical.","suggestedCorrection":"We sat on the bank beside the river.","sentenceMeaningful":true}""");

        Assert.False(result.UsageCorrect);
        Assert.True(result.GrammarCorrect);
        Assert.Equal("We sat on the bank beside the river.", result.SuggestedCorrection);
    }

    [Fact]
    public void Rejects_an_unnecessary_correction_when_usage_and_grammar_are_both_correct()
    {
        var exception = Assert.Throws<InvalidDataException>(() => WrittenAssessmentValidator.Parse("""{"meaningStatus":"understood","meaningUnderstood":true,"meaningFeedback":"Accurate.","usageCorrect":true,"usageFeedback":"Correct sense.","grammarCorrect":true,"grammarFeedback":"Clear.","suggestedCorrection":"An unnecessary rewrite.","sentenceMeaningful":true}"""));

        Assert.Contains("usage and grammar are both marked correct", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_correction_without_an_explicit_meaningful_sentence_assessment()
    {
        var exception = Assert.Throws<InvalidDataException>(() => WrittenAssessmentValidator.Parse("""{"meaningStatus":"understood","meaningUnderstood":true,"meaningFeedback":"Accurate.","usageCorrect":false,"usageFeedback":"Wrong sense.","grammarCorrect":true,"grammarFeedback":"Clear.","suggestedCorrection":"A corrected usage."}"""));

        Assert.Contains("only be supplied for meaningful writing", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"meaningUnderstood\":true}")]
    [InlineData("{\"meaningUnderstood\":true,\"meaningFeedback\":\"ok\",\"usageCorrect\":true,\"usageFeedback\":\"ok\",\"grammarCorrect\":true,\"grammarFeedback\":\"ok\",\"suggestedCorrection\":\"Needless correction.\"}")]
    public void Rejects_malformed_or_internally_inconsistent_output(string json) =>
        Assert.Throws<InvalidDataException>(() => WrittenAssessmentValidator.Parse(json));

    [Fact]
    public void Batch_results_are_bound_to_exact_stable_item_ids()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var valid = $$"""{"results":[{{Result(first)}},{{Result(second)}}]}""";
        var parsed = WrittenAssessmentValidator.ParseBatch(valid, [first, second]);
        Assert.Equal(2, parsed.Count);
        Assert.True(parsed.ContainsKey(first));
        Assert.True(parsed.ContainsKey(second));

        Assert.Throws<InvalidDataException>(() => WrittenAssessmentValidator.ParseBatch(
            $$"""{"results":[{{Result(first)}}]}""", [first, second]));
        Assert.Throws<InvalidDataException>(() => WrittenAssessmentValidator.ParseBatch(
            $$"""{"results":[{{Result(first)}},{{Result(first)}}]}""", [first, second]));
        Assert.Throws<InvalidDataException>(() => WrittenAssessmentValidator.ParseBatch(
            $$"""{"results":[{{Result(first)}},{{Result(Guid.NewGuid())}}]}""", [first, second]));
    }

    private static string Result(Guid itemId) =>
        $$"""{"itemId":"{{itemId}}","meaningStatus":"understood","meaningUnderstood":true,"meaningFeedback":"Accurate.","usageCorrect":true,"usageFeedback":"Correct sense.","grammarCorrect":true,"grammarFeedback":"Clear.","suggestedCorrection":null,"sentenceMeaningful":true}""";
}
