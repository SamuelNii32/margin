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
                    {"choices":[{"message":{"content":"{\"status\":\"explained\"}"}}],"usage":{"prompt_tokens":31,"completion_tokens":17,"total_tokens":48}}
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

        Assert.Equal(2, requests.Count);
        Assert.All(requests, item => Assert.Equal("https://example.invalid/v1/chat/completions", item.Uri?.AbsoluteUri));
        using var explain = JsonDocument.Parse(requests[0].Json);
        using var review = JsonDocument.Parse(requests[1].Json);
        Assert.All(new[] { explain, review }, payload =>
        {
            Assert.Equal("gpt-6-luna", payload.RootElement.GetProperty("model").GetString());
            Assert.Equal("none", payload.RootElement.GetProperty("reasoning_effort").GetString());
        });
        Assert.Equal(450, explain.RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.Equal(1350, review.RootElement.GetProperty("max_completion_tokens").GetInt32());

        var schema = review.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema");
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        var questions = schema.GetProperty("properties").GetProperty("questions");
        Assert.Equal(3, questions.GetProperty("minItems").GetInt32());
        Assert.Equal(3, questions.GetProperty("maxItems").GetInt32());
        var question = questions.GetProperty("items");
        Assert.False(question.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(new[] { "prompt", "answerGuide", "sourceParagraphIds" }, question.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(1, question.GetProperty("properties").GetProperty("sourceParagraphIds").GetProperty("minItems").GetInt32());
        Assert.All(logger.Messages, message => Assert.DoesNotContain("model= gpt-6-luna", message, StringComparison.Ordinal));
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

    private static HttpResponseMessage Success(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } }), Encoding.UTF8, "application/json")
    };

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
