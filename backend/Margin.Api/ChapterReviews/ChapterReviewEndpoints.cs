using Margin.Api.Ai;
using Margin.Api.Data;
using Margin.Api.Identity;
using Microsoft.EntityFrameworkCore;

namespace Margin.Api.ChapterReviews;

public static class ChapterReviewEndpoints
{
    public static IEndpointRouteBuilder MapChapterReviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/books/{bookId:guid}/chapters/{chapterId:guid}/review");
        group.AddEndpointFilter(async (context, next) =>
        {
            var route = context.HttpContext.Request.RouteValues;
            if (!Guid.TryParse(route["reviewId"]?.ToString(), out var reviewId)) return await next(context);
            if (!Guid.TryParse(route["bookId"]?.ToString(), out var bookId)
                || !Guid.TryParse(route["chapterId"]?.ToString(), out var chapterId)) return Results.NotFound();
            var services = context.HttpContext.RequestServices;
            var user = services.GetRequiredService<ICurrentUser>();
            var db = services.GetRequiredService<MarginDbContext>();
            var belongs = await db.ChapterReviews.AsNoTracking().AnyAsync(review => review.Id == reviewId
                && review.OwnerId == user.UserId && review.BookId == bookId && review.ChapterSnapshotId == chapterId,
                context.HttpContext.RequestAborted);
            return belongs ? await next(context) : Results.NotFound();
        });
        group.MapPost("/start", Start);
        group.MapGet("/{reviewId:guid}", Get);
        group.MapPost("/{reviewId:guid}/retry", Retry);
        group.MapPost("/{reviewId:guid}/retry-save", RetrySave);
        group.MapPut("/{reviewId:guid}/questions/{questionId:guid}/draft", DraftQuestion);
        group.MapPost("/{reviewId:guid}/questions/{questionId:guid}/submit", SubmitQuestion);
        group.MapPut("/{reviewId:guid}/summary/draft", DraftSummary);
        group.MapPost("/{reviewId:guid}/summary/submit", SubmitSummary);
        group.MapPost("/{reviewId:guid}/submit", SubmitBatch);
        group.MapPost("/{reviewId:guid}/retry-batch-save", RetryBatchSave);
        group.MapPost("/{reviewId:guid}/questions/{questionId:guid}/explain-feedback", ExplainQuestionFeedback);
        group.MapPost("/{reviewId:guid}/summary/explain-feedback", ExplainSummaryFeedback);
        group.MapPost("/{reviewId:guid}/continue-anyway", ContinueAnyway);
        return endpoints;
    }

    private static async Task<IResult> Start(Guid bookId, Guid chapterId, StartChapterReviewRequest request, ChapterReviewService service, ICurrentUser user, CancellationToken ct)
    {
        try { return ToResult(await service.StartAsync(user.UserId, bookId, chapterId, request.RequestId, ct)); }
        catch (ChapterReviewTooLargeException ex) { return Results.Json(new { code = "review_section_too_large", error = ex.Message }, statusCode: StatusCodes.Status413PayloadTooLarge); }
    }

    private static async Task<IResult> Get(Guid bookId, Guid chapterId, Guid reviewId, ChapterReviewService service, ICurrentUser user, CancellationToken ct)
        => ToResult(await service.GetAsync(user.UserId, bookId, reviewId, ct));

    private static async Task<IResult> Retry(Guid bookId, Guid chapterId, Guid reviewId, StartChapterReviewRequest request, ChapterReviewService service, ICurrentUser user, CancellationToken ct)
    {
        try { return ToResult(await service.RetryGenerationAsync(user.UserId, bookId, reviewId, request.RequestId, ct)); }
        catch (ArgumentException ex) { return Results.BadRequest(new { code = "review_retry_mismatch", error = ex.Message }); }
    }

    private static async Task<IResult> RetrySave(Guid bookId, Guid chapterId, Guid reviewId, RetryChapterReviewSaveRequest request, ChapterReviewService service, ICurrentUser user, CancellationToken ct)
    {
        try { return ToResult(await service.RetryGenerationSaveAsync(user.UserId, bookId, reviewId, request.RecoveryToken, ct)); }
        catch (ArgumentException ex) { return Results.BadRequest(new { code = "invalid_recovery_token", error = ex.Message }); }
    }

    private static async Task<IResult> DraftQuestion(Guid bookId, Guid chapterId, Guid reviewId, Guid questionId, SaveReviewDraftRequest request, ChapterReviewService service, ICurrentUser user, CancellationToken ct)
        => ToResult(await service.SaveQuestionDraftAsync(user.UserId, bookId, reviewId, questionId, request.Text, ct));

    private static async Task<IResult> SubmitQuestion(Guid bookId, Guid chapterId, Guid reviewId, Guid questionId, SubmitReviewAnswerRequest request, ChapterReviewService service, ICurrentUser user, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        try { return ToResult(await service.SubmitQuestionAsync(user.UserId, bookId, reviewId, questionId, request, ct)); }
        catch (ArgumentException ex) { return Results.BadRequest(new { code = "review_answer_required", error = ex.Message }); }
        catch (Exception ex) when (ex is ReviewAssessmentValidationException or InvalidDataException or System.Text.Json.JsonException) { return InvalidAssessmentOutput(ex, loggerFactory, "question"); }
        catch (AiProviderException ex) { return AiFailure(ex); }
    }

    private static async Task<IResult> DraftSummary(Guid bookId, Guid chapterId, Guid reviewId, SaveReviewDraftRequest request, ChapterReviewService service, ICurrentUser user, CancellationToken ct)
        => ToResult(await service.SaveSummaryDraftAsync(user.UserId, bookId, reviewId, request.Text, ct));

    private static async Task<IResult> SubmitSummary(Guid bookId, Guid chapterId, Guid reviewId, SubmitReviewAnswerRequest request, ChapterReviewService service, ICurrentUser user, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        try { return ToResult(await service.SubmitSummaryAsync(user.UserId, bookId, reviewId, request, ct)); }
        catch (ArgumentException ex) { return Results.BadRequest(new { code = "review_answer_required", error = ex.Message }); }
        catch (Exception ex) when (ex is ReviewAssessmentValidationException or InvalidDataException or System.Text.Json.JsonException) { return InvalidAssessmentOutput(ex, loggerFactory, "summary"); }
        catch (AiProviderException ex) { return AiFailure(ex); }
    }

    private static async Task<IResult> SubmitBatch(Guid bookId, Guid chapterId, Guid reviewId, SubmitReviewBatchRequest request, ChapterReviewService service, ICurrentUser user, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        try { return ToResult(await service.SubmitBatchAsync(user.UserId, bookId, reviewId, request, ct)); }
        catch (ArgumentException ex) { return Results.BadRequest(new { code = "review_answer_required", error = ex.Message }); }
        catch (Exception ex) when (ex is ReviewAssessmentValidationException or InvalidDataException or System.Text.Json.JsonException) { return InvalidAssessmentOutput(ex, loggerFactory, "batch"); }
        catch (AiProviderException ex) { return AiFailure(ex); }
    }

    private static async Task<IResult> RetryBatchSave(Guid bookId, Guid chapterId, Guid reviewId, RetryReviewBatchSaveRequest request, ChapterReviewService service, ICurrentUser user, CancellationToken ct)
    { try { return ToResult(await service.RetryBatchSaveAsync(user.UserId, bookId, reviewId, request.RecoveryToken, ct)); } catch (ArgumentException ex) { return Results.BadRequest(new { code = "invalid_recovery_token", error = ex.Message }); } }

    private static async Task<IResult> ExplainQuestionFeedback(Guid bookId, Guid chapterId, Guid reviewId, Guid questionId, ExplainReviewFeedbackRequest request, ChapterReviewService service, ICurrentUser user, CancellationToken ct)
    { try { return ToResult(await service.ExplainQuestionFeedbackAsync(user.UserId, bookId, reviewId, questionId, request.RequestId, ct)); } catch (InvalidDataException ex) { return Results.Json(new { code = "review_explanation_invalid", error = ex.Message }, statusCode: 503); } catch (AiProviderException ex) { return AiFailure(ex); } }

    private static async Task<IResult> ExplainSummaryFeedback(Guid bookId, Guid chapterId, Guid reviewId, ExplainReviewFeedbackRequest request, ChapterReviewService service, ICurrentUser user, CancellationToken ct)
    { try { return ToResult(await service.ExplainSummaryFeedbackAsync(user.UserId, bookId, reviewId, request.RequestId, ct)); } catch (InvalidDataException ex) { return Results.Json(new { code = "review_explanation_invalid", error = ex.Message }, statusCode: 503); } catch (AiProviderException ex) { return AiFailure(ex); } }

    private static async Task<IResult> ContinueAnyway(Guid bookId, Guid chapterId, Guid reviewId, ChapterReviewService service, ICurrentUser user, CancellationToken ct)
        => ToResult(await service.ContinueAnywayAsync(user.UserId, bookId, reviewId, ct));

    private static IResult ToResult<T>(T? value) where T : class => value is null ? Results.NotFound() : Results.Ok(value);
    private static IResult InvalidAssessmentOutput(Exception exception, ILoggerFactory loggerFactory, string itemKind)
    {
        var validationReason = exception switch
        {
            ReviewAssessmentValidationException validation => validation.Reason,
            System.Text.Json.JsonException => "invalid_json",
            InvalidDataException => "unclassified_invalid_data",
            _ => "invalid_assessment_output"
        };
        loggerFactory.CreateLogger("Margin.Api.ChapterReviews.Endpoints").LogWarning(
            "Chapter review assessment output was rejected itemKind={ItemKind} validationReason={ValidationReason} exceptionType={ExceptionType}",
            itemKind, validationReason, exception.GetType().Name);
        return Results.Json(new
        {
            code = "review_invalid_output",
            validationReason,
            error = "The review provider returned feedback Margin could not validate. Your saved writing and any existing feedback are unchanged; retry only when you choose to."
        }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    private static IResult AiFailure(AiProviderException exception) => Results.Json(
        new { code = exception.Code, error = exception.Message },
        statusCode: exception.Code == "ai_daily_cap_reached" ? StatusCodes.Status429TooManyRequests : StatusCodes.Status503ServiceUnavailable);
}
