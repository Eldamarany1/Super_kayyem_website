using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SuperKayyem.Models;
using SuperKayyem.Security;

namespace SuperKayyem.Tests.Security;

public class DbContextEncryptionTests
{
    private static SuperKayyemDbContext CreateInMemoryContext(
        string dbName,
        IFieldEncryptionService? encryptionService = null,
        IBlindIndexService? blindIndexService = null)
    {
        var options = new DbContextOptionsBuilder<SuperKayyemDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new SuperKayyemDbContext(options, encryptionService, blindIndexService);
    }

    [Fact]
    public async Task RoundTrip_Account_AdminUser_Story_Article_ThroughDbContext_PreservesValues()
    {
        string dbName = nameof(RoundTrip_Account_AdminUser_Story_Article_ThroughDbContext_PreservesValues);
        var encryption = TestCryptoFixtures.CreateEncryptionService();
        var blindIndex = TestCryptoFixtures.CreateBlindIndexService();

        await using (var writeCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            writeCtx.Accounts.Add(new Account
            {
                Id = 1,
                FirstName = "Omar",
                LastName = "Hassan",
                Email = "Omar@Example.com",
                Password = "hashed-password",
                Gender = "Male",
                ProfilePictureUrl = "https://cdn.example.test/avatar.png",
                DateOfBirth = new DateTime(1992, 5, 1, 0, 0, 0, DateTimeKind.Utc)
            });

            writeCtx.AdminUsers.Add(new AdminUser
            {
                Id = 1,
                FullName = "Admin Leader",
                Email = "admin@example.com",
                Password = "hashed-admin-password",
                Role = "SuperAdmin",
                Status = "Approved"
            });

            writeCtx.Stories.Add(new Story
            {
                Id = 1,
                Title = "Kindness",
                Slug = "kindness",
                Category = "Values",
                Description = "A story",
                PdfUrl = "https://cdn.example.test/story.pdf"
            });

            writeCtx.Articles.Add(new Article
            {
                Id = 1,
                Title = "Parenting",
                Introduction = "Intro",
                BodyContent = "Body",
                Conclusion = "End",
                AuthorName = "Dr. Salma",
                AuthorEmail = "salma@example.com"
            });

            await writeCtx.SaveChangesAsync();
        }

        await using (var readCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            var account = await readCtx.Accounts.SingleAsync(a => a.Id == 1);
            Assert.Equal("Omar", account.FirstName);
            Assert.Equal("Hassan", account.LastName);
            Assert.Equal("Omar@Example.com", account.Email);
            Assert.Equal("Male", account.Gender);
            Assert.Equal("https://cdn.example.test/avatar.png", account.ProfilePictureUrl);

            var admin = await readCtx.AdminUsers.SingleAsync(u => u.Id == 1);
            Assert.Equal("Admin Leader", admin.FullName);
            Assert.Equal("admin@example.com", admin.Email);

            var story = await readCtx.Stories.SingleAsync(s => s.Id == 1);
            Assert.Equal("https://cdn.example.test/story.pdf", story.PdfUrl);

            var article = await readCtx.Articles.SingleAsync(a => a.Id == 1);
            Assert.Equal("Dr. Salma", article.AuthorName);
            Assert.Equal("salma@example.com", article.AuthorEmail);
        }
    }

    [Fact]
    public async Task ArabicText_RoundTrip_ThroughDbContext_PreservesUtf8()
    {
        string dbName = nameof(ArabicText_RoundTrip_ThroughDbContext_PreservesUtf8);
        var encryption = TestCryptoFixtures.CreateEncryptionService();
        var blindIndex = TestCryptoFixtures.CreateBlindIndexService();

        const string arabicFirstName = "عبدالرحمن";
        const string arabicLastName = "القاسمي";
        const string arabicChildName = "ليلى الصغيرة";
        const string arabicPageContent = "كان يا ما كان في قديم الزمان قصة جميلة للأطفال 🌟";

        await using (var writeCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            writeCtx.Accounts.Add(new Account
            {
                Id = 10,
                FirstName = arabicFirstName,
                LastName = arabicLastName,
                Email = "arabic.parent@example.com",
                Password = "hash",
                Gender = "ذكر",
                Children =
                [
                    new Child { Id = 101, Name = arabicChildName, Age = 7, Gender = "أنثى" }
                ]
            });

            writeCtx.Stories.Add(new Story
            {
                Id = 10,
                Title = "حكاية",
                Slug = "hekaya",
                Pages =
                [
                    new StoryPageItem { PageNum = 1, Headline = "البداية", Content = arabicPageContent }
                ]
            });

            await writeCtx.SaveChangesAsync();
        }

        await using (var readCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            var account = await readCtx.Accounts.SingleAsync(a => a.Id == 10);
            Assert.Equal(arabicFirstName, account.FirstName);
            Assert.Equal(arabicLastName, account.LastName);
            Assert.Single(account.Children);
            Assert.Equal(arabicChildName, account.Children[0].Name);

            var story = await readCtx.Stories.SingleAsync(s => s.Id == 10);
            Assert.Single(story.Pages);
            Assert.Equal("البداية", story.Pages[0].Headline);
            Assert.Equal(arabicPageContent, story.Pages[0].Content);
        }
    }

    [Fact]
    public async Task NullAndEmptyStrings_RoundTrip_PreservesNullAndEmpty()
    {
        string dbName = nameof(NullAndEmptyStrings_RoundTrip_PreservesNullAndEmpty);
        var encryption = TestCryptoFixtures.CreateEncryptionService();

        await using (var writeCtx = CreateInMemoryContext(dbName, encryption))
        {
            writeCtx.Accounts.Add(new Account
            {
                Id = 20,
                FirstName = "",
                LastName = "User",
                Email = "nulltest@example.com",
                Password = "hash",
                Gender = "",
                ProfilePictureUrl = null,
                Children =
                [
                    new Child { Id = 201, Name = "Kid", Age = 6, Gender = null, Interests = null }
                ]
            });

            writeCtx.Stories.Add(new Story
            {
                Id = 20,
                Title = "Null PDF Story",
                Slug = "null-pdf",
                PdfUrl = null,
                Pages =
                [
                    new StoryPageItem { PageNum = 1, Headline = null, Content = "", IllustrationUrl = null }
                ]
            });

            await writeCtx.SaveChangesAsync();
        }

        await using (var readCtx = CreateInMemoryContext(dbName, encryption))
        {
            var account = await readCtx.Accounts.SingleAsync(a => a.Id == 20);
            Assert.Equal(string.Empty, account.FirstName);
            Assert.Equal(string.Empty, account.Gender);
            Assert.Null(account.ProfilePictureUrl);
            Assert.Null(account.Children[0].Gender);

            var story = await readCtx.Stories.SingleAsync(s => s.Id == 20);
            Assert.Null(story.PdfUrl);
            Assert.Null(story.Pages[0].Headline);
            Assert.Equal(string.Empty, story.Pages[0].Content);
            Assert.Null(story.Pages[0].IllustrationUrl);
        }
    }

    [Fact]
    public void AadIsolation_ModelConverters_RejectCrossFieldOrCrossCollectionDecryption()
    {
        var encryption = TestCryptoFixtures.CreateEncryptionService();

        var accountEmailConverter = EncryptedValueConverterFactory.CreateStringConverter(encryption, "Accounts:Account:Email");
        var accountFirstNameConverter = EncryptedValueConverterFactory.CreateStringConverter(encryption, "Accounts:Account:FirstName");
        var adminEmailConverter = EncryptedValueConverterFactory.CreateStringConverter(encryption, "admin_users:AdminUser:Email");

        string encryptedAccountEmail = (string)accountEmailConverter.ConvertToProvider("user@example.com")!;

        Assert.Equal("user@example.com", (string)accountEmailConverter.ConvertFromProvider(encryptedAccountEmail)!);
        Assert.ThrowsAny<CryptographicException>(() => adminEmailConverter.ConvertFromProvider(encryptedAccountEmail));
        Assert.ThrowsAny<CryptographicException>(() => accountFirstNameConverter.ConvertFromProvider(encryptedAccountEmail));
    }

    [Fact]
    public async Task OwnedEntities_EncryptionAndDecryption_AccountAndStorySubdocuments()
    {
        string dbName = nameof(OwnedEntities_EncryptionAndDecryption_AccountAndStorySubdocuments);
        var encryption = TestCryptoFixtures.CreateEncryptionService();

        await using (var writeCtx = CreateInMemoryContext(dbName, encryption))
        {
            writeCtx.Accounts.Add(new Account
            {
                Id = 30,
                FirstName = "Nadia",
                LastName = "Ali",
                Email = "nadia@example.com",
                Password = "hash",
                Gender = "Female",
                Children =
                [
                    new Child { Id = 301, Name = "Zayd", Age = 8, Gender = "Male", Interests = ["Science", "Reading"] }
                ],
                PurchasedStories =
                [
                    new StoryPurchaseRecord { StoryId = 5, StoryTitle = "The Honest Fox", PricePaid = 19.99m }
                ]
            });

            writeCtx.Stories.Add(new Story
            {
                Id = 30,
                Title = "The Honest Fox",
                Slug = "honest-fox",
                Pages =
                [
                    new StoryPageItem
                    {
                        PageNum = 1,
                        Headline = "Chapter 1",
                        Content = "Once upon a time",
                        IllustrationUrl = "https://cdn.example.test/p1.png"
                    }
                ],
                Ratings =
                [
                    new StoryRating { AccountId = 30, AccountName = "Nadia Ali", Score = 5 }
                ]
            });

            await writeCtx.SaveChangesAsync();
        }

        await using (var readCtx = CreateInMemoryContext(dbName, encryption))
        {
            var account = await readCtx.Accounts.SingleAsync(a => a.Id == 30);
            Assert.Single(account.Children);
            Assert.Equal("Zayd", account.Children[0].Name);
            Assert.Equal("Male", account.Children[0].Gender);
            Assert.Equal(new[] { "Science", "Reading" }, account.Children[0].Interests);

            Assert.Single(account.PurchasedStories!);
            Assert.Equal("The Honest Fox", account.PurchasedStories![0].StoryTitle);

            var story = await readCtx.Stories.SingleAsync(s => s.Id == 30);
            Assert.Single(story.Pages);
            Assert.Equal("Chapter 1", story.Pages[0].Headline);
            Assert.Equal("Once upon a time", story.Pages[0].Content);
            Assert.Equal("https://cdn.example.test/p1.png", story.Pages[0].IllustrationUrl);

            Assert.Single(story.Ratings);
            Assert.Equal("Nadia Ali", story.Ratings[0].AccountName);
        }
    }

    [Fact]
    public async Task ChildInterests_ValueComparer_DetectsInPlaceMutationAndPersists()
    {
        string dbName = nameof(ChildInterests_ValueComparer_DetectsInPlaceMutationAndPersists);
        var encryption = TestCryptoFixtures.CreateEncryptionService();

        await using (var setupCtx = CreateInMemoryContext(dbName, encryption))
        {
            setupCtx.Accounts.Add(new Account
            {
                Id = 40,
                FirstName = "Tariq",
                LastName = "Mansour",
                Email = "tariq@example.com",
                Password = "hash",
                Gender = "Male",
                Children =
                [
                    new Child { Id = 401, Name = "Sami", Age = 9, Interests = ["Math"] }
                ]
            });
            await setupCtx.SaveChangesAsync();
        }

        await using (var updateCtx = CreateInMemoryContext(dbName, encryption))
        {
            var account = await updateCtx.Accounts.SingleAsync(a => a.Id == 40);
            account.Children[0].Interests!.Add("Astronomy");
            await updateCtx.SaveChangesAsync();
        }

        await using (var verifyCtx = CreateInMemoryContext(dbName, encryption))
        {
            var account = await verifyCtx.Accounts.SingleAsync(a => a.Id == 40);
            Assert.Equal(new[] { "Math", "Astronomy" }, account.Children[0].Interests);
        }
    }

    [Fact]
    public async Task BlindIndexSynchronization_SaveChangesAndSaveChangesAsync_UpdatesEmailHashAndHasJsonIgnore()
    {
        string dbName = nameof(BlindIndexSynchronization_SaveChangesAndSaveChangesAsync_UpdatesEmailHashAndHasJsonIgnore);
        var encryption = TestCryptoFixtures.CreateEncryptionService();
        var blindIndex = TestCryptoFixtures.CreateBlindIndexService();

        string initialAccountHash = blindIndex.ComputeIndex("User@Example.COM");
        string updatedAccountHash = blindIndex.ComputeIndex("new.user@example.com");
        string initialAdminHash = blindIndex.ComputeIndex("Admin@Example.com");
        string updatedAdminHash = blindIndex.ComputeIndex("admin2@example.com");

        // Sync SaveChanges (Added)
        using (var syncCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            syncCtx.Accounts.Add(new Account
            {
                Id = 50,
                FirstName = "A",
                LastName = "B",
                Email = "  User@Example.COM ",
                Password = "hash",
                Gender = "Female"
            });

            syncCtx.AdminUsers.Add(new AdminUser
            {
                Id = 50,
                FullName = "Admin One",
                Email = "Admin@Example.com",
                Password = "hash"
            });

            syncCtx.SaveChanges();
        }

        await using (var checkAddCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            var account = await checkAddCtx.Accounts.SingleAsync(a => a.Id == 50);
            var admin = await checkAddCtx.AdminUsers.SingleAsync(u => u.Id == 50);

            Assert.Equal(initialAccountHash, account.EmailHash);
            Assert.Equal(initialAdminHash, admin.EmailHash);

            // Verify [JsonIgnore] prevents EmailHash serialization
            string accountJson = JsonSerializer.Serialize(account);
            string adminJson = JsonSerializer.Serialize(admin);
            Assert.DoesNotContain("EmailHash", accountJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("EmailHash", adminJson, StringComparison.OrdinalIgnoreCase);

            // Async SaveChangesAsync (Modified)
            account.Email = "new.user@example.com";
            admin.Email = "admin2@example.com";
            await checkAddCtx.SaveChangesAsync();
        }

        await using (var checkUpdateCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            var account = await checkUpdateCtx.Accounts.SingleAsync(a => a.Id == 50);
            var admin = await checkUpdateCtx.AdminUsers.SingleAsync(u => u.Id == 50);

            Assert.Equal(updatedAccountHash, account.EmailHash);
            Assert.Equal(updatedAdminHash, admin.EmailHash);
        }
    }

    [Fact]
    public async Task ChangeTracking_AsNoTrackingAndUnrelatedUpdate_DoNotCorruptEncryptedValues()
    {
        string dbName = nameof(ChangeTracking_AsNoTrackingAndUnrelatedUpdate_DoNotCorruptEncryptedValues);
        var encryption = TestCryptoFixtures.CreateEncryptionService();
        var blindIndex = TestCryptoFixtures.CreateBlindIndexService();

        await using (var setupCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            setupCtx.Accounts.Add(new Account
            {
                Id = 60,
                FirstName = "Layla",
                LastName = "Noor",
                Email = "layla@example.com",
                Password = "hash",
                Gender = "Female",
                IsDeleted = false
            });
            await setupCtx.SaveChangesAsync();
        }

        await using (var noTrackCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            var account = await noTrackCtx.Accounts.AsNoTracking().SingleAsync(a => a.Id == 60);
            Assert.Equal("Layla", account.FirstName);
            Assert.Equal("layla@example.com", account.Email);
        }

        await using (var updateCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            var account = await updateCtx.Accounts.SingleAsync(a => a.Id == 60);
            account.IsDeleted = true;
            await updateCtx.SaveChangesAsync();
        }

        await using (var verifyCtx = CreateInMemoryContext(dbName, encryption, blindIndex))
        {
            var account = await verifyCtx.Accounts.SingleAsync(a => a.Id == 60);
            Assert.True(account.IsDeleted);
            Assert.Equal("Layla", account.FirstName);
            Assert.Equal("Noor", account.LastName);
            Assert.Equal("layla@example.com", account.Email);
        }
    }

    [Theory]
    [InlineData("plaintext-not-encrypted")]
    [InlineData("v1:k1:onlythree")]
    [InlineData("v2:k1:AAAAAAAAAAAAAAAA:AAAA:AAAAAAAAAAAAAAAAAAAAAA==")]
    [InlineData("v1:k1:not_base64!:AAAA:AAAAAAAAAAAAAAAAAAAAAA==")]
    public void MalformedEncryptedPayload_FailsClosedWithCryptographicException(string malformedPayload)
    {
        var encryption = TestCryptoFixtures.CreateEncryptionService();

        Assert.Throws<CryptographicException>(() => encryption.Decrypt(malformedPayload, "Accounts:Account:Email"));
    }

    [Fact]
    public void InvalidKeyId_UnknownColonOrTooLong_FailsClosedWithCryptographicException()
    {
        var encryption = TestCryptoFixtures.CreateEncryptionService();
        string validPayload = encryption.Encrypt("secret@example.com", "Accounts:Account:Email");
        string[] parts = validPayload.Split(':');

        string unknownKeyIdPayload = $"v1:unknown-key:{parts[2]}:{parts[3]}:{parts[4]}";
        string colonInKeyIdPayload = $"v1:k:1:{parts[2]}:{parts[3]}:{parts[4]}";
        string over64KeyId = new string('k', 65);
        string tooLongKeyIdPayload = $"v1:{over64KeyId}:{parts[2]}:{parts[3]}:{parts[4]}";

        Assert.Throws<CryptographicException>(() => encryption.Decrypt(unknownKeyIdPayload, "Accounts:Account:Email"));
        Assert.Throws<CryptographicException>(() => encryption.Decrypt(colonInKeyIdPayload, "Accounts:Account:Email"));
        Assert.Throws<CryptographicException>(() => encryption.Decrypt(tooLongKeyIdPayload, "Accounts:Account:Email"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plaintext-value")]
    [InlineData("v1:k1:bad")]
    public void DecryptNullable_WithMalformedNonNullPayload_ThrowsCryptographicException(string malformedPayload)
    {
        var encryption = TestCryptoFixtures.CreateEncryptionService();

        Assert.Null(encryption.DecryptNullable(null, "Accounts:Account:ProfilePictureUrl"));
        Assert.Throws<CryptographicException>(() =>
            encryption.DecryptNullable(malformedPayload, "Accounts:Account:ProfilePictureUrl"));
    }
}
