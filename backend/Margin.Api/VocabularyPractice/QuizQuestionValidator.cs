using System.Text.Json;
using Margin.Api.Vocabulary;

namespace Margin.Api.VocabularyPractice;

public sealed record QuizTargetAiInput(Guid TargetId, string SelectedText, string ContextualMeaning, string SourceSentence);
public sealed record QuizGenerationAiInput(IReadOnlyList<QuizTargetAiInput> Targets, IReadOnlyList<string> SavedDistractorCandidates);
public sealed record QuizQuestionAiOutput(Guid TargetId, string Sentence, IReadOnlyList<string> Choices, IReadOnlyList<string> DefensibleAnswers);
public sealed record QuizGenerationAiOutput(IReadOnlyList<QuizQuestionAiOutput> Questions);

public static class QuizQuestionValidator
{
    public static QuizGenerationAiOutput Parse(string json, IReadOnlyDictionary<Guid, string> targets)
    {
        QuizGenerationAiOutput? output;
        try { output = JsonSerializer.Deserialize<QuizGenerationAiOutput>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException exception) { throw new InvalidDataException("The quiz service returned malformed output.", exception); }
        if (output?.Questions is null || output.Questions.Count != targets.Count)
            throw new InvalidDataException("The quiz service did not return one question for every selected word.");
        if (output.Questions.Select(x => x.TargetId).Distinct().Count() != targets.Count || output.Questions.Any(x => !targets.ContainsKey(x.TargetId)))
            throw new InvalidDataException("The quiz service returned missing or duplicate target identifiers.");

        foreach (var question in output.Questions)
        {
            var target = targets[question.TargetId];
            if (string.IsNullOrWhiteSpace(question.Sentence) || question.Sentence.Length > 1000
                || question.Sentence.Split("_____", StringSplitOptions.None).Length != 2)
                throw new InvalidDataException("Each quiz sentence must contain exactly one missing-word blank.");
            if (VocabularyTargetMatcher.ContainsTarget(question.Sentence.Replace("_____", "", StringComparison.Ordinal), target))
                throw new InvalidDataException("A quiz sentence must not reveal its target outside the blank.");
            if (question.Choices is null || question.Choices.Count != 4 || question.Choices.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 160))
                throw new InvalidDataException("Each quiz question must contain exactly four nonempty choices.");
            var normalized = question.Choices.Select(Normalize).ToArray();
            if (normalized.Distinct(StringComparer.Ordinal).Count() != 4 || normalized.Count(x => x == Normalize(target)) != 1)
                throw new InvalidDataException("Each quiz question must contain the target exactly once among four distinct choices.");
            if (question.Choices.Where(x => Normalize(x) != Normalize(target)).Any(x => VocabularyTargetMatcher.ContainsTarget(x, target)))
                throw new InvalidDataException("A distractor must not be another form of the correct target.");
            if (question.DefensibleAnswers is null || question.DefensibleAnswers.Count != 1
                || Normalize(question.DefensibleAnswers[0]) != Normalize(target)
                || !question.Choices.Any(x => Normalize(x) == Normalize(question.DefensibleAnswers[0])))
                throw new InvalidDataException("The quiz service did not confirm exactly one defensible answer.");
        }
        return output;
    }

    private static string Normalize(string value) => string.Join(' ', value.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
