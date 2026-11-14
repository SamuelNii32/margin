namespace Margin.Api.Storage;

public interface IDocumentStorage
{
    Task<string> SaveAsync(Guid ownerId, Guid bookId, Stream content, CancellationToken cancellationToken);
    Task<Stream> OpenReadAsync(string storageKey, CancellationToken cancellationToken);
    Task DeleteIfExistsAsync(string storageKey, CancellationToken cancellationToken);
    string? GetLocalPath(string storageKey);
}

