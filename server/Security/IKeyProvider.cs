namespace SuperKayyem.Security;

/// <summary>
/// Provides validated AES-256-GCM data encryption keys (supporting key rotation)
/// and a separate HMAC-SHA256 blind-indexing key.
/// </summary>
public interface IKeyProvider
{
    /// <summary>
    /// Identifier of the currently active encryption key.
    /// </summary>
    string ActiveKeyId { get; }

    /// <summary>
    /// Atomically returns the active key identifier and its 32-byte AES-256-GCM key material.
    /// </summary>
    (string KeyId, ReadOnlyMemory<byte> Key) GetActiveEncryptionKey();

    /// <summary>
    /// Returns the 32-byte AES-256-GCM key material for the specified <paramref name="keyId"/>.
    /// Throws if the key identifier is unknown.
    /// </summary>
    ReadOnlyMemory<byte> GetEncryptionKey(string keyId);

    /// <summary>
    /// Returns the dedicated HMAC-SHA256 key material for blind indexing.
    /// </summary>
    ReadOnlyMemory<byte> GetBlindIndexKey();

    /// <summary>
    /// Returns the optional previous HMAC-SHA256 blind-index key during key rotation, or <c>null</c>.
    /// </summary>
    ReadOnlyMemory<byte>? GetPreviousBlindIndexKey() => null;
}
