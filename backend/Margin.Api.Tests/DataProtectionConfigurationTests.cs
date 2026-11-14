using Margin.Api.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Margin.Api.Tests;

public sealed class DataProtectionConfigurationTests
{
    [Fact]
    public void Production_requires_an_explicit_persistent_key_path()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        var error = Assert.Throws<InvalidOperationException>(() =>
            DataProtectionConfiguration.AddMarginDataProtection(services, configuration, requirePersistentPath: true));

        Assert.Contains(DataProtectionConfiguration.KeysPathSetting, error.Message);
    }

    [Fact]
    public void Persisted_keys_unprotect_payloads_after_service_provider_restart()
    {
        var keysPath = Path.Combine(Path.GetTempPath(), $"margin-data-protection-{Guid.NewGuid():N}");
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [DataProtectionConfiguration.KeysPathSetting] = keysPath
                })
                .Build();

            string protectedValue;
            using (var first = BuildProvider(configuration))
                protectedValue = first.GetRequiredService<IDataProtectionProvider>().CreateProtector("save-recovery-test").Protect("validated-result");

            using var second = BuildProvider(configuration);
            var restored = second.GetRequiredService<IDataProtectionProvider>().CreateProtector("save-recovery-test").Unprotect(protectedValue);

            Assert.Equal("validated-result", restored);
            Assert.NotEmpty(Directory.GetFiles(keysPath, "*.xml"));
        }
        finally
        {
            if (Directory.Exists(keysPath)) Directory.Delete(keysPath, recursive: true);
        }
    }

    private static ServiceProvider BuildProvider(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        DataProtectionConfiguration.AddMarginDataProtection(services, configuration, requirePersistentPath: true);
        return services.BuildServiceProvider();
    }
}
