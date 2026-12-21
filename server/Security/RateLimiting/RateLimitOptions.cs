namespace SuperKayyem.Security.RateLimiting;

/// <summary>
/// Configurable limits for authentication rate-limiting policies.
/// </summary>
public sealed class AuthRateLimitOptions
{
    public const string SectionName = "RateLimiting";

    public const string LoginPolicyName = "auth-login";
    public const string RegisterPolicyName = "auth-register";
    public const string PasswordChangePolicyName = "auth-password";

    public int LoginPermitLimit { get; set; } = 10;
    public int LoginWindowSeconds { get; set; } = 60;

    public int RegisterPermitLimit { get; set; } = 5;
    public int RegisterWindowSeconds { get; set; } = 3600;

    public int PasswordChangePermitLimit { get; set; } = 5;
    public int PasswordChangeWindowSeconds { get; set; } = 900;
}
