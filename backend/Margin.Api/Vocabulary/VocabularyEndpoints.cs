using Margin.Api.Ai;
using Margin.Api.Identity;

namespace Margin.Api.Vocabulary;

public static class VocabularyEndpoints
{
    public static IEndpointRouteBuilder MapVocabularyEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/books/{bookId:guid}");
        group.MapPost("/vocabulary-explanations", Explain);
        group.MapGet("/vocabulary-explanations/{lookupId:guid}", Status);
        group.MapPost("/vocabulary-explanations/{lookupId:guid}/retry", RetryGeneration);
        group.MapPost("/vocabulary-explanations/retry-save", RetrySave);
        group.MapGet("/vocabulary-notes", List);
        group.MapDelete("/vocabulary-notes/{noteId:guid}", Delete);
        return endpoints;
    }

    private static async Task<IResult> Explain(Guid bookId, ExplainVocabularyRequest request, VocabularyService service, ICurrentUser user, CancellationToken cancellationToken)
    {
        try { return Results.Ok(await service.ExplainAsync(user.UserId, bookId, request, cancellationToken)); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message, code = "invalid_selection" }); }
        catch (VocabularyProviderUnavailableException exception)
        { return Results.Json(new { error = exception.Message, code = exception.Code, originalSentence = exception.OriginalSentence, sourcePage = exception.SourcePage }, statusCode: StatusCodes.Status503ServiceUnavailable); }
    }

    private static async Task<IResult> Status(Guid bookId, Guid lookupId, VocabularyService service, ICurrentUser user, CancellationToken cancellationToken)
    {
        var result = await service.GetStatusAsync(user.UserId, bookId, lookupId, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> RetryGeneration(Guid bookId, Guid lookupId, VocabularyService service, ICurrentUser user, CancellationToken cancellationToken)
    {
        try
        {
            var result = await service.RetryGenerationAsync(user.UserId, bookId, lookupId, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }
        catch (VocabularyProviderUnavailableException exception)
        { return Results.Json(new { error = exception.Message, code = exception.Code, originalSentence = exception.OriginalSentence, sourcePage = exception.SourcePage }, statusCode: StatusCodes.Status503ServiceUnavailable); }
    }

    private static async Task<IResult> RetrySave(Guid bookId, RetrySaveVocabularyRequest request, VocabularyService service, ICurrentUser user, CancellationToken cancellationToken)
    {
        try
        {
            var result = await service.RetrySaveAsync(user.UserId, bookId, request.RecoveryToken, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        }
        catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message, code = "invalid_recovery_token" }); }
    }

    private static async Task<IResult> List(Guid bookId, VocabularyService service, ICurrentUser user, CancellationToken cancellationToken)
    {
        var notes = await service.ListAsync(user.UserId, bookId, cancellationToken);
        return notes is null ? Results.NotFound() : Results.Ok(notes);
    }

    private static async Task<IResult> Delete(Guid bookId, Guid noteId, VocabularyService service, ICurrentUser user, CancellationToken cancellationToken) =>
        await service.DeleteAsync(user.UserId, bookId, noteId, cancellationToken) == 0 ? Results.NotFound() : Results.NoContent();
}
