using Margin.Api.Configuration;
using Margin.Api.Identity;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace Margin.Api.Tests;

public sealed class SupabaseJwtConfigurationTests
{
    [Fact]
    public void Metadata_address_uses_openid_discovery_document_not_raw_jwks()
    {
        const string issuer = "https://project-ref.supabase.co/auth/v1";
        const string discoveryUrl = issuer + "/.well-known/openid-configuration";
        const string rawJwksUrl = issuer + "/.well-known/jwks.json";
        var settings = new SupabaseAuthOptions
        {
            Issuer = issuer,
            Audience = "authenticated",
            OpenIdConfigurationUrl = discoveryUrl
        };
        var options = new JwtBearerOptions();

        SupabaseJwtConfiguration.Configure(options, settings);

        Assert.Equal(discoveryUrl, options.MetadataAddress);
        Assert.NotEqual(rawJwksUrl, options.MetadataAddress);
        Assert.Equal(issuer, options.TokenValidationParameters.ValidIssuer);
        Assert.Equal("authenticated", options.TokenValidationParameters.ValidAudience);
        Assert.True(options.TokenValidationParameters.ValidateIssuer);
        Assert.True(options.TokenValidationParameters.ValidateAudience);
        Assert.True(options.TokenValidationParameters.ValidateLifetime);
        Assert.True(options.TokenValidationParameters.ValidateIssuerSigningKey);
        Assert.False(options.MapInboundClaims);
    }

    [Fact]
    public void Existing_owner_and_explicit_invitee_are_allowed_but_other_authenticated_users_are_denied()
    {
        var owner = Guid.NewGuid();
        var friend = Guid.NewGuid();
        var settings = new SupabaseAuthOptions { AllowedUserId = owner, AllowedUserIds = [friend] };

        Assert.True(settings.HasAllowedUsers);
        Assert.Equal(owner, Resolve(owner, settings).UserId);
        Assert.Equal(friend, Resolve(friend, settings).UserId);
        Assert.Throws<UnauthorizedAccessException>(() => Resolve(Guid.NewGuid(), settings));
    }

    [Fact]
    public void Explicit_allowlist_works_without_the_legacy_owner_setting()
    {
        var friend = Guid.NewGuid();
        var settings = new SupabaseAuthOptions { AllowedUserIds = [friend] };

        Assert.True(settings.HasAllowedUsers);
        Assert.True(settings.IsAllowedUser(friend));
        Assert.False(settings.IsAllowedUser(Guid.NewGuid()));
    }

    private static AuthenticatedCurrentUser Resolve(Guid subject, SupabaseAuthOptions settings)
    {
        var identity = new ClaimsIdentity([new Claim("sub", subject.ToString())], "fixture");
        var accessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) } };
        return new AuthenticatedCurrentUser(accessor, Options.Create(settings));
    }
}
