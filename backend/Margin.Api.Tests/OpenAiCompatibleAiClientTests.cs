using System.Net;
using System.Text;
using System.Text.Json;
using Margin.Api.Ai;
using Margin.Api.Configuration;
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

    private sealed class RecordingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
