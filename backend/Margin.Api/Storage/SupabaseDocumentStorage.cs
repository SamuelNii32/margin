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
}
