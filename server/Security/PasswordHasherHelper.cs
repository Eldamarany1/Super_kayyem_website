using System.Security.Cryptography;
using System.Text;

namespace SuperKayyem.Security;

/// <summary>
/// Cryptographic password hashing helper using PBKDF2-HMAC-SHA256 with a 128-bit CSPRNG salt
/// and constant-time comparison to prevent timing attacks.
/// Storage format: PBKDF2$&lt;iterations&gt;$&lt;Base64Salt&gt;$&lt;Base64Hash&gt;
/// </summary>
public static class PasswordHasherHelper
{
    public const string Prefix = "PBKDF2$";
    public const int Iterations = 310_000;
    public const int SaltSize = 16; // 128-bit
    public const int HashSize = 32; // 256-bit

    /// <summary>
    /// Pre-computed dummy PBKDF2-HMAC-SHA256 hash (310,000 iterations) generated once at startup.
    /// Used during login when an account does not exist to equalize response time and prevent user enumeration.
    /// </summary>
    public static readonly string DummyHash = HashPassword(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

    /// <summary>
    /// Checks whether the given stored value is already hashed in the PBKDF2$ format.
    /// </summary>
    public static bool IsHashed(string? value)
    {
        return !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);
    }

    /// <summary>
    /// Hashes a plaintext password using PBKDF2-HMAC-SHA256 with a unique random 16-byte salt.
    /// </summary>
    public static string HashPassword(string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException("Password cannot be null or empty.", nameof(password));
        }

        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            Iterations,
            HashAlgorithmName.SHA256,
            HashSize);

        return $"{Prefix}{Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>
    /// Verifies a plaintext password against a stored PBKDF2 hash using constant-time comparison.
    /// Returns false if the stored hash is null, empty, malformed, or does not match.
    /// </summary>
    public static bool VerifyPassword(string? password, string? storedHash)
    {
        if (string.IsNullOrEmpty(password) || !IsHashed(storedHash))
        {
            return false;
        }

        var parts = storedHash!.Split('$');
        if (parts.Length != 4)
        {
            return false;
        }

        if (!int.TryParse(parts[1], out int iterations) || iterations <= 0)
        {
            return false;
        }

        byte[] salt;
        byte[] expectedHash;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expectedHash = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length == 0 || expectedHash.Length == 0)
        {
            return false;
        }

        byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            expectedHash.Length);

        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }

    /// <summary>
    /// Runs a full 310,000-iteration PBKDF2-HMAC-SHA256 verification with FixedTimeEquals against <see cref="DummyHash"/>.
    /// Call when a user email is not found or not eligible for login to prevent user-enumeration timing leaks.
    /// Always returns false.
    /// </summary>
    public static bool VerifyDummy(string? password)
    {
        var input = string.IsNullOrEmpty(password) ? "\0" : password;
        _ = VerifyPassword(input, DummyHash);
        return false;
    }

    /// <summary>
    /// Performs a constant-time comparison of two strings encoded as UTF-8 bytes
    /// using <see cref="CryptographicOperations.FixedTimeEquals"/>. Returns false if either input is null.
    /// </summary>
    public static bool FixedTimeEqualsString(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return false;
        }

        byte[] bytesA = Encoding.UTF8.GetBytes(a);
        byte[] bytesB = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }
}

