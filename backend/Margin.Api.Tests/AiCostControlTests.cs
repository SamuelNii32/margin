using System.Net;
using System.Text;
using System.Text.Json;
using Margin.Api.Ai;
using Margin.Api.Configuration;
using Margin.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Margin.Api.Tests;

public sealed class AiCostControlTests
{
    [Fact]
    public async Task Database_daily_cap_survives_new_budget_instances()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddDbContext<MarginDbContext>(options => options.UseSqlite(connection));
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<MarginDbContext>().Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        var configured = Options.Create(new AiOptions { DailyCallLimit = 2 });

        var first = new DatabaseAiCallBudget(provider.GetRequiredService<IServiceScopeFactory>(), configured, TimeProvider.System);
        Assert.True(await first.TryReserveAsync(TestContext.Current.CancellationToken));
        Assert.True(await first.TryReserveAsync(TestContext.Current.CancellationToken));
        var afterRestart = new DatabaseAiCallBudget(provider.GetRequiredService<IServiceScopeFactory>(), configured, TimeProvider.System);
        Assert.False(await afterRestart.TryReserveAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Daily_cap_rejects_before_a_third_provider_call()
    {
        var provider = new CountingAiClient();
        var budget = new CountingBudget(2);
        var client = new GuardedAiClient(provider, budget, Options.Create(new AiOptions { DailyCallLimit = 2 }));

        await client.CompleteStructuredAsync("vocabulary_explanation", new { value = "one" }, TestContext.Current.CancellationToken);
        await client.CompleteStructuredAsync("vocabulary_quiz_generation", new { value = "two" }, TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteStructuredAsync(
            "chapter_review_generation", new { value = "three" }, TestContext.Current.CancellationToken));

        Assert.Equal("ai_daily_cap_reached", error.Code);
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task Oversized_input_is_rejected_before_budget_or_provider()
    {
        var provider = new CountingAiClient();
        var budget = new CountingBudget(5);
        var client = new GuardedAiClient(provider, budget, Options.Create(new AiOptions { MaxInputCharacters = 1_000 }));

        var error = await Assert.ThrowsAsync<AiProviderException>(() => client.CompleteStructuredAsync(
            "chapter_review_generation", new { text = new string('x', 1_100) }, TestContext.Current.CancellationToken));

        Assert.Equal("ai_input_too_large", error.Code);
        Assert.Equal(0, budget.Reservations);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task Shared_timeout_makes_one_call_and_never_retries_it()
    {
        var provider = new CountingAiClient(delayForever: true);
        var client = new GuardedAiClient(provider, new CountingBudget(5), Options.Create(new AiOptions { TimeoutSeconds = 5 }));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CompleteStructuredAsync(
            "chapter_review_assessment", new { value = "bounded" }, cancellation.Token));

        Assert.Equal(1, provider.Calls);
    }

    [Theory]
    [InlineData("chapter_review_generation", 25, 120, 120)]
    [InlineData("chapter_review_generation", 25, 10, 30)]
    [InlineData("chapter_review_generation", 25, 600, 300)]
    [InlineData("chapter_review_assessment", 25, 180, 25)]
    [InlineData("vocabulary_explanation", 4, 180, 5)]
    [InlineData("vocabulary_quiz_generation", 120, 180, 90)]
    public void Chapter_generation_has_an_independent_bounded_timeout_while_other_operations_keep_the_shared_timeout(
        string operation, int sharedSeconds, int generationSeconds, int expectedSeconds)
    {
        var options = new AiOptions
        {
            TimeoutSeconds = sharedSeconds,
            ChapterReviewGenerationTimeoutSeconds = generationSeconds
        };

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), GuardedAiClient.ResolveTimeout(options, operation));
    }

    [Theory]
    [InlineData(10, 30)]
    [InlineData(120, 120)]
    [InlineData(600, 300)]
    public void Chapter_review_batch_has_its_own_bounded_timeout(int configured, int expected)
    {
        var options = new AiOptions { TimeoutSeconds = 5, ChapterReviewAssessmentBatchTimeoutSeconds = configured };
        Assert.Equal(TimeSpan.FromSeconds(expected), GuardedAiClient.ResolveTimeout(options, "chapter_review_assessment_batch"));
        Assert.Equal(TimeSpan.FromSeconds(5), GuardedAiClient.ResolveTimeout(options, "chapter_review_assessment"));
    }

    [Theory]
    [InlineData(5, 15)]
    [InlineData(60, 60)]
    [InlineData(300, 120)]
    public void Feedback_explanation_has_its_own_bounded_timeout(int configured, int expected)
    {
        var options = new AiOptions { TimeoutSeconds = 5, ChapterReviewFeedbackExplanationTimeoutSeconds = configured };
        Assert.Equal(TimeSpan.FromSeconds(expected), GuardedAiClient.ResolveTimeout(options, "chapter_review_feedback_explanation"));
        Assert.Equal(TimeSpan.FromSeconds(5), GuardedAiClient.ResolveTimeout(options, "chapter_review_assessment"));
    }

    [Fact]
    public async Task Caller_cancellation_during_chapter_generation_makes_one_call_and_is_not_retried()
    {
        var provider = new CountingAiClient(delayForever: true);
        var budget = new CountingBudget(5);
        var client = new GuardedAiClient(provider, budget, Options.Create(new AiOptions
        {
            TimeoutSeconds = 5,
            ChapterReviewGenerationTimeoutSeconds = 120
        }));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CompleteStructuredAsync(
            "chapter_review_generation", new { value = "bounded" }, cancellation.Token));

        Assert.Equal(1, provider.Calls);
        Assert.Equal(1, budget.Reservations);
    }

    [Theory]
    [InlineData("vocabulary_explanation", 450)]
    [InlineData("vocabulary_written_assessment", 450)]
    [InlineData("vocabulary_written_assessment_batch", 800)]
    [InlineData("vocabulary_quiz_generation", 1800)]
    [InlineData("chapter_review_generation", 4000)]
    [InlineData("chapter_review_assessment_batch", 6000)]
    [InlineData("chapter_review_assessment", 1350)]
    public async Task Every_operation_sends_a_bounded_output_limit_and_sanitized_usage_log(string operation, int expectedLimit)
    {
        string? requestJson = null;
        var handler = new RecordingHandler(async request =>
        {
            requestJson = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}],"usage":{"prompt_tokens":31,"completion_tokens":17,"total_tokens":48}}""", Encoding.UTF8, "application/json")
            };
        });
        var logger = new CapturingLogger<OpenAiCompatibleAiClient>();
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(new AiOptions
        {
            ChatCompletionsEndpoint = "https://example.invalid/v1/chat/completions",
            ApiKey = "secret-key-must-not-be-logged",
            Model = "bounded-model",
            ProviderLabel = "test-provider",
            MaxOutputTokens = 450
        }), logger, new AiCallCounter());

        await client.CompleteStructuredAsync(operation, new { text = "private book text or learner answer" }, TestContext.Current.CancellationToken);

        using var payload = JsonDocument.Parse(requestJson!);
        Assert.Equal(expectedLimit, payload.RootElement.GetProperty("max_completion_tokens").GetInt32());
        var log = Assert.Single(logger.Messages);
        Assert.Contains($"operation={operation}", log);
        Assert.Contains("model=bounded-model", log);
        Assert.Contains("operationCallCount=1", log);
        Assert.Contains("inputTokens=31", log);
        Assert.Contains("outputTokens=17", log);
        Assert.DoesNotContain("secret-key", log);
        Assert.DoesNotContain("private book text", log);
        Assert.DoesNotContain("learner answer", log);
    }

    [Fact]
    public async Task Ten_response_written_batch_gets_an_aggregate_output_budget()
    {
        string? requestJson = null;
        var handler = new RecordingHandler(async request =>
        {
            requestJson = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}]}""", Encoding.UTF8, "application/json")
            };
        });
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(new AiOptions
        {
            ChatCompletionsEndpoint = "https://example.invalid/v1/chat/completions", ApiKey = "placeholder",
            Model = "bounded-model", MaxOutputTokens = 450
        }), new CapturingLogger<OpenAiCompatibleAiClient>(), new AiCallCounter());

        await client.CompleteStructuredAsync("vocabulary_written_assessment_batch",
            new { Responses = Enumerable.Range(0, 10).Select(index => new { ItemId = Guid.NewGuid(), MeaningAnswer = $"meaning {index}" }).ToArray() },
            TestContext.Current.CancellationToken);

        using var payload = JsonDocument.Parse(requestJson!);
        Assert.Equal(4500, payload.RootElement.GetProperty("max_completion_tokens").GetInt32());
    }

    [Fact]
    public async Task Chapter_generation_schema_requires_canonical_request_local_source_labels()
    {
        string? requestJson = null;
        var handler = new RecordingHandler(async request =>
        {
            requestJson = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"finish_reason":"stop","message":{"content":"{}"}}]}""", Encoding.UTF8, "application/json")
            };
        });
        var client = new OpenAiCompatibleAiClient(new HttpClient(handler), Options.Create(new AiOptions
        {
            ChatCompletionsEndpoint = "https://example.invalid/v1/chat/completions", ApiKey = "placeholder", Model = "bounded-model"
        }), new CapturingLogger<OpenAiCompatibleAiClient>(), new AiCallCounter());

        await client.CompleteStructuredAsync("chapter_review_generation", new { paragraphs = new[] { new { id = "p1", text = "fixture" } } }, TestContext.Current.CancellationToken);

        using var payload = JsonDocument.Parse(requestJson!);
        var pattern = payload.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema")
            .GetProperty("properties").GetProperty("questions").GetProperty("items").GetProperty("properties")
            .GetProperty("sourceParagraphIds").GetProperty("items").GetProperty("pattern").GetString();
        Assert.Equal("^p[1-9][0-9]*$", pattern);
    }

    private sealed class CountingBudget(int limit) : IAiCallBudget
    {
        public int Reservations { get; private set; }
        public Task<bool> TryReserveAsync(CancellationToken cancellationToken) => Task.FromResult(++Reservations <= limit);
    }

    private sealed class CountingAiClient(bool delayForever = false) : IAiClient
    {
        public int Calls { get; private set; }
        public bool IsConfigured => true;
        public string ProviderLabel => "counting-test";
        public string Model => "fixture";
        public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
        {
            Calls++;
            if (delayForever) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return "{}";
        }
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
