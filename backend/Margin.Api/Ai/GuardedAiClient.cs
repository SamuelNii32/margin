using System.Collections.Concurrent;
using System.Text.Json;
using Margin.Api.Configuration;
using Margin.Api.Data;
using Margin.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Margin.Api.Ai;

public interface IAiCallBudget
{
    Task<bool> TryReserveAsync(CancellationToken cancellationToken);
}

public sealed class DatabaseAiCallBudget(
    IServiceScopeFactory scopeFactory,
    IOptions<AiOptions> configured,
    TimeProvider clock) : IAiCallBudget
{
    private readonly int dailyLimit = Math.Clamp(configured.Value.DailyCallLimit, 1, 100_000);

    public async Task<bool> TryReserveAsync(CancellationToken cancellationToken)
    {
        var date = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            var now = clock.GetUtcNow();
            var updated = await db.AiDailyCallUsages
                .Where(x => x.DateUtc == date && x.CallCount < dailyLimit)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.CallCount, x => x.CallCount + 1)
                    .SetProperty(x => x.UpdatedAt, now), cancellationToken);
            if (updated == 1) return true;
            if (await db.AiDailyCallUsages.AsNoTracking().AnyAsync(x => x.DateUtc == date, cancellationToken)) return false;

            db.AiDailyCallUsages.Add(new AiDailyCallUsage { DateUtc = date, CallCount = 1, UpdatedAt = now });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateException) when (attempt < 2)
            {
                // Another request created today's row. Retry the atomic increment.
            }
        }
        throw new InvalidOperationException("The daily AI call counter could not be updated safely.");
    }
}

public sealed class GuardedAiClient(
    IAiClient inner,
    IAiCallBudget budget,
    IOptions<AiOptions> configured) : IAiClient
{
    private readonly AiOptions options = configured.Value;

    public bool IsConfigured => inner.IsConfigured;
    public string ProviderLabel => inner.ProviderLabel;
    public string Model => inner.Model;

    public async Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken)
    {
        if (!inner.IsConfigured)
            return await inner.CompleteStructuredAsync(operation, input, cancellationToken);

        var serializedLength = JsonSerializer.Serialize(input).Length;
        var maximum = Math.Clamp(options.MaxInputCharacters, 1_000, 500_000);
        if (serializedLength > maximum)
            throw new AiProviderException("ai_input_too_large", "This request is too large for one AI operation. Use a smaller reading section.");

        if (!await budget.TryReserveAsync(cancellationToken))
            throw new AiProviderException("ai_daily_cap_reached", "Margin's daily AI limit has been reached. Saved work and reading remain available; try again tomorrow.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ResolveTimeout(options, operation));
        try
        {
            return await inner.CompleteStructuredAsync(operation, input, timeout.Token);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new AiProviderException("ai_timeout", "The AI request took too long. The provider may still have received it.", true, exception);
        }
    }

    internal static TimeSpan ResolveTimeout(AiOptions options, string operation) =>
        TimeSpan.FromSeconds(string.Equals(operation, "chapter_review_generation", StringComparison.Ordinal)
            ? Math.Clamp(options.ChapterReviewGenerationTimeoutSeconds, 30, 300)
            : string.Equals(operation, "chapter_review_assessment_batch", StringComparison.Ordinal)
                ? Math.Clamp(options.ChapterReviewAssessmentBatchTimeoutSeconds, 30, 300)
                : string.Equals(operation, "chapter_review_feedback_explanation", StringComparison.Ordinal)
                    ? Math.Clamp(options.ChapterReviewFeedbackExplanationTimeoutSeconds, 15, 120)
                : Math.Clamp(options.TimeoutSeconds, 5, 90));
}

public sealed class AiCallCounter
{
    private long total;
    private readonly ConcurrentDictionary<string, long> operations = new(StringComparer.Ordinal);

    public (long Operation, long Total) Next(string operation) =>
        (operations.AddOrUpdate(operation, 1, static (_, current) => current + 1), Interlocked.Increment(ref total));
}
