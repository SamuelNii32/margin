using System.Net.Http.Headers;

namespace Margin.Api.Storage;

public interface IDocumentStorage
{
    Task<string> SaveAsync(Guid ownerId, Guid bookId, Stream content, CancellationToken cancellationToken);
    Task<Stream> OpenReadAsync(string storageKey, CancellationToken cancellationToken);
    Task<DocumentReadResponse> OpenReadResponseAsync(string storageKey, RangeHeaderValue? range, CancellationToken cancellationToken);
    Task DeleteIfExistsAsync(string storageKey, CancellationToken cancellationToken);
    string? GetLocalPath(string storageKey);
}

public sealed class DocumentReadResponse(
    int statusCode,
    Stream content,
    long? contentLength,
    string? contentRange,
    string? entityTag,
    DateTimeOffset? lastModified,
    bool acceptsRanges,
    IDisposable? owner = null) : IAsyncDisposable
{
    private int disposed;
    public int StatusCode { get; } = statusCode;
    public Stream Content { get; } = content;
    public long? ContentLength { get; } = contentLength;
    public string? ContentRange { get; } = contentRange;
    public string? EntityTag { get; } = entityTag;
    public DateTimeOffset? LastModified { get; } = lastModified;
    public bool AcceptsRanges { get; } = acceptsRanges;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { await Content.DisposeAsync(); }
        finally { owner?.Dispose(); }
    }
}

public sealed class DocumentStorageReadException(string message, int? upstreamStatusCode = null) : Exception(message)
{
    public int? UpstreamStatusCode { get; } = upstreamStatusCode;
    public bool IsTransient => UpstreamStatusCode is 408 or 425 or 429 or 500 or 502 or 503 or 504;
}
