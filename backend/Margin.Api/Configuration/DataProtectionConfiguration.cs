using Microsoft.AspNetCore.DataProtection;

namespace Margin.Api.Configuration;

public static class DataProtectionConfiguration
{
    public const string KeysPathSetting = "DataProtection:KeysPath";

    public static IDataProtectionBuilder AddMarginDataProtection(
        IServiceCollection services,
        IConfiguration configuration,
        bool requirePersistentPath)
    {
        var keysPath = configuration[KeysPathSetting];
        if (string.IsNullOrWhiteSpace(keysPath))
        {
            if (requirePersistentPath)
                throw new InvalidOperationException($"Production requires {KeysPathSetting}. Configure an absolute path on persistent storage; on Render use /app/data-protection-keys.");

            return services.AddDataProtection().SetApplicationName("Margin");
        }

        if (!Path.IsPathFullyQualified(keysPath))
            throw new InvalidOperationException($"{KeysPathSetting} must be an absolute path.");

        var directory = Directory.CreateDirectory(keysPath);
        return services.AddDataProtection()
            .SetApplicationName("Margin")
            .PersistKeysToFileSystem(directory);
    }
}
