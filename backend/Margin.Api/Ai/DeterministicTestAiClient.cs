using System.Text.Json;

namespace Margin.Api.Ai;

public sealed class DeterministicTestAiClient : IAiClient
{
    private int calls;
    public bool IsConfigured => true;
    public string ProviderLabel => "deterministic-test-only";
    public string Model => "fixture-v1";
    public int Calls => Volatile.Read(ref calls);

    public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref calls);
        var json = JsonSerializer.SerializeToElement(input);
        if (string.Equals(operation, "chapter_review_generation", StringComparison.Ordinal))
        {
            var paragraphs = ReadElement(json, "paragraphs", "Paragraphs").EnumerateArray().ToArray();
            var ids = paragraphs.Select(x => ReadElement(x, "id", "Id").GetString()!).Take(3).ToArray();
            while (ids.Length < 3) ids = ids.Append(ReadElement(paragraphs[0], "id", "Id").GetString()!).ToArray();
            return JsonSerializer.Serialize(new
            {
                questions = new[]
                {
                    new { prompt = "What is the main idea of this section?", answerGuide = "State the central idea supported by the section.", sourceParagraphIds = new[] { ids[0] } },
                    new { prompt = "How does the author connect the section's key ideas?", answerGuide = "Explain the reasoning or relationship between the ideas.", sourceParagraphIds = new[] { ids[Math.Min(1, ids.Length - 1)] } },
                    new { prompt = "How could you apply or interpret one example from the section?", answerGuide = "Connect an example or application to the section's idea.", sourceParagraphIds = new[] { ids[Math.Min(2, ids.Length - 1)] } }
                },
                summaryPrompt = "Summarise the key ideas in this section in your own words.", summaryGuide = "Include the central idea and its supporting reasoning or application."
            });
        }
        if (string.Equals(operation, "chapter_review_assessment", StringComparison.Ordinal))
        {
            var answer = Read(json, "answer", "Answer");
            var sourceIds = ReadElement(json, "sourceParagraphIds", "SourceParagraphIds").EnumerateArray().Select(x => x.GetGuid()).ToArray();
            var prompt = Read(json, "prompt", "Prompt");
            var partial = answer.Contains("partial answer", StringComparison.OrdinalIgnoreCase);
            var needsRevision = answer.Contains("needs revision", StringComparison.OrdinalIgnoreCase)
                || answer.Contains("contradictory answer", StringComparison.OrdinalIgnoreCase)
                || answer.Contains("unrelated writing", StringComparison.OrdinalIgnoreCase)
                || answer.Contains("I don't know", StringComparison.OrdinalIgnoreCase)
                || answer.Contains("gibberish", StringComparison.OrdinalIgnoreCase)
                || string.Equals(answer.Trim(), prompt.Trim(), StringComparison.OrdinalIgnoreCase)
                || answer.Length < 12;
            var status = needsRevision ? "needs_revision" : partial ? "partially_understood" : "understood";
            var understanding = needsRevision
                ? "This does not yet explain the section’s key idea; revisit how practice connects to progress."
                : partial
                    ? "You identified the role of practice, but did not explain how it connects to progress."
                    : "You identified the key idea in your own words.";
            var grammar = answer.Contains("grammar mistakes", StringComparison.OrdinalIgnoreCase)
                ? "The central idea is understandable, but the sentence has grammar errors to revise."
                : "Grammar is considered separately; minor errors do not block understanding.";
            var spelling = new List<object>();
            if (answer.Contains("nonconcious", StringComparison.Ordinal)) spelling.Add(Correction(answer, "nonconcious", "nonconscious", "The correct spelling includes ‘sc’."));
            else if (answer.Contains("concious", StringComparison.Ordinal)) spelling.Add(Correction(answer, "concious", "conscious", "The correct spelling includes ‘sc’."));
            var grammarCorrections = GrammarCorrections(answer);
            var unclear = answer.Contains("sort of thing", StringComparison.OrdinalIgnoreCase)
                ? new[] { new { original = "sort of thing", suggestion = "You may mean a repeated habit or response." } } : [];
            return JsonSerializer.Serialize(new { understandingStatus = status, understandingFeedback = understanding, grammarFeedback = grammar,
                spellingCorrections = spelling, grammarCorrections, unclearWordingSuggestions = unclear, sourceParagraphIds = sourceIds });
        }
        if (string.Equals(operation, "chapter_review_assessment_batch", StringComparison.Ordinal))
        {
            var responses = ReadElement(json, "responses", "Responses").EnumerateArray().ToArray();
            if (responses.Any(x => Read(x, "answer", "Answer").Contains("fixture:malformed", StringComparison.OrdinalIgnoreCase))) return "not json";
            var results = responses.Select(response =>
            {
                var answer = Read(response, "answer", "Answer");
                var prompt = Read(response, "prompt", "Prompt");
                var partial = answer.Contains("partial answer", StringComparison.OrdinalIgnoreCase);
                var needsRevision = answer.Contains("needs revision", StringComparison.OrdinalIgnoreCase)
                    || answer.Contains("contradictory", StringComparison.OrdinalIgnoreCase)
                    || answer.Contains("unrelated", StringComparison.OrdinalIgnoreCase)
                    || answer.Contains("I don't know", StringComparison.OrdinalIgnoreCase)
                    || answer.Contains("gibberish", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(answer.Trim(), prompt.Trim(), StringComparison.OrdinalIgnoreCase) || answer.Length < 12;
                var spelling = new List<object>();
                if (answer.Contains("nonconcious", StringComparison.Ordinal)) spelling.Add(Correction(answer, "nonconcious", "nonconscious", "The correct spelling includes ‘sc’."));
                else if (answer.Contains("concious", StringComparison.Ordinal)) spelling.Add(Correction(answer, "concious", "conscious", "The correct spelling includes ‘sc’."));
                var grammarCorrections = GrammarCorrections(answer);
                var unclear = answer.Contains("sort of thing", StringComparison.OrdinalIgnoreCase)
                    ? new[] { new { original = "sort of thing", suggestion = "You may mean a repeated habit or response." } } : [];
                return new { itemId = Read(response, "itemId", "ItemId"),
                    understandingStatus = needsRevision ? "needs_revision" : partial ? "partially_understood" : "understood",
                    understandingFeedback = needsRevision ? "This response needs help with the section’s key idea." : partial ? "You have part of the idea; add the missing connection." : "You identified the key idea in your own words.",
                    grammarFeedback = answer.Contains("grammar mistakes", StringComparison.OrdinalIgnoreCase) ? "The idea is understandable, but the grammar needs revision." : "Grammar is assessed separately from understanding.",
                    spellingCorrections = spelling, grammarCorrections, unclearWordingSuggestions = unclear,
                    sourceParagraphIds = ReadElement(response, "sourceParagraphIds", "SourceParagraphIds").EnumerateArray().Select(x => x.GetGuid()).ToArray() };
            }).ToArray();
            return JsonSerializer.Serialize(new { results });
        }
        if (string.Equals(operation, "chapter_review_feedback_explanation", StringComparison.Ordinal))
        {
            var answer = Read(json, "answer", "Answer");
            if (answer.Contains("fixture:provider-error", StringComparison.OrdinalIgnoreCase)) throw new AiProviderException("provider_error", "The isolated provider rejected this explanation.");
            if (answer.Contains("fixture:malformed", StringComparison.OrdinalIgnoreCase)) return "not json";
            return JsonSerializer.Serialize(new { explanation = "You identified part of the idea. Revisit the missing connection, then use a brief example from the section to explain it in your own words." });
        }
        if (string.Equals(operation, "vocabulary_quiz_generation", StringComparison.Ordinal))
        {
            var targets = json.TryGetProperty("targets", out var camelTargets) ? camelTargets : json.GetProperty("Targets");
            var index = 0;
            var questions = targets.EnumerateArray().Select(target =>
            {
                var id = Read(target, "targetId", "TargetId");
                var selected = Read(target, "selectedText", "SelectedText");
                if (selected.Contains("fixture:malformed", StringComparison.OrdinalIgnoreCase)) return new { targetId = id, sentence = "No blank here.", choices = new[] { selected, "option a", "option b", "option c" }, defensibleAnswers = new[] { selected } };
                var distractors = new[] { $"unrelated option {index + 1}a", $"unrelated option {index + 1}b", $"unrelated option {index + 1}c" };
                index++;
                return new { targetId = id, sentence = "The learner chose _____ to express the intended idea.", choices = new[] { selected, distractors[0], distractors[1], distractors[2] }, defensibleAnswers = new[] { selected } };
            }).ToArray();
            return JsonSerializer.Serialize(new { questions });
        }
        if (string.Equals(operation, "vocabulary_written_assessment_batch", StringComparison.Ordinal))
        {
            var responses = ReadElement(json, "responses", "Responses").EnumerateArray().ToArray();
            if (responses.Any(x => Read(x, "meaningAnswer", "MeaningAnswer").Contains("fixture:malformed", StringComparison.OrdinalIgnoreCase)))
                return "not json";
            if (responses.Any(x => Read(x, "meaningAnswer", "MeaningAnswer").Contains("fixture:provider-error", StringComparison.OrdinalIgnoreCase)))
                throw new AiProviderException("provider_error", "The isolated test provider rejected this batch assessment.");
            if (responses.Any(x => Read(x, "meaningAnswer", "MeaningAnswer").Contains("fixture:timeout", StringComparison.OrdinalIgnoreCase)))
                await Task.Delay(TimeSpan.FromMinutes(2), cancellationToken);
            var results = responses.Select(response =>
            {
                var itemId = ReadElement(response, "itemId", "ItemId").GetGuid();
                var meaning = Read(response, "meaningAnswer", "MeaningAnswer");
                var sentence = Read(response, "sentenceAnswer", "SentenceAnswer");
                var target = Read(response, "selectedText", "SelectedText");
                var meaningOkay = !meaning.Contains("wrong", StringComparison.OrdinalIgnoreCase) && meaning.Length >= 8;
                var usageOkay = Margin.Api.Vocabulary.VocabularyTargetMatcher.ContainsTarget(sentence, target);
                var sentenceMeaningful = sentence.Count(char.IsLetter) >= 3 && sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2;
                if (!sentenceMeaningful) usageOkay = false;
                var partial = meaning.Contains("associated", StringComparison.OrdinalIgnoreCase) || meaning.Contains("related", StringComparison.OrdinalIgnoreCase);
                var grammarOkay = !sentence.Contains(" i ", StringComparison.OrdinalIgnoreCase)
                    && !sentence.StartsWith("i ", StringComparison.OrdinalIgnoreCase)
                    && sentence.TrimEnd().EndsWith('.') && !sentence.Contains("grammar-error", StringComparison.OrdinalIgnoreCase);
                return new
                {
                    itemId,
                    meaningStatus = partial ? "partial" : meaningOkay ? "understood" : "not_understood",
                    meaningUnderstood = meaningOkay && !partial,
                    meaningFeedback = partial ? "You identified a related idea, but add the essential feature shown in the book sentence." : meaningOkay ? "You explained the intended meaning in your own words." : "This does not yet match the meaning used in the book.",
                    usageCorrect = usageOkay,
                    usageFeedback = usageOkay ? "Your sentence uses the expression in the intended sense." : sentenceMeaningful ? "Use the expression itself in a sentence with the same sense." : "Write a meaningful sentence using the target expression.",
                    grammarCorrect = grammarOkay,
                    grammarFeedback = !sentenceMeaningful ? "Grammar cannot be assessed until you write a meaningful sentence." : grammarOkay ? "The sentence is clear and grammatical." : "The idea is clear, but the sentence needs a small grammar or punctuation edit.",
                    suggestedCorrection = !sentenceMeaningful || grammarOkay ? null : sentence.Replace(" i ", " I ", StringComparison.OrdinalIgnoreCase).TrimEnd('.', ' ') + ".",
                    sentenceMeaningful
                };
            }).ToArray();
            return JsonSerializer.Serialize(new { results });
        }
        if (string.Equals(operation, "vocabulary_written_assessment", StringComparison.Ordinal))
        {
            var meaning = Read(json, "meaningAnswer", "MeaningAnswer");
            var sentence = Read(json, "sentenceAnswer", "SentenceAnswer");
            var target = Read(json, "selectedText", "SelectedText");
            if (meaning.Contains("fixture:malformed", StringComparison.OrdinalIgnoreCase)) return "not json";
            if (meaning.Contains("fixture:provider-error", StringComparison.OrdinalIgnoreCase))
                throw new AiProviderException("provider_error", "The isolated test provider rejected this assessment.");
            if (meaning.Contains("fixture:timeout", StringComparison.OrdinalIgnoreCase))
                await Task.Delay(TimeSpan.FromMinutes(2), cancellationToken);
            var meaningOkay = !meaning.Contains("wrong", StringComparison.OrdinalIgnoreCase) && meaning.Length >= 8;
            var usageOkay = Margin.Api.Vocabulary.VocabularyTargetMatcher.ContainsTarget(sentence, target);
            var sentenceMeaningful = sentence.Count(char.IsLetter) >= 3 && sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2;
            if (!sentenceMeaningful) usageOkay = false;
            var partial = meaning.Contains("associated", StringComparison.OrdinalIgnoreCase)
                || meaning.Contains("related", StringComparison.OrdinalIgnoreCase);
            var grammarOkay = !sentence.Contains(" i ", StringComparison.OrdinalIgnoreCase)
                && !sentence.StartsWith("i ", StringComparison.OrdinalIgnoreCase)
                && sentence.TrimEnd().EndsWith('.') && !sentence.Contains("grammar-error", StringComparison.OrdinalIgnoreCase);
            return JsonSerializer.Serialize(new
            {
                meaningStatus = partial ? "partial" : meaningOkay ? "understood" : "not_understood",
                meaningUnderstood = meaningOkay && !partial,
                meaningFeedback = partial ? "You identified a related idea, but add the essential feature shown in the book sentence." : meaningOkay ? "You explained the intended meaning in your own words." : "This does not yet match the meaning used in the book.",
                usageCorrect = usageOkay,
                usageFeedback = usageOkay ? "Your sentence uses the expression in the intended sense." : sentenceMeaningful ? "Use the expression itself in a sentence with the same sense." : "Write a meaningful sentence using the target expression.",
                grammarCorrect = grammarOkay,
                grammarFeedback = !sentenceMeaningful ? "Grammar cannot be assessed until you write a meaningful sentence." : grammarOkay ? "The sentence is clear and grammatical." : "The idea is clear, but the sentence needs a small grammar or punctuation edit.",
                suggestedCorrection = !sentenceMeaningful || grammarOkay ? null : sentence.Replace(" i ", " I ", StringComparison.OrdinalIgnoreCase).TrimEnd('.', ' ') + ".",
                sentenceMeaningful
            });
        }
        var hasSelection = json.TryGetProperty("selectedText", out var selectedProperty)
            || json.TryGetProperty("SelectedText", out selectedProperty);
        var selected = hasSelection ? selectedProperty.GetString() ?? "selection" : "selection";
        if (selected.Equals("insufficient", StringComparison.OrdinalIgnoreCase))
            return "{\"status\":\"insufficientContext\",\"contextualMeaning\":null,\"plainEnglishExplanation\":null,\"examples\":[],\"reason\":\"The stored context is not sufficient to explain this selection reliably.\"}";
        if (selected.Equals("malformed", StringComparison.OrdinalIgnoreCase)) return "not json";
        if (selected.Equals("provider-error", StringComparison.OrdinalIgnoreCase))
            throw new AiProviderException("provider_error", "The isolated test provider rejected this request.");
        if (selected.Equals("unconfigured", StringComparison.OrdinalIgnoreCase))
            throw new AiProviderException("ai_not_configured", "AI explanations are not configured yet.");
        if (selected.Equals("delayed", StringComparison.OrdinalIgnoreCase))
            await Task.Delay(TimeSpan.FromMilliseconds(750), cancellationToken);
        if (selected.Equals("timeout", StringComparison.OrdinalIgnoreCase))
        {
            await Task.Delay(TimeSpan.FromMinutes(2), cancellationToken);
        }
        var verbose = selected.Equals("verbose", StringComparison.OrdinalIgnoreCase);
        return JsonSerializer.Serialize(new
        {
            status = "explained",
            contextualMeaning = verbose
                ? "A deliberately detailed contextual meaning used only to verify that a long explanation remains readable inside its bounded panel without pushing controls beyond the viewport."
                : $"The meaning of “{selected}” in this sentence.",
            plainEnglishExplanation = verbose
                ? "In plain English, this fixture gives several sentences of explanation so the interface can be checked at narrow and short viewport sizes. It is synthetic test content, not a real provider response, and exists only inside the explicitly enabled Testing host."
                : $"Here, “{selected}” expresses the idea shown by the surrounding sentence.",
            examples = verbose
                ? new[] { "A verbose report can test wrapping and internal scrolling without changing the reading column.", "The deliberately verbose instructions confirm that controls remain reachable below longer content." }
                : new[] { $"The first example uses {selected} in a new setting.", $"A second situation also illustrates {selected} clearly." },
            reason = (string?)null
        });
    }

    private static string Read(JsonElement element, string camel, string pascal) =>
        element.TryGetProperty(camel, out var value) || element.TryGetProperty(pascal, out value)
            ? value.GetString() ?? ""
            : "";

    private static object Correction(string answer, string original, string correction, string explanation)
    {
        var startOffset = answer.IndexOf(original, StringComparison.Ordinal);
        return new { original, correction, explanation, startOffset, endOffset = startOffset + original.Length };
    }

    private static IReadOnlyList<object> GrammarCorrections(string answer)
    {
        var corrections = new List<object>();
        if (answer.Contains("cut offs", StringComparison.Ordinal))
            corrections.Add(Correction(answer, "cut offs", "cuts out", "Use ‘cuts’ with ‘the redesign.’ ‘Cuts out’ means eliminates."));
        if (answer.Contains("rids of", StringComparison.Ordinal))
            corrections.Add(Correction(answer, "rids of", "gets rid of", "The expression is ‘gets rid of something.’"));
        return corrections;
    }

    private static JsonElement ReadElement(JsonElement element, string camel, string pascal) =>
        element.TryGetProperty(camel, out var value) || element.TryGetProperty(pascal, out value) ? value : throw new KeyNotFoundException(camel);
}
