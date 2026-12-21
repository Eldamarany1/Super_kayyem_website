using System.Security.Cryptography;
using System.Text;

namespace SuperKayyem.Security;

/// <summary>
/// HMAC-SHA256 implementation of <see cref="IBlindIndexService"/> using a dedicated blind-index key.
/// Normalizes inputs via <c>Trim().ToLowerInvariant()</c> and outputs lowercase hexadecimal.
/// </summary>
public sealed class HmacBlindIndexService : IBlindIndexService
{
    private readonly IKeyProvider _keyProvider;

    public HmacBlindIndexService(IKeyProvider keyProvider)
    {
        ArgumentNullException.ThrowIfNull(keyProvider);
        _keyProvider = keyProvider;
    }

    public string ComputeIndex(string value) => ComputeWithKey(value, _keyProvider.GetBlindIndexKey());

    public IReadOnlyList<string> ComputeLookupIndexes(string value)
    {
        string current = ComputeWithKey(value, _keyProvider.GetBlindIndexKey());
        ReadOnlyMemory<byte>? previousKey = _keyProvider.GetPreviousBlindIndexKey();
        if (!previousKey.HasValue)
        {
            return [current];
        }

        string previous = ComputeWithKey(value, previousKey.Value);
        return string.Equals(current, previous, StringComparison.Ordinal)
            ? [current]
            : [current, previous];
    }

    private static string ComputeWithKey(string value, ReadOnlyMemory<byte> key)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Blind index input cannot be null or whitespace.", nameof(value));
        }

        string normalized = value.Trim().ToLowerInvariant();
        byte[] inputBytes = Encoding.UTF8.GetBytes(normalized);

        try
        {
            Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
            HMACSHA256.HashData(key.Span, inputBytes, hash);
            return Convert.ToHexStringLower(hash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inputBytes);
        }
    }
}
