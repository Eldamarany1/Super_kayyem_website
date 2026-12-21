namespace SuperKayyem.Security;

/// <summary>
/// Computes deterministic keyed blind indexes (HMAC-SHA256) for equality lookups on encrypted fields.
/// </summary>
public interface IBlindIndexService
{
    /// <summary>
    /// Normalizes <paramref name="value"/> and returns its lowercase hex HMAC-SHA256 blind index.
    /// Throws <see cref="ArgumentException"/> if <paramref name="value"/> is <c>null</c> or whitespace.
    /// </summary>
    string ComputeIndex(string value);

    /// <summary>
    /// Computes lookup indexes for the active blind-index key and (when configured during rotation)
    /// the previous blind-index key. Never exposes plaintext values.
    /// </summary>
    IReadOnlyList<string> ComputeLookupIndexes(string value) => [ComputeIndex(value)];
}
