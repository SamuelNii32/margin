using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;

namespace Margin.Api.Configuration;

public static class SupabaseJwtConfiguration
{
    public static void Configure(JwtBearerOptions options, SupabaseAuthOptions settings)
    {
        options.RequireHttpsMetadata = true;
        // Supabase's verified subject is consumed as the raw `sub` claim by
        // AuthenticatedCurrentUser and the single-owner middleware. Prevent
        // the handler's legacy inbound claim mapping from moving it to a URI
        // claim type and turning a valid owner token into a 403.
        options.MapInboundClaims = false;
        options.Authority = string.IsNullOrWhiteSpace(settings.OpenIdConfigurationUrl) ? null : settings.Issuer;
        if (!string.IsNullOrWhiteSpace(settings.OpenIdConfigurationUrl))
            options.MetadataAddress = settings.OpenIdConfigurationUrl;

        var signingKey = string.IsNullOrWhiteSpace(settings.JwtSecret)
            ? null
            : new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.JwtSecret)) { KeyId = "supabase" };
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = settings.Issuer,
            ValidateAudience = true,
            ValidAudience = settings.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey,
            TryAllIssuerSigningKeys = true,
            NameClaimType = "sub"
        };
        if (signingKey is not null)
            options.TokenValidationParameters.IssuerSigningKeyResolver = (_, _, _, _) => [signingKey];
    }
}
