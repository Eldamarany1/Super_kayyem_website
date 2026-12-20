using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SuperKayyem.Security;

namespace SuperKayyem.Controllers;

/// <summary>
/// Public authentication metadata endpoints (e.g., RSA-2048 public key for external JWT verification).
/// </summary>
[ApiController]
[Route("api/auth")]
[IgnoreAntiforgeryToken]
public class AuthController : ControllerBase
{
    private readonly JwtRs256Helper _jwtHelper;

    public AuthController(JwtRs256Helper jwtHelper)
    {
        _jwtHelper = jwtHelper;
    }

    /// <summary>
    /// Returns the RSA-2048 Public Key (PEM) used to verify RS256 JWT tokens.
    /// Never exposes the private signing key.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("public-key")]
    public IActionResult GetPublicKey()
    {
        return Ok(new
        {
            algorithm = "RS256",
            issuer = _jwtHelper.Issuer,
            audience = _jwtHelper.Audience,
            publicKeyPem = _jwtHelper.GetPublicKeyPem()
        });
    }
}

