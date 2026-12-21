namespace SuperKayyem.Security;

/// <summary>
/// Provides authenticated field-level encryption and decryption using AES-256-GCM.
/// </summary>
public interface IFieldEncryptionService
{
    /// <summary>
    /// Encrypts <paramref name="plaintext"/> with optional <paramref name="associatedData"/>.
    /// Throws <see cref="ArgumentNullException"/> if <paramref name="plaintext"/> is <c>null</c>.
    /// </summary>
    string Encrypt(string plaintext, string? associatedData = null);

    /// <summary>
    /// Decrypts <paramref name="payload"/> with optional <paramref name="associatedData"/>.
    /// Throws <see cref="ArgumentNullException"/> if <paramref name="payload"/> is <c>null</c>.
    /// </summary>
    string Decrypt(string payload, string? associatedData = null);

    /// <summary>
    /// Encrypts <paramref name="plaintext"/> if non-null; returns <c>null</c> if <paramref name="plaintext"/> is <c>null</c>.
    /// </summary>
    string? EncryptNullable(string? plaintext, string? associatedData = null);

    /// <summary>
    /// Decrypts <paramref name="payload"/> if non-null; returns <c>null</c> if <paramref name="payload"/> is <c>null</c>.
    /// </summary>
    string? DecryptNullable(string? payload, string? associatedData = null);
}
