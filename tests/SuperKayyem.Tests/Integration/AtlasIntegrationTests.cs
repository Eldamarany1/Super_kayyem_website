using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SuperKayyem.Models;
using SuperKayyem.Security;

namespace SuperKayyem.Tests.Integration;

[Trait("Category", "AtlasIntegration")]
public class AtlasIntegrationTests
{
    private const string IntegrationDbName = "SuperKayyem_IntegrationTests";
    private const string UserSecretsId = "5d6946f6-f7a5-4fb5-87ac-911aeac1d0d4";
    private static readonly Regex LowercaseHex64Regex = new("^[0-9a-f]{64}$", RegexOptions.Compiled);

    private static (
        string AtlasUri,
        IMongoDatabase RawDatabase,
        IFieldEncryptionService Encryption,
        IBlindIndexService BlindIndex) CreateAtlasDependencies()
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddUserSecrets(UserSecretsId)
            .AddEnvironmentVariables()
            .Build();

        string? atlasUri = config["MongoDBSettings:AtlasURI"];
        if (string.IsNullOrWhiteSpace(atlasUri))
        {
            throw new InvalidOperationException("MongoDBSettings:AtlasURI is not configured for integration tests.");
        }

        var keyOptions = new EncryptionKeyOptions();
        config.GetSection(EncryptionKeyOptions.SectionName).Bind(keyOptions);

        var validation = new EncryptionKeyOptionsValidator().Validate(null, keyOptions);
        if (validation.Failed)
        {
            throw new InvalidOperationException($"EncryptionKeys configuration is invalid: {validation.FailureMessage}");
        }

        var keyProvider = new ConfigurationKeyProvider(Options.Create(keyOptions));
        var encryption = new AesGcmFieldEncryptionService(keyProvider);
        var blindIndex = new HmacBlindIndexService(keyProvider);

        var client = new MongoClient(atlasUri);
        var rawDatabase = client.GetDatabase(IntegrationDbName);

        return (atlasUri, rawDatabase, encryption, blindIndex);
    }

    private static SuperKayyemDbContext CreateDbContext(
        string atlasUri,
        IFieldEncryptionService encryption,
        IBlindIndexService blindIndex)
    {
        var options = new DbContextOptionsBuilder<SuperKayyemDbContext>()
            .UseMongoDB(atlasUri, IntegrationDbName)
            .Options;

        return new SuperKayyemDbContext(options, encryption, blindIndex);
    }

    private static int NextId() => Random.Shared.Next(100_000_000, int.MaxValue);

    private static void AssertEncryptedEnvelope(BsonValue value)
    {
        Assert.True(value.IsString, $"Expected encrypted BSON string but got {value.BsonType}.");
        string str = value.AsString;
        Assert.StartsWith("v1:", str, StringComparison.Ordinal);
        EncryptedPayload parsed = EncryptedPayload.Parse(str);
        Assert.Equal("v1", parsed.Version);
    }

    private static void AssertValidHexHash(BsonValue value)
    {
        Assert.True(value.IsString, $"Expected EmailHash BSON string but got {value.BsonType}.");
        Assert.Matches(LowercaseHex64Regex, value.AsString);
    }

    [Fact]
    public async Task Account_Crud_Encryption_ArabicUtf8_Children_InterestsMutation_And_BlindIndexLookup()
    {
        var (atlasUri, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var rawCollection = rawDb.GetCollection<BsonDocument>("Accounts");
        int id = NextId();
        int childId = NextId();
        string email = $"Atlas.Test.{id}@Example.COM";
        string expectedHash = blindIndex.ComputeIndex(email);

        try
        {
            // Create
            await using (var writeCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                writeCtx.Accounts.Add(new Account
                {
                    Id = id,
                    FirstName = "عبدالرحمن",
                    LastName = "القاسمي",
                    Email = email,
                    Password = "hashed-test-password",
                    Gender = "ذكر",
                    ProfilePictureUrl = "https://cdn.example.test/avatar.png",
                    DateOfBirth = new DateTime(1995, 3, 15, 0, 0, 0, DateTimeKind.Utc),
                    Children =
                    [
                        new Child
                        {
                            Id = childId,
                            Name = "ليلى",
                            Age = 7,
                            Gender = "أنثى",
                            Interests = ["القراءة", "العلوم"]
                        }
                    ]
                });

                await writeCtx.SaveChangesAsync();
            }

            // Inspect raw BSON
            BsonDocument? rawDoc = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync();
            Assert.NotNull(rawDoc);
            AssertEncryptedEnvelope(rawDoc!["FirstName"]);
            AssertEncryptedEnvelope(rawDoc["LastName"]);
            AssertEncryptedEnvelope(rawDoc["Email"]);
            AssertEncryptedEnvelope(rawDoc["Gender"]);
            AssertEncryptedEnvelope(rawDoc["ProfilePictureUrl"]);
            AssertValidHexHash(rawDoc["EmailHash"]);
            Assert.Equal(expectedHash, rawDoc["EmailHash"].AsString);

            BsonArray rawChildren = rawDoc["Children"].AsBsonArray;
            Assert.Single(rawChildren);
            BsonDocument rawChild = rawChildren[0].AsBsonDocument;
            AssertEncryptedEnvelope(rawChild["Name"]);
            AssertEncryptedEnvelope(rawChild["Gender"]);
            AssertEncryptedEnvelope(rawChild["Interests"]);

            // Blind index lookup + decrypted read + in-place Interests mutation
            await using (var readUpdateCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                Account? found = await readUpdateCtx.Accounts.FirstOrDefaultAsync(a => a.EmailHash == expectedHash);
                Assert.NotNull(found);
                Assert.Equal(id, found!.Id);
                Assert.Equal("عبدالرحمن", found.FirstName);
                Assert.Equal("القاسمي", found.LastName);
                Assert.Equal(email, found.Email);
                Assert.Equal("ذكر", found.Gender);
                Assert.Equal("https://cdn.example.test/avatar.png", found.ProfilePictureUrl);

                Assert.Single(found.Children);
                Assert.Equal("ليلى", found.Children[0].Name);
                Assert.Equal("أنثى", found.Children[0].Gender);
                Assert.Equal(new[] { "القراءة", "العلوم" }, found.Children[0].Interests);

                // In-place mutation of List<string>? (relies on ValueComparer)
                found.Children[0].Interests!.Add("الفلك");
                await readUpdateCtx.SaveChangesAsync();
            }

            // Verify mutated Interests persisted & re-decrypted
            await using (var verifyCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                Account? reloaded = await verifyCtx.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id);
                Assert.NotNull(reloaded);
                Assert.Equal(new[] { "القراءة", "العلوم", "الفلك" }, reloaded!.Children[0].Interests);
            }

            // Delete via EF Core
            await using (var deleteCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                Account? toDelete = await deleteCtx.Accounts.FirstOrDefaultAsync(a => a.Id == id);
                Assert.NotNull(toDelete);
                deleteCtx.Accounts.Remove(toDelete!);
                await deleteCtx.SaveChangesAsync();
            }

            BsonDocument? afterDelete = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync();
            Assert.Null(afterDelete);
        }
        finally
        {
            await rawCollection.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id));
        }
    }

    [Fact]
    public async Task Account_StoryPurchaseRecord_PreservesNonStringBsonTypes_And_EncryptsStoryTitle()
    {
        var (atlasUri, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var rawCollection = rawDb.GetCollection<BsonDocument>("Accounts");
        int id = NextId();
        var purchasedAt = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        try
        {
            await using (var writeCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                writeCtx.Accounts.Add(new Account
                {
                    Id = id,
                    FirstName = "Nadia",
                    LastName = "Samir",
                    Email = $"purchase.{id}@example.com",
                    Password = "hash",
                    Gender = "Female",
                    PurchasedStories =
                    [
                        new StoryPurchaseRecord
                        {
                            StoryId = 42,
                            StoryTitle = "The Honest Fox",
                            PricePaid = 24.50m,
                            PurchasedAt = purchasedAt
                        }
                    ]
                });
                await writeCtx.SaveChangesAsync();
            }

            BsonDocument? rawDoc = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync();
            Assert.NotNull(rawDoc);

            BsonArray rawPurchases = rawDoc!["PurchasedStories"].AsBsonArray;
            Assert.Single(rawPurchases);
            BsonDocument rawPurchase = rawPurchases[0].AsBsonDocument;

            AssertEncryptedEnvelope(rawPurchase["StoryTitle"]);
            Assert.False(rawPurchase["StoryId"].IsString);
            Assert.True(rawPurchase["StoryId"].IsInt32);
            Assert.False(rawPurchase["PricePaid"].IsString);
            Assert.False(rawPurchase["PurchasedAt"].IsString);
            Assert.True(rawPurchase["PurchasedAt"].IsValidDateTime);

            await using var readCtx = CreateDbContext(atlasUri, encryption, blindIndex);
            Account? loaded = await readCtx.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id);
            Assert.NotNull(loaded);
            Assert.Single(loaded!.PurchasedStories!);
            Assert.Equal(42, loaded.PurchasedStories![0].StoryId);
            Assert.Equal("The Honest Fox", loaded.PurchasedStories[0].StoryTitle);
            Assert.Equal(24.50m, loaded.PurchasedStories[0].PricePaid);
        }
        finally
        {
            await rawCollection.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id));
        }
    }

    [Fact]
    public async Task AdminUser_Crud_Encryption_RoundTrip_And_BlindIndexLookup()
    {
        var (atlasUri, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var rawCollection = rawDb.GetCollection<BsonDocument>("admin_users");
        int id = NextId();
        string email = $"Admin.Atlas.{id}@Example.COM";
        string expectedHash = blindIndex.ComputeIndex(email);

        try
        {
            await using (var writeCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                writeCtx.AdminUsers.Add(new AdminUser
                {
                    Id = id,
                    FullName = "المشرف العام",
                    Email = email,
                    Password = "hashed-admin-password",
                    Role = "Admin",
                    Status = "Approved"
                });
                await writeCtx.SaveChangesAsync();
            }

            BsonDocument? rawDoc = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync();
            Assert.NotNull(rawDoc);
            AssertEncryptedEnvelope(rawDoc!["FullName"]);
            AssertEncryptedEnvelope(rawDoc["Email"]);
            AssertValidHexHash(rawDoc["EmailHash"]);
            Assert.Equal(expectedHash, rawDoc["EmailHash"].AsString);

            await using (var readUpdateCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                AdminUser? found = await readUpdateCtx.AdminUsers.FirstOrDefaultAsync(u => u.EmailHash == expectedHash);
                Assert.NotNull(found);
                Assert.Equal("المشرف العام", found!.FullName);
                Assert.Equal(email, found.Email);

                found.FullName = "Updated Admin";
                await readUpdateCtx.SaveChangesAsync();
            }

            await using (var deleteCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                AdminUser? found = await deleteCtx.AdminUsers.FirstOrDefaultAsync(u => u.Id == id);
                Assert.NotNull(found);
                Assert.Equal("Updated Admin", found!.FullName);

                deleteCtx.AdminUsers.Remove(found);
                await deleteCtx.SaveChangesAsync();
            }

            BsonDocument? afterDelete = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync();
            Assert.Null(afterDelete);
        }
        finally
        {
            await rawCollection.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id));
        }
    }

    [Fact]
    public async Task Story_Crud_PdfUrl_Pages_And_Ratings_NullAccountName()
    {
        var (atlasUri, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var rawCollection = rawDb.GetCollection<BsonDocument>("Stories");
        int id = NextId();

        try
        {
            await using (var writeCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                writeCtx.Stories.Add(new Story
                {
                    Id = id,
                    Title = "حكاية الصدق",
                    Slug = $"story-{id}",
                    Category = "الصدق",
                    Description = "قصة تربوية",
                    Price = 15.0m,
                    PdfUrl = "https://cdn.example.test/stories/honesty.pdf",
                    PageCount = 1,
                    Pages =
                    [
                        new StoryPageItem
                        {
                            PageNum = 1,
                            Headline = "الفصل الأول",
                            Content = "في قرية جميلة عاش طفل صادق.",
                            IllustrationUrl = "https://cdn.example.test/pages/1.png"
                        }
                    ],
                    Ratings =
                    [
                        new StoryRating
                        {
                            AccountId = 1,
                            AccountName = null,
                            Score = 5.0
                        },
                        new StoryRating
                        {
                            AccountId = 2,
                            AccountName = "أم عمر",
                            Score = 4.5
                        }
                    ]
                });
                await writeCtx.SaveChangesAsync();
            }

            BsonDocument? rawDoc = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync();
            Assert.NotNull(rawDoc);
            AssertEncryptedEnvelope(rawDoc!["PdfUrl"]);

            BsonArray rawPages = rawDoc["Pages"].AsBsonArray;
            Assert.Single(rawPages);
            BsonDocument rawPage = rawPages[0].AsBsonDocument;
            AssertEncryptedEnvelope(rawPage["Headline"]);
            AssertEncryptedEnvelope(rawPage["Content"]);
            AssertEncryptedEnvelope(rawPage["IllustrationUrl"]);

            BsonArray rawRatings = rawDoc["Ratings"].AsBsonArray;
            Assert.Equal(2, rawRatings.Count);
            Assert.True(rawRatings[0]["AccountName"].IsBsonNull);
            AssertEncryptedEnvelope(rawRatings[1]["AccountName"]);

            await using (var readUpdateCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                Story? found = await readUpdateCtx.Stories.FirstOrDefaultAsync(s => s.Id == id);
                Assert.NotNull(found);
                Assert.Equal("https://cdn.example.test/stories/honesty.pdf", found!.PdfUrl);
                Assert.Single(found.Pages);
                Assert.Equal("الفصل الأول", found.Pages[0].Headline);
                Assert.Equal("في قرية جميلة عاش طفل صادق.", found.Pages[0].Content);
                Assert.Equal("https://cdn.example.test/pages/1.png", found.Pages[0].IllustrationUrl);

                Assert.Equal(2, found.Ratings.Count);
                Assert.Null(found.Ratings[0].AccountName);
                Assert.Equal("أم عمر", found.Ratings[1].AccountName);

                found.PdfUrl = null;
                await readUpdateCtx.SaveChangesAsync();
            }

            await using (var deleteCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                Story? found = await deleteCtx.Stories.FirstOrDefaultAsync(s => s.Id == id);
                Assert.NotNull(found);
                Assert.Null(found!.PdfUrl);

                deleteCtx.Stories.Remove(found);
                await deleteCtx.SaveChangesAsync();
            }

            BsonDocument? afterDelete = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync();
            Assert.Null(afterDelete);
        }
        finally
        {
            await rawCollection.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id));
        }
    }

    [Fact]
    public async Task Article_Crud_And_EncryptedAuthorFields()
    {
        var (atlasUri, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var rawCollection = rawDb.GetCollection<BsonDocument>("articles");
        int id = NextId();

        try
        {
            await using (var writeCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                writeCtx.Articles.Add(new Article
                {
                    Id = id,
                    Title = "التربية بالقدوة",
                    Category = "التربية الإيجابية",
                    ImageUrl = "https://cdn.example.test/article.png",
                    Introduction = "مقدمة",
                    BodyContent = "موضوع",
                    Conclusion = "خاتمة",
                    AuthorName = "د. سلمى",
                    AuthorEmail = $"salma.{id}@example.com"
                });
                await writeCtx.SaveChangesAsync();
            }

            BsonDocument? rawDoc = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync();
            Assert.NotNull(rawDoc);
            AssertEncryptedEnvelope(rawDoc!["AuthorName"]);
            AssertEncryptedEnvelope(rawDoc["AuthorEmail"]);

            await using (var readUpdateCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                Article? found = await readUpdateCtx.Articles.FirstOrDefaultAsync(a => a.Id == id);
                Assert.NotNull(found);
                Assert.Equal("د. سلمى", found!.AuthorName);
                Assert.Equal($"salma.{id}@example.com", found.AuthorEmail);

                found.AuthorName = "د. سلمى أحمد";
                await readUpdateCtx.SaveChangesAsync();
            }

            await using (var deleteCtx = CreateDbContext(atlasUri, encryption, blindIndex))
            {
                Article? found = await deleteCtx.Articles.FirstOrDefaultAsync(a => a.Id == id);
                Assert.NotNull(found);
                Assert.Equal("د. سلمى أحمد", found!.AuthorName);

                deleteCtx.Articles.Remove(found);
                await deleteCtx.SaveChangesAsync();
            }

            BsonDocument? afterDelete = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", id)).FirstOrDefaultAsync();
            Assert.Null(afterDelete);
        }
        finally
        {
            await rawCollection.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id));
        }
    }
}
