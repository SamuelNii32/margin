using Margin.Api.Configuration;
using Microsoft.Extensions.Configuration;

namespace Margin.Api.Tests;

public sealed class CorsConfigurationTests
{
    [Fact]
    public void Render_hostname_is_normalized_to_an_exact_https_origin()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Cors:Origins:0"] = "margin-web.onrender.com"
        }).Build();

        Assert.Equal(["https://margin-web.onrender.com"], CorsConfiguration.GetAllowedOrigins(configuration));
    }

    [Fact]
    public void Origins_with_paths_are_rejected()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Cors:Origins:0"] = "https://margin-web.onrender.com/not-an-origin"
        }).Build();

        Assert.Throws<InvalidOperationException>(() => CorsConfiguration.GetAllowedOrigins(configuration));
    }
}
