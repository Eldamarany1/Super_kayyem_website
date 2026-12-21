using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SuperKayyem.Models;

namespace SuperKayyem.Security.Auth;

/// <summary>
/// Issues signed HS256 JWT bearer tokens for authenticated customer accounts.
/// </summary>
public interface ICustomerJwtTokenService
{
    string CreateToken(Account account);
}

/// <summary>
/// Default HS256 JWT token issuer for customer accounts.
/// Claims are strictly limited to <c>sub</c>, <c>role</c>, and <c>jti</c> (no passwords or PII).
/// </summary>
public sealed class CustomerJwtTokenService : ICustomerJwtTokenService, IDisposable
{
    private readonly byte[] _signingKeyBytes;
    private readonly string _issuer;
    private readonly string _audience;
    private readonly int _expirationMinutes;
    private bool _disposed;

    public CustomerJwtTokenService(IOptions<JwtOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        JwtOptions value = options.Value ?? throw new InvalidOperationException("Jwt options are missing.");

        var validation = new JwtOptionsValidator().Validate(null, value);
        if (validation.Failed)
        {
            throw new InvalidOperationException(validation.FailureMessage);
        }

        _signingKeyBytes = Convert.FromBase64String(value.SigningKey.Trim());
        _issuer = value.Issuer.Trim();
        _audience = value.Audience.Trim();
        _expirationMinutes = value.ExpirationMinutes;
    }

    public string CreateToken(Account account)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(account);

        if (account.Id <= 0)
        {
            throw new ArgumentException("Account Id must be positive when issuing a JWT.", nameof(account));
        }

        var now = DateTime.UtcNow;
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, account.Id.ToString(CultureInfo.InvariantCulture)),
            new Claim(ClaimTypes.Role, "Customer"),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        var securityKey = new SymmetricSecurityKey(_signingKeyBytes);
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _issuer,
            audience: _audience,
            claims: claims,
            notBefore: now.AddSeconds(-5),
            expires: now.AddMinutes(_expirationMinutes),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(_signingKeyBytes);
        _disposed = true;
    }
}
