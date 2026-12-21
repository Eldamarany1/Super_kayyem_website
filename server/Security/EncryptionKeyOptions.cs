namespace SuperKayyem.Security;

/// <summary>
/// Configuration options for field-level encryption and blind indexing keys.
/// Bound from the <c>EncryptionKeys</c> configuration section.
/// </summary>
public sealed class EncryptionKeyOptions
{
    public const string SectionName = "EncryptionKeys";

    /// <summary>
    /// Identifier of the active key in <see cref="DataKeys"/> used for all new encryptions.
    /// </summary>
    public string ActiveKeyId { get; set; } = string.Empty;

    /// <summary>
    /// Map of KeyId to Base64-encoded 32-byte AES-256-GCM keys.
    /// Retired keys may remain in this map so existing ciphertexts can still be decrypted.
    /// </summary>
    public Dictionary<string, string> DataKeys { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Base64-encoded key (>= 32 bytes) dedicated to HMAC-SHA256 blind indexing.
    /// Must be distinct from every key in <see cref="DataKeys"/>.
    /// </summary>
    public string BlindIndexKey { get; set; } = string.Empty;

    /// <summary>
    /// Optional previous Base64-encoded blind-index key (>= 32 bytes) kept temporarily
    /// during zero-downtime blind-index key rotation and reindexing.
    /// Must be distinct from every key in <see cref="DataKeys"/> and from <see cref="BlindIndexKey"/>.
    /// </summary>
    public string? PreviousBlindIndexKey { get; set; }
}
