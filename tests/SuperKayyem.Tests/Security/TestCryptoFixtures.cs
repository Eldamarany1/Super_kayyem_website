using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using SuperKayyem.Security;

namespace SuperKayyem.Tests.Security;

internal static class TestCryptoFixtures
{
    public static string GenerateBase64Key(int byteLength = 32) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(byteLength));

    public static EncryptionKeyOptions CreateValidOptions(
        string activeKeyId = "k1",
        Dictionary<string, string>? dataKeys = null,
        string? blindIndexKey = null)
    {
        return new EncryptionKeyOptions
        {
            ActiveKeyId = activeKeyId,
            DataKeys = dataKeys ?? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [activeKeyId] = GenerateBase64Key(32)
            },
            BlindIndexKey = blindIndexKey ?? GenerateBase64Key(32)
        };
    }

    public static ConfigurationKeyProvider CreateKeyProvider(EncryptionKeyOptions? options = null) =>
        new(Options.Create(options ?? CreateValidOptions()));

    public static AesGcmFieldEncryptionService CreateEncryptionService(IKeyProvider? keyProvider = null) =>
        new(keyProvider ?? CreateKeyProvider());

    public static HmacBlindIndexService CreateBlindIndexService(IKeyProvider? keyProvider = null) =>
        new(keyProvider ?? CreateKeyProvider());
}
