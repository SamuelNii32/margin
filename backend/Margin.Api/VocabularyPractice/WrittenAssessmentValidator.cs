using System.Text.Json;

namespace Margin.Api.VocabularyPractice;

public sealed record WrittenAssessmentAiInput(string SelectedText, string SourceSentence, string ContextualMeaning,
    string MeaningAnswer, string SentenceAnswer);

public sealed record WrittenAssessmentAiOutput(bool? MeaningUnderstood, string MeaningFeedback,
    bool UsageCorrect, string UsageFeedback, bool GrammarCorrect, string GrammarFeedback, string? SuggestedCorrection,
    string? MeaningStatus = null, bool? SentenceMeaningful = null);

public sealed record WrittenBatchAssessmentAiInput(IReadOnlyList<WrittenBatchAssessmentItem> Responses);
public sealed record WrittenBatchAssessmentItem(Guid ItemId, string SelectedText, string SourceSentence, string ContextualMeaning,
    string MeaningAnswer, string SentenceAnswer);
public sealed record WrittenBatchAssessmentAiResult(Guid ItemId, bool? MeaningUnderstood, string MeaningFeedback,
    bool UsageCorrect, string UsageFeedback, bool GrammarCorrect, string GrammarFeedback, string? SuggestedCorrection,
    string? MeaningStatus = null, bool? SentenceMeaningful = null);
public sealed record WrittenBatchAssessmentAiOutput(IReadOnlyList<WrittenBatchAssessmentAiResult> Results);

public static class WrittenAssessmentValidator
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static WrittenAssessmentAiOutput Parse(string json)
    {
        WrittenAssessmentAiOutput? result;
        try
        {
            result = JsonSerializer.Deserialize<WrittenAssessmentAiOutput>(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The assessment service returned malformed structured output.", exception);
        }
        if (result is null) throw new InvalidDataException("The assessment service returned an empty result.");
        var status = result.MeaningStatus?.Trim().ToLowerInvariant();
        if (status is not (null or "understood" or "partial" or "not_understood"))
            throw new InvalidDataException("The assessment service returned an invalid meaning status.");
        if (status is null && result.MeaningUnderstood is null)
            throw new InvalidDataException("The assessment service did not assess the meaning.");
        if (status is not null)
            result = result with { MeaningStatus = status, MeaningUnderstood = status switch
            {
                "understood" => true,
                "not_understood" => false,
                _ => null
            }};
        Validate(result.MeaningFeedback, 1000, "meaning feedback");
        Validate(result.UsageFeedback, 1000, "usage feedback");
        Validate(result.GrammarFeedback, 1000, "grammar feedback");
        if (result.SuggestedCorrection is { Length: > 2000 })
            throw new InvalidDataException("The suggested correction is too long.");
        var hasSuggestedCorrection = !string.IsNullOrWhiteSpace(result.SuggestedCorrection);
        if (hasSuggestedCorrection && result.SentenceMeaningful != true)
            throw new InvalidDataException("A correction may only be supplied for meaningful writing.");
        if (result.UsageCorrect && result.GrammarCorrect && hasSuggestedCorrection)
            throw new InvalidDataException("A correction must not be supplied when usage and grammar are both marked correct.");
        if (result.SentenceMeaningful == false && result.UsageCorrect)
            throw new InvalidDataException("Meaningless writing cannot be marked as correct or given an invented correction.");
        return result;
    }

    public static IReadOnlyDictionary<Guid, WrittenAssessmentAiOutput> ParseBatch(string json, IReadOnlyCollection<Guid> expectedItemIds)
    {
        WrittenBatchAssessmentAiOutput? batch;
        try { batch = JsonSerializer.Deserialize<WrittenBatchAssessmentAiOutput>(json, JsonOptions); }
        catch (JsonException exception) { throw new InvalidDataException("The batch assessment service returned malformed structured output.", exception); }
        if (batch?.Results is null) throw new InvalidDataException("The batch assessment service returned no results.");
        var expected = expectedItemIds.ToHashSet();
        if (batch.Results.Count != expected.Count) throw new InvalidDataException("The batch assessment returned a missing or unexpected number of results.");
        var mapped = new Dictionary<Guid, WrittenAssessmentAiOutput>();
        foreach (var result in batch.Results)
        {
            if (!expected.Contains(result.ItemId)) throw new InvalidDataException("The batch assessment returned an unexpected item ID.");
            if (!mapped.TryAdd(result.ItemId, Parse(JsonSerializer.Serialize(new WrittenAssessmentAiOutput(
                result.MeaningUnderstood, result.MeaningFeedback, result.UsageCorrect, result.UsageFeedback,
                result.GrammarCorrect, result.GrammarFeedback, result.SuggestedCorrection, result.MeaningStatus, result.SentenceMeaningful)))))
                throw new InvalidDataException("The batch assessment returned a duplicate item ID.");
        }
        if (mapped.Count != expected.Count || expected.Any(id => !mapped.ContainsKey(id)))
            throw new InvalidDataException("The batch assessment omitted an item ID.");
        return mapped;
    }

    private static void Validate(string? value, int max, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > max)
            throw new InvalidDataException($"The {name} is missing or too long.");
    }
}
