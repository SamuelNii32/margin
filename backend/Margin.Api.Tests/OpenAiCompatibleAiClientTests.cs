using System.Net;
using System.Text;
using System.Text.Json;
using Margin.Api.Ai;
using Margin.Api.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Margin.Api.Tests;

public sealed class OpenAiCompatibleAiClientTests
{
    [Theory]
    [InlineData("vocabulary_written_assessment")]
    [InlineData("vocabulary_written_assessment_batch")]
    public async Task Vocabulary_written_contract_allows_corrections_only_for_meaningful_usage_or_grammar_errors(string operation)
    {
        string? requestJson = null;
        var handler = new RecordingHandler(async request => { requestJson = await request.Content!.ReadAsStringAsync(); return Success("{}"); });
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(new AiOptions
        { ChatCompletionsEndpoint = "https://example.invalid/chat", ApiKey = "test", Model = "test" }), NullLogger<OpenAiCompatibleAiClient>.Instance);

        await client.CompleteStructuredAsync(operation,
            new { responses = new[] { new { itemId = Guid.NewGuid(), meaningAnswer = "meaning", sentenceAnswer = "sentence" } } },
            TestContext.Current.CancellationToken);

        using var payload = JsonDocument.Parse(requestJson!);
        var prompt = payload.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        Assert.Contains("may address incorrect contextual usage, incorrect grammar, or both", prompt);
        Assert.Contains("either usageCorrect or grammarCorrect is false", prompt);
        Assert.Contains("null when both usageCorrect and grammarCorrect are true", prompt);
        Assert.Contains("null for", prompt);

        var schema = payload.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema");
        var properties = operation.EndsWith("_batch", StringComparison.Ordinal)
            ? schema.GetProperty("properties").GetProperty("results").GetProperty("items").GetProperty("properties")
            : schema.GetProperty("properties");
        var correctionDescription = properties.GetProperty("suggestedCorrection").GetProperty("description").GetString();
        Assert.Contains("sentenceMeaningful is true", correctionDescription);
        Assert.Contains("either usageCorrect or grammarCorrect is false", correctionDescription);
        Assert.Contains("otherwise null", correctionDescription);
    }

    [Theory]
    [InlineData("chapter_review_assessment", 1350, "chapter_review_assessment")]
    [InlineData("chapter_review_assessment_batch", 6000, "chapter_review_assessment_batch")]
    [InlineData("chapter_review_feedback_explanation", 900, "chapter_review_feedback_explanation")]
    public async Task Chapter_review_batch_and_explanation_use_scoped_budgets_and_strict_schemas(string operation, int tokens, string schemaName)
    {
        string? requestJson = null;
        var handler = new RecordingHandler(async request => { requestJson = await request.Content!.ReadAsStringAsync(); return Success("{}"); });
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(new AiOptions
        { ChatCompletionsEndpoint = "https://example.invalid/chat", ApiKey = "test", Model = "test" }), NullLogger<OpenAiCompatibleAiClient>.Instance);
        await client.CompleteStructuredAsync(operation, new { responses = Array.Empty<object>() }, CancellationToken.None);
        using var payload = JsonDocument.Parse(requestJson!);
        Assert.Equal(tokens, payload.RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal(schemaName, payload.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("name").GetString());
        Assert.True(payload.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean());
    }

    [Theory]
    [InlineData("chapter_review_assessment")]
    [InlineData("chapter_review_assessment_batch")]
    public async Task Writing_correction_contract_requires_verbatim_originals_from_the_corresponding_answer(string operation)
    {
        string? requestJson = null;
        var handler = new RecordingHandler(async request => { requestJson = await request.Content!.ReadAsStringAsync(); return Success("{}"); });
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(new AiOptions
        { ChatCompletionsEndpoint = "https://example.invalid/chat", ApiKey = "test", Model = "test" }), NullLogger<OpenAiCompatibleAiClient>.Instance);

        await client.CompleteStructuredAsync(operation, new { responses = Array.Empty<object>() }, TestContext.Current.CancellationToken);

        using var payload = JsonDocument.Parse(requestJson!);
        var prompt = payload.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        Assert.Contains("exact, case-sensitive substring", prompt);
        Assert.Contains("without normalizing or reconstructing it", prompt);
        Assert.Contains("Put citations only in", prompt);
        Assert.Contains("Never include paragraph IDs, UUIDs", prompt);
        if (operation.EndsWith("_batch", StringComparison.Ordinal))
            Assert.Contains("Never carry feedback or quoted text from one itemId to another", prompt);
        var schema = payload.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema");
        var properties = operation.EndsWith("_batch", StringComparison.Ordinal)
            ? schema.GetProperty("properties").GetProperty("results").GetProperty("items").GetProperty("properties")
            : schema.GetProperty("properties");
        foreach (var collection in new[] { "spellingCorrections", "grammarCorrections", "unclearWordingSuggestions" })
        {
            var description = properties.GetProperty(collection).GetProperty("items").GetProperty("properties").GetProperty("original").GetProperty("description").GetString();
            Assert.Contains("exact case-sensitive substring copied verbatim", description);
            if (operation.EndsWith("_batch", StringComparison.Ordinal)) Assert.Contains("itemId", description);
            if (collection != "unclearWordingSuggestions")
            {
                var correction = properties.GetProperty(collection).GetProperty("items");
                Assert.Equal(new[] { "original", "correction", "explanation", "startOffset", "endOffset" }, correction.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
                Assert.Contains("UTF-16", correction.GetProperty("properties").GetProperty("startOffset").GetProperty("description").GetString());
            }
        }
    }

    [Fact]
    public async Task Feedback_explanation_prompt_keeps_internal_citations_out_of_prose()
    {
        string? requestJson = null;
        var handler = new RecordingHandler(async request => { requestJson = await request.Content!.ReadAsStringAsync(); return Success("{}"); });
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(new AiOptions
        { ChatCompletionsEndpoint = "https://example.invalid/chat", ApiKey = "test", Model = "test" }), NullLogger<OpenAiCompatibleAiClient>.Instance);

        await client.CompleteStructuredAsync("chapter_review_feedback_explanation", new { }, TestContext.Current.CancellationToken);

        using var payload = JsonDocument.Parse(requestJson!);
        var prompt = payload.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        Assert.Contains("Never include paragraph IDs, UUIDs", prompt);
        Assert.Contains("validated source links separately", prompt);
    }

    [Fact]
    public async Task SendsStrictSchemaLimitsAndConfiguredReasoningEffort()
    {
        string? requestJson = null;
        var handler = new RecordingHandler(async request =>
        {
            requestJson = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"choices":[{"finish_reason":"stop","message":{"content":"{\"status\":\"explained\"}"}}],"usage":{"prompt_tokens":31,"completion_tokens":17,"total_tokens":48}}
                    """, Encoding.UTF8, "application/json")
            };
        });
        var options = Options.Create(new AiOptions
        {
            ChatCompletionsEndpoint = "https://example.invalid/v1/chat/completions",
            ApiKey = "not-a-real-key",
            Model = "test-model",
            ProviderLabel = "test-provider",
            ReasoningEffort = "none",
            MaxOutputTokens = 450
        });
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), options, NullLogger<OpenAiCompatibleAiClient>.Instance);

        var result = await client.CompleteStructuredAsync("vocabulary_explanation", new { selectedText = "synthetic" }, CancellationToken.None);

        Assert.Equal("{\"status\":\"explained\"}", result);
        using var payload = JsonDocument.Parse(requestJson!);
        Assert.Equal("test-model", payload.RootElement.GetProperty("model").GetString());
        Assert.Equal("none", payload.RootElement.GetProperty("reasoning_effort").GetString());
        Assert.Equal(450, payload.RootElement.GetProperty("max_completion_tokens").GetInt32());
        var systemPrompt = payload.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        Assert.Contains("Every sentence must naturally use the selected word or phrase", systemPrompt);
        Assert.Contains("Never replace the target with a synonym", systemPrompt);
        Assert.Contains("Avoid circular definitions", systemPrompt);
        Assert.Contains("as if", systemPrompt);
        Assert.Contains("must not become an established fact", systemPrompt);
        var format = payload.RootElement.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.True(format.GetProperty("json_schema").GetProperty("strict").GetBoolean());
        Assert.False(format.GetProperty("json_schema").GetProperty("schema").GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task Chapter_review_uses_the_same_normalized_model_endpoint_and_reasoning_with_its_aggregate_budget_and_schema()
    {
        var requests = new List<(Uri? Uri, string Json)>();
        var handler = new RecordingHandler(async request =>
        {
            requests.Add((request.RequestUri, await request.Content!.ReadAsStringAsync()));
            return Success("{}");
        });
        var logger = new RecordingLogger<OpenAiCompatibleAiClient>();
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(new AiOptions
        {
            ChatCompletionsEndpoint = "https://example.invalid/v1/chat/completions",
            ApiKey = "not-a-real-key",
            Model = "  gpt-6-luna ",
            ProviderLabel = "test-provider",
            ReasoningEffort = " none ",
            MaxOutputTokens = 450
        }), logger);

        await client.CompleteStructuredAsync("vocabulary_explanation", new { selectedText = "synthetic" }, TestContext.Current.CancellationToken);
        await client.CompleteStructuredAsync("chapter_review_generation", new { sectionTitle = "Synthetic", paragraphs = Array.Empty<object>() }, TestContext.Current.CancellationToken);
        await client.CompleteStructuredAsync("chapter_review_assessment", new { answer = "Synthetic" }, TestContext.Current.CancellationToken);

        Assert.Equal(3, requests.Count);
        Assert.All(requests, item => Assert.Equal("https://example.invalid/v1/chat/completions", item.Uri?.AbsoluteUri));
        using var explain = JsonDocument.Parse(requests[0].Json);
        using var review = JsonDocument.Parse(requests[1].Json);
        using var assessment = JsonDocument.Parse(requests[2].Json);
        Assert.All(new[] { explain, review, assessment }, payload =>
        {
            Assert.Equal("gpt-6-luna", payload.RootElement.GetProperty("model").GetString());
            Assert.Equal("none", payload.RootElement.GetProperty("reasoning_effort").GetString());
        });
        Assert.Equal(450, explain.RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal(4000, review.RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal(1350, assessment.RootElement.GetProperty("max_completion_tokens").GetInt32());

        var generationPrompt = review.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        Assert.Contains("every question to one concise sentence", generationPrompt);
        Assert.Contains("answer guide to at most three concise sentences", generationPrompt);
        var assessmentPrompt = assessment.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        Assert.Contains("Cite only supplied paragraph IDs", assessmentPrompt);
        Assert.Contains("never invent a no-error statement", assessmentPrompt);
        Assert.Contains("Prioritize useful corrections over exhaustive stylistic editing", assessmentPrompt);

        var schema = review.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema");
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "questions", "summaryPrompt", "summaryGuide" }, schema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.True(schema.GetProperty("properties").TryGetProperty("summaryPrompt", out _));
        Assert.True(schema.GetProperty("properties").TryGetProperty("summaryGuide", out _));
        var questions = schema.GetProperty("properties").GetProperty("questions");
        Assert.Equal(3, questions.GetProperty("minItems").GetInt32());
        Assert.Equal(3, questions.GetProperty("maxItems").GetInt32());
        var question = questions.GetProperty("items");
        Assert.False(question.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "prompt", "answerGuide", "sourceParagraphIds" }, question.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(1, question.GetProperty("properties").GetProperty("sourceParagraphIds").GetProperty("minItems").GetInt32());
        var assessmentSchema = assessment.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema");
        Assert.Equal(new[] { "understandingStatus", "understandingFeedback", "grammarFeedback", "spellingCorrections", "grammarCorrections", "unclearWordingSuggestions", "sourceParagraphIds" },
            assessmentSchema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(new[] { "string", "null" }, assessmentSchema.GetProperty("properties").GetProperty("grammarFeedback").GetProperty("type").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(1, assessmentSchema.GetProperty("properties").GetProperty("sourceParagraphIds").GetProperty("minItems").GetInt32());
        Assert.All(logger.Messages, message => Assert.DoesNotContain("model= gpt-6-luna", message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Chapter_review_batch_uses_its_own_bounded_budget_and_reasoning_setting()
    {
        var requests = new List<JsonDocument>();
        var handler = new RecordingHandler(async request =>
        {
            requests.Add(JsonDocument.Parse(await request.Content!.ReadAsStringAsync()));
            return Success("{}");
        });
        var options = new AiOptions
        {
            ChatCompletionsEndpoint = "https://example.invalid/v1/chat/completions",
            ApiKey = "not-a-real-key",
            Model = "gpt-6-luna",
            ReasoningEffort = "medium",
            ChapterReviewAssessmentBatchReasoningEffort = " none ",
            ChapterReviewAssessmentBatchMaxOutputTokens = 6_000
        };
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(options), NullLogger<OpenAiCompatibleAiClient>.Instance);

        await client.CompleteStructuredAsync("chapter_review_assessment_batch", new { responses = Array.Empty<object>() }, TestContext.Current.CancellationToken);
        await client.CompleteStructuredAsync("chapter_review_assessment", new { answer = "Synthetic" }, TestContext.Current.CancellationToken);
        options.ChapterReviewAssessmentBatchMaxOutputTokens = 50_000;
        await client.CompleteStructuredAsync("chapter_review_assessment_batch", new { responses = Array.Empty<object>() }, TestContext.Current.CancellationToken);

        Assert.Equal("none", requests[0].RootElement.GetProperty("reasoning_effort").GetString());
        Assert.Equal(6_000, requests[0].RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal("medium", requests[1].RootElement.GetProperty("reasoning_effort").GetString());
        Assert.Equal(1_350, requests[1].RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal("none", requests[2].RootElement.GetProperty("reasoning_effort").GetString());
        Assert.Equal(8_000, requests[2].RootElement.GetProperty("max_completion_tokens").GetInt32());

        var prompt = requests[0].RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        Assert.Contains("at most two concise sentences", prompt);
        Assert.Contains("at most six of each", prompt);
        Assert.Contains("at most four unclear-wording suggestions", prompt);
        Assert.Contains("never invent a no-error statement", prompt);
        var properties = requests[0].RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema")
            .GetProperty("properties").GetProperty("results").GetProperty("items").GetProperty("properties");
        Assert.Equal(6, properties.GetProperty("spellingCorrections").GetProperty("maxItems").GetInt32());
        Assert.Equal(6, properties.GetProperty("grammarCorrections").GetProperty("maxItems").GetInt32());
        Assert.Equal(4, properties.GetProperty("unclearWordingSuggestions").GetProperty("maxItems").GetInt32());
        Assert.Equal(new[] { "array", "null" }, properties.GetProperty("grammarCorrections").GetProperty("type").EnumerateArray().Select(x => x.GetString()));
        foreach (var request in requests) request.Dispose();
    }

    [Fact]
    public async Task Chapter_review_generation_budget_is_independently_configurable_and_bounded()
    {
        var limits = new List<int>();
        var includedReasoningSettings = new List<bool>();
        var handler = new RecordingHandler(async request =>
        {
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            limits.Add(payload.RootElement.GetProperty("max_completion_tokens").GetInt32());
            includedReasoningSettings.Add(payload.RootElement.TryGetProperty("reasoning_effort", out _));
            return Success("{}");
        });
        var options = new AiOptions
        {
            ChatCompletionsEndpoint = "https://example.invalid/v1/chat/completions",
            ApiKey = "not-a-real-key",
            Model = "gpt-6-luna",
            MaxOutputTokens = 450,
            ChapterReviewGenerationMaxOutputTokens = 6_000
        };
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(options), NullLogger<OpenAiCompatibleAiClient>.Instance);

        await client.CompleteStructuredAsync("chapter_review_generation", new { value = "synthetic" }, TestContext.Current.CancellationToken);
        await client.CompleteStructuredAsync("chapter_review_assessment", new { value = "synthetic" }, TestContext.Current.CancellationToken);
        options.ChapterReviewGenerationMaxOutputTokens = 50_000;
        await client.CompleteStructuredAsync("chapter_review_generation", new { value = "synthetic" }, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { 6_000, 1_350, 8_000 }, limits);
        Assert.All(includedReasoningSettings, Assert.False);
    }

    [Fact]
    public async Task Provider_400_logs_only_allowlisted_error_metadata_and_never_the_raw_message()
    {
        const string secretMessage = "Unsupported value. Secret prompt and book text must never be logged.";
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { error = new { message = secretMessage, type = "invalid_request_error", code = "unsupported_value", param = "response_format.json_schema.schema" } }), Encoding.UTF8, "application/json")
        }));
        var logger = new RecordingLogger<OpenAiCompatibleAiClient>();
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(new AiOptions
        {
            ChatCompletionsEndpoint = "https://example.invalid/v1/chat/completions",
            ApiKey = "not-a-real-key",
            Model = "gpt-6-luna"
        }), logger);

        var error = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteStructuredAsync(
            "chapter_review_generation", new { value = "synthetic" }, TestContext.Current.CancellationToken));

        Assert.Equal("ai_provider_error", error.Code);
        var log = Assert.Single(logger.Messages);
        Assert.Contains("providerErrorType=invalid_request_error", log);
        Assert.Contains("providerErrorCode=unsupported_value", log);
        Assert.Contains("providerErrorParameter=response_format.json_schema.schema", log);
        Assert.DoesNotContain(secretMessage, log, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret prompt", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Provider_error_body_read_failure_does_not_mask_the_provider_http_failure()
    {
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new ThrowingContent()
        }));
        var logger = new RecordingLogger<OpenAiCompatibleAiClient>();
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(new AiOptions
        {
            ChatCompletionsEndpoint = "https://example.invalid/v1/chat/completions",
            ApiKey = "not-a-real-key",
            Model = "gpt-6-luna"
        }), logger);

        var error = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteStructuredAsync(
            "chapter_review_generation", new { value = "synthetic" }, TestContext.Current.CancellationToken));

        Assert.Equal("ai_provider_error", error.Code);
        var log = Assert.Single(logger.Messages);
        Assert.Contains("outcome=http_400", log);
        Assert.DoesNotContain(ThrowingContent.SensitiveError, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Length_finish_reason_is_reported_as_incomplete_without_parsing_or_logging_partial_content()
    {
        const string partial = "{\"questions\":[{\"prompt\":\"SENSITIVE_PARTIAL_TEXT";
        var (client, logger) = ClientFor(new
        {
            choices = new[] { new { finish_reason = "length", message = new { content = partial, refusal = (string?)null } } },
            usage = new { prompt_tokens = 100, completion_tokens = 1350, total_tokens = 1450 }
        });

        var error = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteStructuredAsync(
            "chapter_review_generation", new { value = "synthetic" }, TestContext.Current.CancellationToken));

        Assert.Equal("ai_incomplete_output", error.Code);
        var log = Assert.Single(logger.Messages);
        Assert.Contains("outcome=incomplete", log);
        Assert.Contains("finishReason=length", log);
        Assert.Contains($"contentLength={partial.Length}", log);
        Assert.Contains("refusalPresent=False", log);
        Assert.DoesNotContain(partial, log, StringComparison.Ordinal);
        Assert.DoesNotContain("SENSITIVE_PARTIAL_TEXT", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refusal_is_detected_without_logging_refusal_text()
    {
        const string refusal = "SENSITIVE_REFUSAL_TEXT";
        var (client, logger) = ClientFor(new
        {
            choices = new[] { new { finish_reason = "stop", message = new { content = (string?)null, refusal } } }
        });

        var error = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteStructuredAsync(
            "chapter_review_generation", new { value = "synthetic" }, TestContext.Current.CancellationToken));

        Assert.Equal("ai_refused", error.Code);
        var log = Assert.Single(logger.Messages);
        Assert.Contains("outcome=refused", log);
        Assert.Contains("finishReason=stop", log);
        Assert.Contains("refusalPresent=True", log);
        Assert.DoesNotContain(refusal, log, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("array_content")]
    [InlineData("unexpected_choices")]
    public async Task Empty_content_and_unexpected_shapes_are_safely_reported_as_malformed(string scenario)
    {
        object response = scenario switch
        {
            "empty" => new { choices = (object)new[] { new { finish_reason = "stop", message = new { content = "", refusal = (string?)null } } } },
            "array_content" => new { choices = (object)new[] { new { finish_reason = "stop", message = new { content = new[] { new { type = "text", text = "SENSITIVE_ARRAY_TEXT" } }, refusal = (string?)null } } } },
            "unexpected_choices" => new { choices = (object)new { message = new { content = "SENSITIVE_SHAPE_TEXT" } } },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        var (client, logger) = ClientFor(response);

        var error = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteStructuredAsync(
            "chapter_review_generation", new { value = "synthetic" }, TestContext.Current.CancellationToken));

        Assert.Equal("ai_malformed_output", error.Code);
        var log = Assert.Single(logger.Messages);
        Assert.Contains("outcome=malformed", log);
        Assert.DoesNotContain("SENSITIVE_", log, StringComparison.Ordinal);
        if (scenario == "empty") Assert.Contains("contentLength=0", log);
    }

    [Fact]
    public async Task Invalid_provider_envelope_logs_only_json_position()
    {
        const string invalidEnvelope = "{\"choices\":[SENSITIVE_PROVIDER_BODY";
        var logger = new RecordingLogger<OpenAiCompatibleAiClient>();
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(invalidEnvelope, Encoding.UTF8, "application/json")
        }));
        var client = CreateClient(handler, logger);

        var error = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteStructuredAsync(
            "chapter_review_generation", new { value = "synthetic" }, TestContext.Current.CancellationToken));

        Assert.Equal("ai_malformed_output", error.Code);
        var log = Assert.Single(logger.Messages);
        Assert.Contains("outcome=malformed_envelope", log);
        Assert.Contains("jsonLineNumber=0", log);
        Assert.Contains("jsonBytePosition=", log);
        Assert.DoesNotContain("SENSITIVE_PROVIDER_BODY", log, StringComparison.Ordinal);
    }

    private static HttpResponseMessage Success(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { content } } } }), Encoding.UTF8, "application/json")
    };

    private static (OpenAiCompatibleAiClient Client, RecordingLogger<OpenAiCompatibleAiClient> Logger) ClientFor(object response)
    {
        var logger = new RecordingLogger<OpenAiCompatibleAiClient>();
        var handler = new RecordingHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json")
        }));
        return (CreateClient(handler, logger), logger);
    }

    private static OpenAiCompatibleAiClient CreateClient(HttpMessageHandler handler, ILogger<OpenAiCompatibleAiClient> logger) =>
        new(new HttpClient(handler), Options.Create(new AiOptions
        {
            ChatCompletionsEndpoint = "https://example.invalid/v1/chat/completions",
            ApiKey = "not-a-real-key",
            Model = "gpt-6-luna"
        }), logger);

    private sealed class RecordingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }

    private sealed class ThrowingContent : HttpContent
    {
        public const string SensitiveError = "raw provider body read failure";

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(new HttpRequestException(SensitiveError));

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
