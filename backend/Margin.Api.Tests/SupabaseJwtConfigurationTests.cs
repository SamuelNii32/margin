using Margin.Api.Configuration;
using Microsoft.AspNetCore.Authentication.JwtBearer;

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
}
