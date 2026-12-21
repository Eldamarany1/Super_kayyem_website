using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace SuperKayyem.Security;

/// <summary>
/// Dependency injection registration helpers for field-level encryption and blind-index services.
/// </summary>
public static class SecurityServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="EncryptionKeyOptions"/> with startup validation and singleton
    /// <see cref="IKeyProvider"/>, <see cref="IFieldEncryptionService"/>, and <see cref="IBlindIndexService"/> services.
    /// </summary>
    public static IServiceCollection AddFieldSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<IValidateOptions<EncryptionKeyOptions>, EncryptionKeyOptionsValidator>();

        services.AddOptions<EncryptionKeyOptions>()
            .Bind(configuration.GetSection(EncryptionKeyOptions.SectionName))
            .ValidateOnStart();

        services.AddSingleton<IKeyProvider, ConfigurationKeyProvider>();
        services.AddSingleton<IFieldEncryptionService, AesGcmFieldEncryptionService>();
        services.AddSingleton<IBlindIndexService, HmacBlindIndexService>();

        return services;
    }
}
