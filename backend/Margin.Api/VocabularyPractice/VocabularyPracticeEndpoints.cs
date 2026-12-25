using Margin.Api.Identity;

namespace Margin.Api.VocabularyPractice;

public static class VocabularyPracticeEndpoints
{
    public static IEndpointRouteBuilder MapVocabularyPracticeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/books/{bookId:guid}/vocabulary-practice");
        group.MapPost("/eligibility", Eligibility);
        group.MapPost("/sessions", Start);
        group.MapPost("/sessions/replace", Replace);
        group.MapGet("/sessions/{sessionId:guid}", Get);
        group.MapPost("/sessions/{sessionId:guid}/quiz/retry", RetryQuiz);
        group.MapPost("/quiz/retry-save", RetryQuizSave);
        group.MapPut("/sessions/{sessionId:guid}/items/{itemId:guid}/recognition", Submit);
        group.MapPost("/sessions/{sessionId:guid}/written", StartWritten);
        group.MapPut("/sessions/{sessionId:guid}/items/{itemId:guid}/written", SubmitWritten);
        group.MapPost("/sessions/{sessionId:guid}/written/batch", SubmitWrittenBatch);
        group.MapPut("/sessions/{sessionId:guid}/items/{itemId:guid}/written/skip", SkipWritten);
        group.MapPost("/written/retry-save", RetryWrittenSave);
        group.MapPost("/written/batch/retry-save", RetryWrittenBatchSave);
        return endpoints;
    }
    private static async Task<IResult> Eligibility(Guid bookId, PracticeScopeRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.GetEligibilityAsync(user.UserId, bookId, request, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message, code = "invalid_practice_scope" }); } }
    private static async Task<IResult> Start(Guid bookId, StartPracticeRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.StartAsync(user.UserId, bookId, request, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message, code = "insufficient_vocabulary" }); } }
    private static async Task<IResult> Replace(Guid bookId, ReplacePracticeRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.ReplaceAsync(user.UserId, bookId, request, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message, code = "practice_replacement_conflict" }); } }
    private static async Task<IResult> Get(Guid bookId, Guid sessionId, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { var result = await service.GetAsync(user.UserId, bookId, sessionId, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
    private static async Task<IResult> RetryQuiz(Guid bookId, Guid sessionId, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.RetryQuizAsync(user.UserId, bookId, sessionId, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message, code = "quiz_generation_pending" }); } }
    private static async Task<IResult> RetryQuizSave(Guid bookId, RetryQuizSaveRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.RetryQuizSaveAsync(user.UserId, bookId, request.RecoveryToken, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); } }
    private static async Task<IResult> Submit(Guid bookId, Guid sessionId, Guid itemId, SubmitRecognitionRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.SubmitAsync(user.UserId, bookId, sessionId, itemId, request, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); } }
    private static async Task<IResult> StartWritten(Guid bookId, Guid sessionId, StartWrittenRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.StartWrittenAsync(user.UserId, bookId, sessionId, request, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message, code = "recognition_incomplete" }); } }
    private static async Task<IResult> SubmitWritten(Guid bookId, Guid sessionId, Guid itemId, SubmitWrittenRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.SubmitWrittenAsync(user.UserId, bookId, sessionId, itemId, request, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message, code = "assessment_pending" }); } }
    private static async Task<IResult> SubmitWrittenBatch(Guid bookId, Guid sessionId, SubmitWrittenBatchRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.SubmitWrittenBatchAsync(user.UserId, bookId, sessionId, request, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message, code = "written_batch_pending" }); } }
    private static async Task<IResult> SkipWritten(Guid bookId, Guid sessionId, Guid itemId, SkipWrittenRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.SkipWrittenAsync(user.UserId, bookId, sessionId, itemId, request, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); } }
    private static async Task<IResult> RetryWrittenSave(Guid bookId, RetryWrittenSaveRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.RetryWrittenSaveAsync(user.UserId, bookId, request.RecoveryToken, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); } }
    private static async Task<IResult> RetryWrittenBatchSave(Guid bookId, RetryWrittenBatchSaveRequest request, VocabularyPracticeService service, ICurrentUser user, CancellationToken ct)
    { try { var result = await service.RetryWrittenBatchSaveAsync(user.UserId, bookId, request.RecoveryToken, ct); return result is null ? Results.NotFound() : Results.Ok(result); }
      catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
      catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); } }
}
