namespace Margin.Api.Ai;

public interface IAiClient
{
    bool IsConfigured { get; }
    string ProviderLabel { get; }
    string Model { get; }
    Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken);
}

public sealed class AiProviderException(string code, string message, bool ambiguous = false, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
    public bool Ambiguous { get; } = ambiguous;
}

public sealed class UnconfiguredAiClient : IAiClient
{
    public bool IsConfigured => false;
    public string ProviderLabel => "unconfigured";
    public string Model => "unconfigured";

    public Task<string> CompleteStructuredAsync(string operation, object input, CancellationToken cancellationToken) =>
        throw new AiProviderException("ai_not_configured", "AI explanations are not configured yet.");
}
