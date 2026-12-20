using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace SuperKayyem.Security;

/// <summary>
/// Asymmetric JWT helper using RS256 (RSA-2048).
/// Signs tokens with the private key and validates them exclusively with the public key,
/// strictly enforcing <see cref="SecurityAlgorithms.RsaSha256"/> to prevent alg:none and HS256 key-confusion attacks.
/// </summary>
public sealed class JwtRs256Helper : IDisposable
{
    public const string DefaultIssuer = "SuperKayyem";
    public const string DefaultAudience = "SuperKayyemUsers";
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(2);

    private readonly RSA _privateRsa;
    private readonly RSA _publicRsa;
    private readonly RsaSecurityKey _privateKey;
    private readonly RsaSecurityKey _publicKey;
    private readonly string _publicKeyPem;
    private readonly string _keysDirectory;

    public string Issuer { get; }
    public string Audience { get; }
    public string KeysDirectory => _keysDirectory;
    public string PrivateKeyPath => Path.Combine(_keysDirectory, "rsa_private.pem");
    public string PublicKeyPath => Path.Combine(_keysDirectory, "rsa_public.pem");

    public JwtRs256Helper(
        string? keysDirectory = null,
        string issuer = DefaultIssuer,
        string audience = DefaultAudience)
    {
        Issuer = issuer;
        Audience = audience;
        _keysDirectory = string.IsNullOrWhiteSpace(keysDirectory)
            ? ResolveDefaultKeysDirectory()
            : keysDirectory;

        Directory.CreateDirectory(_keysDirectory);

        string privatePem;
        if (File.Exists(PrivateKeyPath) && File.Exists(PublicKeyPath))
        {
            privatePem = File.ReadAllText(PrivateKeyPath);
            _publicKeyPem = File.ReadAllText(PublicKeyPath);
        }
        else
        {
            using var generated = RSA.Create(2048);
            privatePem = generated.ExportRSAPrivateKeyPem();
            _publicKeyPem = generated.ExportSubjectPublicKeyInfoPem();

            File.WriteAllText(PrivateKeyPath, privatePem);
            File.WriteAllText(PublicKeyPath, _publicKeyPem);
        }

        _privateRsa = RSA.Create();
        _privateRsa.ImportFromPem(privatePem);

        _publicRsa = RSA.Create();
        _publicRsa.ImportFromPem(_publicKeyPem);

        _privateKey = new RsaSecurityKey(_privateRsa) { KeyId = "superkayyem-rs256-key-1" };
        _publicKey = new RsaSecurityKey(_publicRsa) { KeyId = "superkayyem-rs256-key-1" };
    }

    private static string ResolveDefaultKeysDirectory()
    {
        return Path.Combine(AppContext.BaseDirectory, "Keys");
    }

    /// <summary>
    /// Returns the RSA-2048 private key used exclusively for signing JWTs with RS256.
    /// </summary>
    public RsaSecurityKey GetPrivateSigningKey() => _privateKey;

    /// <summary>
    /// Returns the RSA-2048 public key used exclusively for verifying JWT signatures.
    /// </summary>
    public RsaSecurityKey GetPublicValidationKey() => _publicKey;

    /// <summary>
    /// Returns the RSA-2048 public key in PEM format (safe to expose via /api/auth/public-key).
    /// </summary>
    public string GetPublicKeyPem() => _publicKeyPem;

    /// <summary>
    /// Builds strict <see cref="TokenValidationParameters"/> that use ONLY the public key
    /// and allow ONLY <see cref="SecurityAlgorithms.RsaSha256"/> (blocks alg:none and HS256 key confusion).
    /// </summary>
    public TokenValidationParameters CreateValidationParameters()
    {
        return new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = _publicKey,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateIssuer = true,
            ValidIssuer = Issuer,
            ValidateAudience = true,
            ValidAudience = Audience,
            ValidateLifetime = true,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.Zero
        };
    }

    /// <summary>
    /// Generates a signed JWT strictly using RS256 (SecurityAlgorithms.RsaSha256).
    /// </summary>
    public string GenerateToken(string userId, string email, string role, TimeSpan? lifetime = null)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("User ID is required.", nameof(userId));
        if (string.IsNullOrWhiteSpace(email))
            throw new ArgumentException("Email is required.", nameof(email));
        if (string.IsNullOrWhiteSpace(role))
            throw new ArgumentException("Role is required.", nameof(role));

        var now = DateTime.UtcNow;
        var expires = now.Add(lifetime ?? DefaultLifetime);
        var iat = new DateTimeOffset(now).ToUnixTimeSeconds().ToString();

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId),
            new(JwtRegisteredClaimNames.Email, email),
            new(ClaimTypes.Role, role),
            new("role", role),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(JwtRegisteredClaimNames.Iat, iat, ClaimValueTypes.Integer64)
        };

        var credentials = new SigningCredentials(_privateKey, SecurityAlgorithms.RsaSha256)
        {
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false }
        };

        var token = new JwtSecurityToken(
            issuer: Issuer,
            audience: Audience,
            claims: claims,
            notBefore: now,
            expires: expires,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>
    /// Validates a JWT strictly using ONLY the public key and enforcing RS256.
    /// Throws <see cref="SecurityTokenException"/> on invalid signature, algorithm, issuer, audience, or expiration.
    /// </summary>
    public ClaimsPrincipal ValidateToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new SecurityTokenException("Token cannot be null or empty.");

        var handler = new JwtSecurityTokenHandler
        {
            MapInboundClaims = false
        };
        var parameters = CreateValidationParameters();
        var principal = handler.ValidateToken(token, parameters, out SecurityToken validatedToken);

        if (validatedToken is not JwtSecurityToken jwt ||
            !string.Equals(jwt.Header.Alg, SecurityAlgorithms.RsaSha256, StringComparison.Ordinal))
        {
            throw new SecurityTokenInvalidAlgorithmException("Only RS256 tokens are accepted.");
        }

        return principal;
    }

    public void Dispose()
    {
        _privateRsa.Dispose();
        _publicRsa.Dispose();
    }
}
