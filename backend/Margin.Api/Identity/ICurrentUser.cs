using Margin.Api.Configuration;
using System.Security.Claims;
using Microsoft.Extensions.Options;

namespace Margin.Api.Identity;

public interface ICurrentUser
{
    Guid UserId { get; }
}

public sealed class DevelopmentCurrentUser : ICurrentUser
{
    public DevelopmentCurrentUser(IHostEnvironment environment, IOptions<DevelopmentIdentityOptions> options)
    {
        if (!environment.IsDevelopment() || !options.Value.Enabled || options.Value.UserId == Guid.Empty)
            throw new InvalidOperationException("Development identity is disabled. Production authentication is not implemented until Milestone 4.");
        UserId = options.Value.UserId;
    }

    public Guid UserId { get; }
}

public sealed class TestingCurrentUser : ICurrentUser
{
    public TestingCurrentUser(IHostEnvironment environment, IOptions<TestingOptions> options)
    {
        if (!environment.IsEnvironment("Testing") || !options.Value.Enabled || options.Value.UserId == Guid.Empty)
            throw new InvalidOperationException("The isolated testing identity is disabled.");
        UserId = options.Value.UserId;
    }

    public Guid UserId { get; }
}

public sealed class AuthenticatedCurrentUser(IHttpContextAccessor accessor, IOptions<SupabaseAuthOptions> options) : ICurrentUser
{
    public Guid UserId { get; } = Resolve(accessor.HttpContext?.User, options.Value);

    private static Guid Resolve(ClaimsPrincipal? principal, SupabaseAuthOptions options)
    {
        if (principal?.Identity?.IsAuthenticated != true)
            throw new UnauthorizedAccessException("A valid Supabase session is required.");
        var subject = principal.FindFirst("sub")?.Value;
        if (!Guid.TryParse(subject, out var id) || id == Guid.Empty || id != options.AllowedUserId)
            throw new UnauthorizedAccessException("This account is not authorized for this private Margin instance.");
        return id;
    }
}
