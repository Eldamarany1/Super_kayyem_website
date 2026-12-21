using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace SuperKayyem.Security;

/// <summary>
/// Validates <see cref="EncryptionKeyOptions"/> at startup, enforcing fail-closed key rules
/// without exposing secret key material in error messages.
/// </summary>
public sealed partial class EncryptionKeyOptionsValidator : IValidateOptions<EncryptionKeyOptions>
{
    internal const int AesKeySizeBytes = 32;
    internal const int MinBlindIndexKeySizeBytes = 32;

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyIdRegex();

    internal static bool IsValidKeyId(string? keyId) =>
        !string.IsNullOrEmpty(keyId) && KeyIdRegex().IsMatch(keyId);

    public ValidateOptionsResult Validate(string? name, EncryptionKeyOptions options)
    {
        if (options is null)
        {
            return ValidateOptionsResult.Fail("EncryptionKeys options cannot be null.");
        }

        Dictionary<string, byte[]>? decodedDataKeys = null;
        byte[]? decodedBlindIndexKey = null;
        byte[]? decodedPreviousBlindIndexKey = null;

        try
        {
            (decodedDataKeys, decodedBlindIndexKey, decodedPreviousBlindIndexKey) = DecodeAndValidateWithPrevious(options);
            return ValidateOptionsResult.Success;
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            return ValidateOptionsResult.Fail(ex.Message);
        }
        finally
        {
            ZeroAll(decodedDataKeys, decodedBlindIndexKey, decodedPreviousBlindIndexKey);
        }
    }

    internal static (Dictionary<string, byte[]> DataKeys, byte[] BlindIndexKey) DecodeAndValidate(
        EncryptionKeyOptions options)
    {
        var (dataKeys, blindIndexKey, previousBlindIndexKey) = DecodeAndValidateWithPrevious(options);
        if (previousBlindIndexKey is not null)
        {
            CryptographicOperations.ZeroMemory(previousBlindIndexKey);
        }
        return (dataKeys, blindIndexKey);
    }

    internal static (Dictionary<string, byte[]> DataKeys, byte[] BlindIndexKey, byte[]? PreviousBlindIndexKey) DecodeAndValidateWithPrevious(
        EncryptionKeyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.ActiveKeyId))
        {
            throw new InvalidOperationException("EncryptionKeys:ActiveKeyId must not be null or empty.");
        }

        if (!IsValidKeyId(options.ActiveKeyId))
        {
            throw new InvalidOperationException(
                "EncryptionKeys:ActiveKeyId must match ^[A-Za-z0-9_-]{1,64}$.");
        }

        if (options.DataKeys is null || options.DataKeys.Count == 0)
        {
            throw new InvalidOperationException("EncryptionKeys:DataKeys must contain at least one key.");
        }

        if (!options.DataKeys.ContainsKey(options.ActiveKeyId))
        {
            throw new InvalidOperationException(
                $"EncryptionKeys:DataKeys does not contain the ActiveKeyId '{options.ActiveKeyId}'.");
        }

        if (string.IsNullOrWhiteSpace(options.BlindIndexKey))
        {
            throw new InvalidOperationException("EncryptionKeys:BlindIndexKey must not be null or empty.");
        }

        var decodedDataKeys = new Dictionary<string, byte[]>(options.DataKeys.Count, StringComparer.Ordinal);
        byte[]? blindIndexKey = null;
        byte[]? previousBlindIndexKey = null;

        try
        {
            foreach (var (keyId, base64Key) in options.DataKeys)
            {
                if (!IsValidKeyId(keyId))
                {
                    throw new InvalidOperationException(
                        "Each KeyId in EncryptionKeys:DataKeys must match ^[A-Za-z0-9_-]{1,64}$.");
                }

                if (string.IsNullOrWhiteSpace(base64Key))
                {
                    throw new InvalidOperationException(
                        $"EncryptionKeys:DataKeys['{keyId}'] must not be null or empty.");
                }

                byte[] keyBytes;
                try
                {
                    keyBytes = Convert.FromBase64String(base64Key);
                }
                catch (FormatException ex)
                {
                    throw new FormatException(
                        $"EncryptionKeys:DataKeys['{keyId}'] is not valid Base64.", ex);
                }

                if (keyBytes.Length != AesKeySizeBytes)
                {
                    CryptographicOperations.ZeroMemory(keyBytes);
                    throw new InvalidOperationException(
                        $"EncryptionKeys:DataKeys['{keyId}'] must decode to exactly {AesKeySizeBytes} bytes.");
                }

                decodedDataKeys[keyId] = keyBytes;
            }

            try
            {
                blindIndexKey = Convert.FromBase64String(options.BlindIndexKey);
            }
            catch (FormatException ex)
            {
                throw new FormatException("EncryptionKeys:BlindIndexKey is not valid Base64.", ex);
            }

            if (blindIndexKey.Length < MinBlindIndexKeySizeBytes)
            {
                throw new InvalidOperationException(
                    $"EncryptionKeys:BlindIndexKey must decode to at least {MinBlindIndexKeySizeBytes} bytes.");
            }

            foreach (var (keyId, aesKey) in decodedDataKeys)
            {
                if (blindIndexKey.Length == aesKey.Length &&
                    CryptographicOperations.FixedTimeEquals(blindIndexKey, aesKey))
                {
                    throw new InvalidOperationException(
                        $"EncryptionKeys:BlindIndexKey must not be identical to EncryptionKeys:DataKeys['{keyId}'].");
                }
            }

            if (!string.IsNullOrWhiteSpace(options.PreviousBlindIndexKey))
            {
                try
                {
                    previousBlindIndexKey = Convert.FromBase64String(options.PreviousBlindIndexKey);
                }
                catch (FormatException ex)
                {
                    throw new FormatException("EncryptionKeys:PreviousBlindIndexKey is not valid Base64.", ex);
                }

                if (previousBlindIndexKey.Length < MinBlindIndexKeySizeBytes)
                {
                    throw new InvalidOperationException(
                        $"EncryptionKeys:PreviousBlindIndexKey must decode to at least {MinBlindIndexKeySizeBytes} bytes.");
                }

                if (previousBlindIndexKey.Length == blindIndexKey.Length &&
                    CryptographicOperations.FixedTimeEquals(previousBlindIndexKey, blindIndexKey))
                {
                    throw new InvalidOperationException(
                        "EncryptionKeys:PreviousBlindIndexKey must not be identical to EncryptionKeys:BlindIndexKey.");
                }

                foreach (var (keyId, aesKey) in decodedDataKeys)
                {
                    if (previousBlindIndexKey.Length == aesKey.Length &&
                        CryptographicOperations.FixedTimeEquals(previousBlindIndexKey, aesKey))
                    {
                        throw new InvalidOperationException(
                            $"EncryptionKeys:PreviousBlindIndexKey must not be identical to EncryptionKeys:DataKeys['{keyId}'].");
                    }
                }
            }

            return (decodedDataKeys, blindIndexKey, previousBlindIndexKey);
        }
        catch
        {
            ZeroAll(decodedDataKeys, blindIndexKey, previousBlindIndexKey);
            throw;
        }
    }

    internal static void ZeroAll(Dictionary<string, byte[]>? dataKeys, byte[]? blindIndexKey, byte[]? previousBlindIndexKey = null)
    {
        if (dataKeys is not null)
        {
            foreach (byte[] key in dataKeys.Values)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        if (blindIndexKey is not null)
        {
            CryptographicOperations.ZeroMemory(blindIndexKey);
        }

        if (previousBlindIndexKey is not null)
        {
            CryptographicOperations.ZeroMemory(previousBlindIndexKey);
        }
    }
}
