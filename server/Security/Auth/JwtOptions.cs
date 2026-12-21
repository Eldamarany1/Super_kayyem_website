using Microsoft.Extensions.Options;

namespace SuperKayyem.Security.Auth;

/// <summary>
/// Configuration options for issuing and validating customer HS256 JWT bearer tokens.
/// </summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    /// <summary>
    /// Base64-encoded random signing key (at least 32 decoded bytes for HS256).
    /// </summary>
    public string SigningKey { get; set; } = string.Empty;

    public string Issuer { get; set; } = "SuperKayyem";

    public string Audience { get; set; } = "SuperKayyem.Client";

    public int ExpirationMinutes { get; set; } = 120;
}

/// <summary>
/// Fail-closed validator for <see cref="JwtOptions"/>.
/// </summary>
public sealed class JwtOptionsValidator : IValidateOptions<JwtOptions>
{
    public const int MinimumSigningKeyBytes = 32;

    public ValidateOptionsResult Validate(string? name, JwtOptions options)
    {
        if (options is null)
        {
            return ValidateOptionsResult.Fail("Jwt options must not be null.");
        }

        if (string.IsNullOrWhiteSpace(options.Issuer))
        {
            return ValidateOptionsResult.Fail("Jwt:Issuer is required.");
        }

        if (string.IsNullOrWhiteSpace(options.Audience))
        {
            return ValidateOptionsResult.Fail("Jwt:Audience is required.");
        }

        if (options.ExpirationMinutes <= 0)
        {
            return ValidateOptionsResult.Fail("Jwt:ExpirationMinutes must be greater than zero.");
        }

        if (string.IsNullOrWhiteSpace(options.SigningKey))
        {
            return ValidateOptionsResult.Fail("Jwt:SigningKey is required and must be a Base64-encoded key of at least 32 bytes.");
        }

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(options.SigningKey.Trim());
        }
        catch (FormatException)
        {
            return ValidateOptionsResult.Fail("Jwt:SigningKey is not valid Base64.");
        }

        if (decoded.Length < MinimumSigningKeyBytes)
        {
            return ValidateOptionsResult.Fail($"Jwt:SigningKey must decode to at least {MinimumSigningKeyBytes} bytes.");
        }

        return ValidateOptionsResult.Success;
    }
}
