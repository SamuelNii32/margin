using Margin.Api.Storage;

namespace Margin.Api.Books;

internal sealed class PrivatePdfResult(DocumentReadResponse source) : IResult
{
    private const int CopyBufferBytes = 64 * 1024;

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        await using (source)
        {
            var response = httpContext.Response;
            response.StatusCode = source.StatusCode;
            response.ContentType = "application/pdf";
            response.Headers.AcceptRanges = "bytes";
            if (source.ContentLength.HasValue) response.ContentLength = source.ContentLength;
            if (!string.IsNullOrWhiteSpace(source.ContentRange)) response.Headers.ContentRange = source.ContentRange;
            if (!string.IsNullOrWhiteSpace(source.EntityTag)) response.Headers.ETag = source.EntityTag;
            if (source.LastModified.HasValue) response.Headers.LastModified = source.LastModified.Value.ToString("R");
            if (source.StatusCode == StatusCodes.Status416RangeNotSatisfiable) return;

            try
            {
                if (source.ContentLength.HasValue)
                    await CopyExactlyAsync(source.Content, response.Body, source.ContentLength.Value, httpContext.RequestAborted);
                else
                    await source.Content.CopyToAsync(response.Body, CopyBufferBytes, httpContext.RequestAborted);
            }
            catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
            {
                // A disconnected client must close the upstream response without an automatic retry.
            }
        }
    }

    private static async Task CopyExactlyAsync(Stream input, Stream output, long length, CancellationToken cancellationToken)
    {
        var buffer = new byte[CopyBufferBytes];
        var remaining = length;
        while (remaining > 0)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken);
            if (read == 0) throw new IOException("The private PDF storage response ended before the declared content length.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            remaining -= read;
        }
    }
}
