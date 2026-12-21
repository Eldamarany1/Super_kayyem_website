using System.Security.Cryptography;
using System.Text;

namespace SuperKayyem.Security;

/// <summary>
/// AES-256-GCM implementation of <see cref="IFieldEncryptionService"/> with per-call 96-bit random nonces,
/// 128-bit authentication tags, UTF-8 encoding, optional AAD binding, and fail-closed error handling.
/// </summary>
public sealed class AesGcmFieldEncryptionService : IFieldEncryptionService
{
    private readonly IKeyProvider _keyProvider;

    public AesGcmFieldEncryptionService(IKeyProvider keyProvider)
    {
        ArgumentNullException.ThrowIfNull(keyProvider);
        _keyProvider = keyProvider;
    }

    public string Encrypt(string plaintext, string? associatedData = null)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        (string keyId, ReadOnlyMemory<byte> key) = _keyProvider.GetActiveEncryptionKey();
        if (key.Length != EncryptionKeyOptionsValidator.AesKeySizeBytes)
        {
            throw new CryptographicException("Active encryption key length is invalid.");
        }

        byte[] plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] aadBytes = associatedData is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(associatedData);
        byte[] nonce = new byte[EncryptedPayload.NonceSizeBytes];
        byte[] ciphertext = new byte[plaintextBytes.Length];
        byte[] tag = new byte[EncryptedPayload.TagSizeBytes];

        try
        {
            RandomNumberGenerator.Fill(nonce);

            using var aesGcm = new AesGcm(key.Span, EncryptedPayload.TagSizeBytes);
            aesGcm.Encrypt(nonce, plaintextBytes, ciphertext, tag, aadBytes);

            return new EncryptedPayload(
                EncryptedPayload.SupportedVersion,
                keyId,
                nonce,
                ciphertext,
                tag).Serialize();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }

    public string Decrypt(string payload, string? associatedData = null)
    {
        ArgumentNullException.ThrowIfNull(payload);

        EncryptedPayload parsed = EncryptedPayload.Parse(payload);

        ReadOnlyMemory<byte> key;
        try
        {
            key = _keyProvider.GetEncryptionKey(parsed.KeyId);
        }
        catch (KeyNotFoundException ex)
        {
            throw new CryptographicException("Unknown encryption key identifier.", ex);
        }

        if (key.Length != EncryptionKeyOptionsValidator.AesKeySizeBytes)
        {
            throw new CryptographicException("Encryption key length is invalid.");
        }

        byte[] plaintextBytes = new byte[parsed.Ciphertext.Length];
        byte[] aadBytes = associatedData is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(associatedData);

        try
        {
            using var aesGcm = new AesGcm(key.Span, EncryptedPayload.TagSizeBytes);
            aesGcm.Decrypt(parsed.Nonce, parsed.Ciphertext, parsed.AuthenticationTag, plaintextBytes, aadBytes);

            return Encoding.UTF8.GetString(plaintextBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }

    public string? EncryptNullable(string? plaintext, string? associatedData = null) =>
        plaintext is null ? null : Encrypt(plaintext, associatedData);

    public string? DecryptNullable(string? payload, string? associatedData = null) =>
        payload is null ? null : Decrypt(payload, associatedData);
}
