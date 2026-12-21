using SuperKayyem.Security;

namespace SuperKayyem.Tests.Security;

public sealed class HmacBlindIndexServiceTests
{
    [Theory]
    [InlineData("User@Example.COM")]
    [InlineData("  user@example.com  ")]
    [InlineData("User@Example.Com\t")]
    public void ComputeIndex_NormalizedEmailVariants_ProduceIdenticalLowercaseHex(string emailVariant)
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateBlindIndexService(keyProvider);

        string expected = service.ComputeIndex("user@example.com");
        string actual = service.ComputeIndex(emailVariant);

        Assert.Equal(64, expected.Length);
        Assert.Equal(expected, expected.ToLowerInvariant());
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ComputeIndex_DistinctEmails_ProduceDifferentIndexes()
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateBlindIndexService(keyProvider);

        string index1 = service.ComputeIndex("user1@example.com");
        string index2 = service.ComputeIndex("user2@example.com");

        Assert.NotEqual(index1, index2);
    }

    [Fact]
    public void ComputeIndex_DifferentKeys_ProduceDifferentIndexesForSameEmail()
    {
        using var provider1 = TestCryptoFixtures.CreateKeyProvider();
        using var provider2 = TestCryptoFixtures.CreateKeyProvider();
        var service1 = TestCryptoFixtures.CreateBlindIndexService(provider1);
        var service2 = TestCryptoFixtures.CreateBlindIndexService(provider2);

        string index1 = service1.ComputeIndex("user@example.com");
        string index2 = service2.ComputeIndex("user@example.com");

        Assert.NotEqual(index1, index2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void ComputeIndex_NullOrWhitespace_ThrowsArgumentException(string? invalidInput)
    {
        using var keyProvider = TestCryptoFixtures.CreateKeyProvider();
        var service = TestCryptoFixtures.CreateBlindIndexService(keyProvider);

        Assert.Throws<ArgumentException>(() => service.ComputeIndex(invalidInput!));
    }
}
