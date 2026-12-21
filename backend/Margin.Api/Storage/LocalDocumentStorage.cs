using Margin.Api.Configuration;
using Microsoft.Extensions.Options;
using System.Net.Http.Headers;

namespace Margin.Api.Storage;

public sealed class LocalDocumentStorage(IHostEnvironment environment, IOptions<DocumentStorageOptions> options) : IDocumentStorage
{
    private readonly string root = Path.GetFullPath(Path.Combine(environment.ContentRootPath, options.Value.LocalRoot));

    public async Task<string> SaveAsync(Guid ownerId, Guid bookId, Stream content, CancellationToken cancellationToken)
    {
        var key = Path.Combine(ownerId.ToString("N"), $"{bookId:N}.pdf").Replace('\\', '/');
        var destination = Resolve(key);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        await content.CopyToAsync(file, cancellationToken);
        return key;
    }

    public Task<Stream> OpenReadAsync(string storageKey, CancellationToken cancellationToken)
    {
        Stream stream = new FileStream(Resolve(storageKey), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        return Task.FromResult(stream);
    }

    public Task<DocumentReadResponse> OpenReadResponseAsync(string storageKey, RangeHeaderValue? range, CancellationToken cancellationToken) =>
        throw new NotSupportedException("Local PDF responses use ASP.NET file range processing.");

    public Task DeleteIfExistsAsync(string storageKey, CancellationToken cancellationToken)
    {
        var path = Resolve(storageKey);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    public string? GetLocalPath(string storageKey) => Resolve(storageKey);

    private string Resolve(string storageKey)
    {
        var path = Path.GetFullPath(Path.Combine(root, storageKey.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid document storage key.");
        return path;
    }
}
