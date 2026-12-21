using System.Security.Cryptography;
using Microsoft.Extensions.Options;

namespace SuperKayyem.Security;

/// <summary>
/// Configuration-backed <see cref="IKeyProvider"/> that decodes and validates all keys on construction
/// and zeroes in-memory key material on disposal.
/// </summary>
public sealed class ConfigurationKeyProvider : IKeyProvider, IDisposable
{
    private readonly string _activeKeyId;
    private readonly Dictionary<string, byte[]> _dataKeys;
    private readonly byte[] _blindIndexKey;
    private readonly byte[]? _previousBlindIndexKey;
    private bool _disposed;

    public ConfigurationKeyProvider(IOptions<EncryptionKeyOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Value is null)
        {
            throw new ArgumentNullException(nameof(options), "EncryptionKeyOptions value cannot be null.");
        }

        (_dataKeys, _blindIndexKey, _previousBlindIndexKey) = EncryptionKeyOptionsValidator.DecodeAndValidateWithPrevious(options.Value);
        _activeKeyId = options.Value.ActiveKeyId;
    }

    public string ActiveKeyId
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _activeKeyId;
        }
    }

    public (string KeyId, ReadOnlyMemory<byte> Key) GetActiveEncryptionKey()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (_activeKeyId, _dataKeys[_activeKeyId]);
    }

    public ReadOnlyMemory<byte> GetEncryptionKey(string keyId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(keyId) || !_dataKeys.TryGetValue(keyId, out byte[]? key))
        {
            throw new KeyNotFoundException($"Encryption key '{keyId}' was not found.");
        }

        return key;
    }

    public ReadOnlyMemory<byte> GetBlindIndexKey()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _blindIndexKey;
    }

    public ReadOnlyMemory<byte>? GetPreviousBlindIndexKey()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _previousBlindIndexKey;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        EncryptionKeyOptionsValidator.ZeroAll(_dataKeys, _blindIndexKey, _previousBlindIndexKey);
        _disposed = true;
    }
}
