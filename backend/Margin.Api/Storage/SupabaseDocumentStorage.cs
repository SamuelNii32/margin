using Margin.Api.Configuration;
using Microsoft.Extensions.Options;
using System.Net.Http.Headers;

namespace Margin.Api.Storage;

/// Private Supabase Storage adapter. The service-role key is used only by the API;
/// browser clients receive neither it nor a public bucket URL.
public sealed class SupabaseDocumentStorage(HttpClient http, IOptions<SupabaseStorageOptions> options) : IDocumentStorage
{
    private readonly SupabaseStorageOptions settings = options.Value;

    public async Task<string> SaveAsync(Guid ownerId, Guid bookId, Stream content, CancellationToken cancellationToken)
    {
        var key = $"{ownerId:N}/{bookId:N}.pdf";
        using var request = new HttpRequestMessage(HttpMethod.Post, ObjectUrl(key));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Required(settings.ServiceRoleKey, "SupabaseStorage:ServiceRoleKey"));
        request.Headers.Add("apikey", Required(settings.ServiceRoleKey, "SupabaseStorage:ServiceRoleKey"));
        request.Content = new StreamContent(content);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        request.Headers.Add("x-upsert", "false");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        return key;
    }

    public async Task<Stream> OpenReadAsync(string storageKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ObjectUrl(storageKey));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Required(settings.ServiceRoleKey, "SupabaseStorage:ServiceRoleKey"));
        request.Headers.Add("apikey", Required(settings.ServiceRoleKey, "SupabaseStorage:ServiceRoleKey"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var memory = new MemoryStream();
        await response.Content.CopyToAsync(memory, cancellationToken);
        memory.Position = 0;
        return memory;
    }

    public async Task<DocumentReadResponse> OpenReadResponseAsync(string storageKey, RangeHeaderValue? range, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ObjectUrl(storageKey));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Required(settings.ServiceRoleKey, "SupabaseStorage:ServiceRoleKey"));
        request.Headers.Add("apikey", Required(settings.ServiceRoleKey, "SupabaseStorage:ServiceRoleKey"));
        request.Headers.Range = range;
        HttpResponseMessage? response = null;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var statusCode = (int)response.StatusCode;
            if (statusCode == StatusCodes.Status416RangeNotSatisfiable)
            {
                if (range is null)
                    throw new DocumentStorageReadException("The private PDF storage service returned an unexpected range response.", statusCode);
                ValidateUnsatisfiable(response);
                var unsatisfiable = new DocumentReadResponse(statusCode, Stream.Null, 0,
                    response.Content.Headers.ContentRange!.ToString(), response.Headers.ETag?.ToString(),
                    response.Content.Headers.LastModified, AcceptsByteRanges(response), response);
                response = null;
                return unsatisfiable;
            }
            if (statusCode is not (StatusCodes.Status200OK or StatusCodes.Status206PartialContent))
                throw new DocumentStorageReadException("The private PDF storage request failed.", statusCode);
            if (range is null && statusCode != StatusCodes.Status200OK)
                throw new DocumentStorageReadException("The private PDF storage service returned an unexpected partial response.", statusCode);
            if (range is not null && statusCode != StatusCodes.Status206PartialContent)
                throw new DocumentStorageReadException("The private PDF storage service did not honor the requested byte range.", statusCode);
            if (statusCode == StatusCodes.Status206PartialContent) ValidatePartial(response, range!);

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var result = new DocumentReadResponse(statusCode, stream, response.Content.Headers.ContentLength,
                response.Content.Headers.ContentRange?.ToString(), response.Headers.ETag?.ToString(),
                response.Content.Headers.LastModified, AcceptsByteRanges(response), response);
            response = null;
            return result;
        }
        catch (HttpRequestException exception)
        {
            response?.Dispose();
            throw new DocumentStorageReadException("The private PDF storage request could not be completed.", exception.StatusCode is null ? 503 : (int)exception.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            response?.Dispose();
            throw new DocumentStorageReadException("The private PDF storage request timed out.", StatusCodes.Status503ServiceUnavailable);
        }
        catch
        {
            response?.Dispose();
            throw;
        }
    }

    public async Task DeleteIfExistsAsync(string storageKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, ObjectUrl(storageKey));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Required(settings.ServiceRoleKey, "SupabaseStorage:ServiceRoleKey"));
        request.Headers.Add("apikey", Required(settings.ServiceRoleKey, "SupabaseStorage:ServiceRoleKey"));
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode != System.Net.HttpStatusCode.NotFound) response.EnsureSuccessStatusCode();
    }

    public string? GetLocalPath(string storageKey) => null;

    private string ObjectUrl(string key) => $"{Required(settings.Url, "SupabaseStorage:Url").TrimEnd('/')}/storage/v1/object/{Uri.EscapeDataString(Required(settings.Bucket, "SupabaseStorage:Bucket"))}/{string.Join('/', key.Split('/').Select(Uri.EscapeDataString))}";
    private static string Required(string? value, string name) => string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException($"Missing required setting {name}.") : value;

    private static bool AcceptsByteRanges(HttpResponseMessage response) =>
        response.Headers.AcceptRanges.Any(value => string.Equals(value, "bytes", StringComparison.OrdinalIgnoreCase));

    private static void ValidateUnsatisfiable(HttpResponseMessage response)
    {
        var contentRange = response.Content.Headers.ContentRange;
        if (contentRange is null || !string.Equals(contentRange.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            || contentRange.From.HasValue || contentRange.To.HasValue || !contentRange.Length.HasValue)
            throw new DocumentStorageReadException("The private PDF storage service returned an invalid unsatisfiable-range response.", (int)response.StatusCode);
    }

    private static void ValidatePartial(HttpResponseMessage response, RangeHeaderValue requested)
    {
        var contentRange = response.Content.Headers.ContentRange;
        var item = requested.Ranges.Single();
        if (contentRange is null || !string.Equals(contentRange.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
            || !contentRange.From.HasValue || !contentRange.To.HasValue || !contentRange.Length.HasValue
            || contentRange.From < 0 || contentRange.To < contentRange.From || contentRange.To >= contentRange.Length)
            throw new DocumentStorageReadException("The private PDF storage service returned an invalid partial response.", (int)response.StatusCode);

        var expectedLength = contentRange.To.Value - contentRange.From.Value + 1;
        if (response.Content.Headers.ContentLength != expectedLength)
            throw new DocumentStorageReadException("The private PDF storage response length did not match its byte range.", (int)response.StatusCode);

        var valid = item.From.HasValue
            ? contentRange.From == item.From && (!item.To.HasValue || contentRange.To <= item.To)
            : item.To.HasValue && contentRange.To == contentRange.Length - 1
                && expectedLength == Math.Min(item.To.Value, contentRange.Length.Value);
        if (!valid)
            throw new DocumentStorageReadException("The private PDF storage service returned bytes outside the requested range.", (int)response.StatusCode);
    }
}
