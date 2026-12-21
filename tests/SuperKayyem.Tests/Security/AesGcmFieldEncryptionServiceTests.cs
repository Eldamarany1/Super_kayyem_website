using System.Security.Cryptography;
using SuperKayyem.Security;

namespace SuperKayyem.Tests.Security;

public sealed class AesGcmFieldEncryptionServiceTests
{
    [Theory]
    [InlineData("Hello, SuperKayyem!")]
    [InlineData("مرحبا بكم في سوبر قيم — قصة أطفال")]
    [InlineData("Order #42: قصة جديدة 🌟 (RTL/LTR) - user@example.com")]
    public void Encrypt_Decrypt_RoundTrip_SupportsEnglishAndArabicUtf8(string plaintext)
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);

        string encrypted = service.Encrypt(plaintext);
        string decrypted = service.Decrypt(encrypted);

        Assert.NotEqual(plaintext, encrypted);
        Assert.Equal(plaintext, decrypted);
    }

    [Fact]
    public void Encrypt_Decrypt_EmptyString_RoundTripsWithZeroByteCiphertext()
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);

        string encrypted = service.Encrypt(string.Empty);
        EncryptedPayload parsed = EncryptedPayload.Parse(encrypted);
        string decrypted = service.Decrypt(encrypted);

        Assert.Equal(EncryptedPayload.SupportedVersion, parsed.Version);
        Assert.Equal("k1", parsed.KeyId);
        Assert.Equal(12, parsed.Nonce.Length);
        Assert.Empty(parsed.Ciphertext);
        Assert.Equal(16, parsed.AuthenticationTag.Length);
        Assert.Equal(string.Empty, decrypted);
    }

    [Fact]
    public void Encrypt_Decrypt_NullInput_ThrowsArgumentNullException()
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);

        Assert.Throws<ArgumentNullException>(() => service.Encrypt(null!));
        Assert.Throws<ArgumentNullException>(() => service.Decrypt(null!));
    }

    [Fact]
    public void EncryptNullable_DecryptNullable_HandlesNullAndNonNullValues()
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);

        Assert.Null(service.EncryptNullable(null));
        Assert.Null(service.DecryptNullable(null));

        const string value = "نص عربي قابل للإلغاء";
        string? encrypted = service.EncryptNullable(value, "Accounts:Notes");
        Assert.NotNull(encrypted);
        Assert.Equal(value, service.DecryptNullable(encrypted, "Accounts:Notes"));
    }

    [Fact]
    public void Encrypt_SamePlaintextTwice_GeneratesFreshNonceAndDifferentCiphertext()
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);
        const string plaintext = "Sensitive payload";
        const string aad = "Accounts:Email";

        string encrypted1 = service.Encrypt(plaintext, aad);
        string encrypted2 = service.Encrypt(plaintext, aad);

        EncryptedPayload p1 = EncryptedPayload.Parse(encrypted1);
        EncryptedPayload p2 = EncryptedPayload.Parse(encrypted2);

        Assert.NotEqual(encrypted1, encrypted2);
        Assert.NotEqual(p1.Nonce, p2.Nonce);
        Assert.NotEqual(p1.Ciphertext, p2.Ciphertext);
        Assert.NotEqual(p1.AuthenticationTag, p2.AuthenticationTag);
        Assert.Equal(plaintext, service.Decrypt(encrypted1, aad));
        Assert.Equal(plaintext, service.Decrypt(encrypted2, aad));
    }

    [Fact]
    public void Encrypt_Produces12ByteNonceAnd16ByteTag()
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);

        string encrypted = service.Encrypt("check-lengths");
        string[] segments = encrypted.Split(':', StringSplitOptions.None);

        Assert.Equal(5, segments.Length);
        Assert.Equal("v1", segments[0]);
        Assert.Equal("k1", segments[1]);
        Assert.Equal(12, Convert.FromBase64String(segments[2]).Length);
        Assert.Equal(16, Convert.FromBase64String(segments[4]).Length);
    }

    [Fact]
    public void Decrypt_TamperedCiphertext_ThrowsCryptographicException()
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);

        EncryptedPayload payload = EncryptedPayload.Parse(service.Encrypt("tamper-test"));
        byte[] tamperedCiphertext = (byte[])payload.Ciphertext.Clone();
        tamperedCiphertext[0] ^= 0x01;

        string tampered = (payload with { Ciphertext = tamperedCiphertext }).Serialize();
        Assert.ThrowsAny<CryptographicException>(() => service.Decrypt(tampered));
    }

    [Fact]
    public void Decrypt_TamperedNonce_ThrowsCryptographicException()
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);

        EncryptedPayload payload = EncryptedPayload.Parse(service.Encrypt("tamper-nonce"));
        byte[] tamperedNonce = (byte[])payload.Nonce.Clone();
        tamperedNonce[0] ^= 0x01;

        string tampered = (payload with { Nonce = tamperedNonce }).Serialize();
        Assert.ThrowsAny<CryptographicException>(() => service.Decrypt(tampered));
    }

    [Fact]
    public void Decrypt_TamperedTag_ThrowsCryptographicException()
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);

        EncryptedPayload payload = EncryptedPayload.Parse(service.Encrypt("tamper-tag"));
        byte[] tamperedTag = (byte[])payload.AuthenticationTag.Clone();
        tamperedTag[0] ^= 0x01;

        string tampered = (payload with { AuthenticationTag = tamperedTag }).Serialize();
        Assert.ThrowsAny<CryptographicException>(() => service.Decrypt(tampered));
    }

    [Theory]
    [InlineData("Account:Phone")]
    [InlineData("")]
    [InlineData(null)]
    public void Decrypt_WrongAssociatedData_ThrowsCryptographicException(string? wrongAad)
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);

        string encrypted = service.Encrypt("user@example.com", "Account:Email");
        Assert.ThrowsAny<CryptographicException>(() => service.Decrypt(encrypted, wrongAad));
    }

    [Fact]
    public void Decrypt_WrongEncryptionKey_ThrowsCryptographicException()
    {
        using var keyProvider1 = TestCryptoFixtures.CreateKeyProvider();
        using var keyProvider2 = TestCryptoFixtures.CreateKeyProvider();
        var service1 = TestCryptoFixtures.CreateEncryptionService(keyProvider1);
        var service2 = TestCryptoFixtures.CreateEncryptionService(keyProvider2);

        string encrypted = service1.Encrypt("secret-value");
        Assert.ThrowsAny<CryptographicException>(() => service2.Decrypt(encrypted));
    }

    [Fact]
    public void KeyRotation_NewEncryptionsUseActiveKey_OldKeyPayloadsStillDecrypt()
    {
        string key1 = TestCryptoFixtures.GenerateBase64Key(32);
        string key2 = TestCryptoFixtures.GenerateBase64Key(32);
        string hmacKey = TestCryptoFixtures.GenerateBase64Key(32);

        var v1Options = TestCryptoFixtures.CreateValidOptions(
            activeKeyId: "k1",
            dataKeys: new Dictionary<string, string>(StringComparer.Ordinal) { ["k1"] = key1 },
            blindIndexKey: hmacKey);

        using var providerV1 = TestCryptoFixtures.CreateKeyProvider(v1Options);
        var serviceV1 = TestCryptoFixtures.CreateEncryptionService(providerV1);
        string oldCiphertext = serviceV1.Encrypt("legacy-record");

        var v2Options = TestCryptoFixtures.CreateValidOptions(
            activeKeyId: "k2",
            dataKeys: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["k1"] = key1,
                ["k2"] = key2
            },
            blindIndexKey: hmacKey);

        using var providerV2 = TestCryptoFixtures.CreateKeyProvider(v2Options);
        var serviceV2 = TestCryptoFixtures.CreateEncryptionService(providerV2);
        string newCiphertext = serviceV2.Encrypt("new-record");

        Assert.Equal("k2", EncryptedPayload.Parse(newCiphertext).KeyId);
        Assert.Equal("legacy-record", serviceV2.Decrypt(oldCiphertext));
        Assert.Equal("new-record", serviceV2.Decrypt(newCiphertext));
    }

    [Fact]
    public void Decrypt_UnknownKeyId_ThrowsCryptographicException()
    {
        using var provider1 = TestCryptoFixtures.CreateKeyProvider(TestCryptoFixtures.CreateValidOptions(activeKeyId: "k1"));
        using var provider2 = TestCryptoFixtures.CreateKeyProvider(TestCryptoFixtures.CreateValidOptions(activeKeyId: "k2"));
        var service1 = TestCryptoFixtures.CreateEncryptionService(provider1);
        var service2 = TestCryptoFixtures.CreateEncryptionService(provider2);

        string encryptedWithK1 = service1.Encrypt("data");
        Assert.Throws<CryptographicException>(() => service2.Decrypt(encryptedWithK1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v1:k1:onlythree")]
    [InlineData("v2:k1:AAAAAAAAAAAAAAAA:AQID:AAAAAAAAAAAAAAAAAAAAAA==")]
    [InlineData("v1:bad$key:AAAAAAAAAAAAAAAA:AQID:AAAAAAAAAAAAAAAAAAAAAA==")]
    [InlineData("v1:k1:not-valid-base64!!!:AQID:AAAAAAAAAAAAAAAAAAAAAA==")]
    [InlineData("v1:k1:AAAA:AQID:AAAAAAAAAAAAAAAAAAAAAA==")]
    [InlineData("v1:k1:AAAAAAAAAAAAAAAA:AQID:AAAA")]
    public void Decrypt_MalformedPayload_ThrowsCryptographicException(string malformedPayload)
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateEncryptionService(keyProvider);

        Assert.Throws<CryptographicException>(() => service.Decrypt(malformedPayload));
    }
}
