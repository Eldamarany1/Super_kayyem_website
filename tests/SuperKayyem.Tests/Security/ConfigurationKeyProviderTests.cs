using Microsoft.Extensions.Options;
using SuperKayyem.Security;

namespace SuperKayyem.Tests.Security;

public sealed class ConfigurationKeyProviderTests
{
    [Fact]
    public void ValidKeys_LoadsActiveAndBlindIndexKeys_AndPassesValidator()
    {
        EncryptionKeyOptions options = TestCryptoFixtures.CreateValidOptions();
        var validator = new EncryptionKeyOptionsValidator();

        ValidateOptionsResult validation = validator.Validate(null, options);
        Assert.True(validation.Succeeded);

        using var provider = TestCryptoFixtures.CreateKeyProvider(options);
        Assert.Equal("k1", provider.ActiveKeyId);

        (string keyId, ReadOnlyMemory<byte> activeKey) = provider.GetActiveEncryptionKey();
        Assert.Equal("k1", keyId);
        Assert.Equal(32, activeKey.Length);
        Assert.Equal(activeKey.ToArray(), provider.GetEncryptionKey("k1").ToArray());
        Assert.True(provider.GetBlindIndexKey().Length >= 32);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("k-missing")]
    public void MissingOrUnknownActiveKeyId_FailsClosed(string activeKeyId)
    {
        EncryptionKeyOptions options = TestCryptoFixtures.CreateValidOptions();
        options.ActiveKeyId = activeKeyId;

        var validator = new EncryptionKeyOptionsValidator();
        Assert.True(validator.Validate(null, options).Failed);
        Assert.Throws<InvalidOperationException>(() => new ConfigurationKeyProvider(Options.Create(options)));
    }

    [Fact]
    public void EmptyDataKeysOrMissingBlindIndexKey_FailsClosed()
    {
        EncryptionKeyOptions noDataKeys = TestCryptoFixtures.CreateValidOptions();
        noDataKeys.DataKeys.Clear();

        EncryptionKeyOptions noBlindKey = TestCryptoFixtures.CreateValidOptions();
        noBlindKey.BlindIndexKey = string.Empty;

        var validator = new EncryptionKeyOptionsValidator();
        Assert.True(validator.Validate(null, noDataKeys).Failed);
        Assert.True(validator.Validate(null, noBlindKey).Failed);

        Assert.Throws<InvalidOperationException>(() => new ConfigurationKeyProvider(Options.Create(noDataKeys)));
        Assert.Throws<InvalidOperationException>(() => new ConfigurationKeyProvider(Options.Create(noBlindKey)));
    }

    [Fact]
    public void InvalidBase64_ThrowsFormatException_AndFailsValidator()
    {
        EncryptionKeyOptions badAes = TestCryptoFixtures.CreateValidOptions();
        badAes.DataKeys["k1"] = "not-valid-base64!!!";

        EncryptionKeyOptions badHmac = TestCryptoFixtures.CreateValidOptions();
        badHmac.BlindIndexKey = "not-valid-base64!!!";

        var validator = new EncryptionKeyOptionsValidator();
        Assert.True(validator.Validate(null, badAes).Failed);
        Assert.True(validator.Validate(null, badHmac).Failed);

        Assert.Throws<FormatException>(() => new ConfigurationKeyProvider(Options.Create(badAes)));
        Assert.Throws<FormatException>(() => new ConfigurationKeyProvider(Options.Create(badHmac)));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(33)]
    public void WrongAesKeyLength_FailsClosed(int byteLength)
    {
        EncryptionKeyOptions options = TestCryptoFixtures.CreateValidOptions(
            dataKeys: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["k1"] = TestCryptoFixtures.GenerateBase64Key(byteLength)
            });

        var validator = new EncryptionKeyOptionsValidator();
        Assert.True(validator.Validate(null, options).Failed);
        Assert.Throws<InvalidOperationException>(() => new ConfigurationKeyProvider(Options.Create(options)));
    }

    [Fact]
    public void ShortBlindIndexKey_FailsClosed()
    {
        EncryptionKeyOptions options = TestCryptoFixtures.CreateValidOptions(
            blindIndexKey: TestCryptoFixtures.GenerateBase64Key(31));

        var validator = new EncryptionKeyOptionsValidator();
        Assert.True(validator.Validate(null, options).Failed);
        Assert.Throws<InvalidOperationException>(() => new ConfigurationKeyProvider(Options.Create(options)));
    }

    [Fact]
    public void ReusedAesKeyAsBlindIndexKey_FailsClosed()
    {
        string sharedKey = TestCryptoFixtures.GenerateBase64Key(32);
        EncryptionKeyOptions options = TestCryptoFixtures.CreateValidOptions(
            activeKeyId: "k1",
            dataKeys: new Dictionary<string, string>(StringComparer.Ordinal) { ["k1"] = sharedKey },
            blindIndexKey: sharedKey);

        var validator = new EncryptionKeyOptionsValidator();
        Assert.True(validator.Validate(null, options).Failed);
        Assert.Throws<InvalidOperationException>(() => new ConfigurationKeyProvider(Options.Create(options)));
    }

    [Theory]
    [InlineData("k-unknown")]
    [InlineData("")]
    [InlineData("   ")]
    public void GetEncryptionKey_UnknownKeyId_ThrowsKeyNotFoundException(string keyId)
    {
        using var provider = TestCryptoFixtures.CreateKeyProvider();
        Assert.Throws<KeyNotFoundException>(() => provider.GetEncryptionKey(keyId));
    }

    [Fact]
    public void Dispose_ZeroesKeyBuffersAndThrowsObjectDisposedOnSubsequentCalls()
    {
        var provider = TestCryptoFixtures.CreateKeyProvider();
        ReadOnlyMemory<byte> keyRef = provider.GetEncryptionKey("k1");
        ReadOnlyMemory<byte> blindRef = provider.GetBlindIndexKey();

        provider.Dispose();
        provider.Dispose(); // idempotent

        Assert.All(keyRef.ToArray(), b => Assert.Equal(0, b));
        Assert.All(blindRef.ToArray(), b => Assert.Equal(0, b));
        Assert.Throws<ObjectDisposedException>(() => _ = provider.ActiveKeyId);
        Assert.Throws<ObjectDisposedException>(() => provider.GetActiveEncryptionKey());
        Assert.Throws<ObjectDisposedException>(() => provider.GetEncryptionKey("k1"));
        Assert.Throws<ObjectDisposedException>(() => provider.GetBlindIndexKey());
    }
}
