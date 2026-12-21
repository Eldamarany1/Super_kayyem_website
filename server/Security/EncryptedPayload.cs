using System.Security.Cryptography;

namespace SuperKayyem.Security;

/// <summary>
/// Immutable representation of a versioned AES-256-GCM encrypted payload:
/// <c>v1:&lt;KeyId&gt;:&lt;Base64(Nonce)&gt;:&lt;Base64(Ciphertext)&gt;:&lt;Base64(AuthenticationTag)&gt;</c>.
/// </summary>
public sealed record EncryptedPayload(
    string Version,
    string KeyId,
    byte[] Nonce,
    byte[] Ciphertext,
    byte[] AuthenticationTag)
{
    public const string SupportedVersion = "v1";
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;

    /// <summary>
    /// Serializes this payload into its 5-part colon-delimited envelope.
    /// </summary>
    public string Serialize()
    {
        if (!string.Equals(Version, SupportedVersion, StringComparison.Ordinal))
        {
            throw new CryptographicException("Unsupported encrypted payload version.");
        }

        if (!EncryptionKeyOptionsValidator.IsValidKeyId(KeyId))
        {
            throw new CryptographicException("Encrypted payload key identifier is invalid.");
        }

        if (Nonce is null || Nonce.Length != NonceSizeBytes)
        {
            throw new CryptographicException("Encrypted payload nonce length is invalid.");
        }

        if (Ciphertext is null)
        {
            throw new CryptographicException("Encrypted payload ciphertext cannot be null.");
        }

        if (AuthenticationTag is null || AuthenticationTag.Length != TagSizeBytes)
        {
            throw new CryptographicException("Encrypted payload authentication tag length is invalid.");
        }

        return string.Create(
            null,
            $"{Version}:{KeyId}:{Convert.ToBase64String(Nonce)}:{Convert.ToBase64String(Ciphertext)}:{Convert.ToBase64String(AuthenticationTag)}");
    }

    /// <summary>
    /// Parses and strictly validates a serialized 5-part encrypted payload.
    /// Fails closed with <see cref="CryptographicException"/> on any format, version, keyId, Base64, or length violation.
    /// </summary>
    public static EncryptedPayload Parse(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new CryptographicException("Encrypted payload is null or empty.");
        }

        // StringSplitOptions.None is required so empty ciphertext ("v1:k1:nonce::tag") preserves 5 segments.
        string[] segments = payload.Split(':', StringSplitOptions.None);
        if (segments.Length != 5)
        {
            throw new CryptographicException("Encrypted payload format is invalid.");
        }

        string version = segments[0];
        if (!string.Equals(version, SupportedVersion, StringComparison.Ordinal))
        {
            throw new CryptographicException("Unsupported encrypted payload version.");
        }

        string keyId = segments[1];
        if (!EncryptionKeyOptionsValidator.IsValidKeyId(keyId))
        {
            throw new CryptographicException("Encrypted payload key identifier is invalid.");
        }

        byte[] nonce = DecodeBase64Segment(segments[2]);
        if (nonce.Length != NonceSizeBytes)
        {
            throw new CryptographicException("Encrypted payload nonce length is invalid.");
        }

        byte[] ciphertext = DecodeBase64Segment(segments[3]);

        byte[] tag = DecodeBase64Segment(segments[4]);
        if (tag.Length != TagSizeBytes)
        {
            throw new CryptographicException("Encrypted payload authentication tag length is invalid.");
        }

        return new EncryptedPayload(version, keyId, nonce, ciphertext, tag);
    }

    private static byte[] DecodeBase64Segment(string segment)
    {
        try
        {
            return Convert.FromBase64String(segment);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Encrypted payload contains invalid Base64 data.", ex);
        }
    }
}
