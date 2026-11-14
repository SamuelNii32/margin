namespace Margin.Api.Configuration;

public static class CorsConfiguration
{
    public static string[] GetAllowedOrigins(IConfiguration configuration)
    {
        return (configuration.GetSection("Cors:Origins").Get<string[]>() ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(NormalizeOrigin)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string NormalizeOrigin(string value)
    {
        var candidate = value.Trim().TrimEnd('/');
        if (!candidate.Contains("://", StringComparison.Ordinal))
            candidate = $"https://{candidate}";

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || string.IsNullOrWhiteSpace(uri.Host)
            || uri.AbsolutePath != "/"
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException($"CORS origin '{value}' must be an HTTP(S) origin without a path, query, or fragment.");

        return uri.GetLeftPart(UriPartial.Authority);
    }
}
