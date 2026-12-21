using System.Reflection;
using System.Text.RegularExpressions;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using SuperKayyem.Controllers;
using SuperKayyem.Models;
using SuperKayyem.Security;
using SuperKayyem.Security.Auth;
using SuperKayyem.Security.Migration;
using Account = SuperKayyem.Models.Account;

namespace SuperKayyem.Tests.Integration;

[CollectionDefinition("AtlasMigrationSequential", DisableParallelization = true)]
public sealed class AtlasMigrationSequentialCollection;

[Collection("AtlasMigrationSequential")]
[Trait("Category", "AtlasMigrationTests")]
public class AtlasMigrationTests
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

    private static MigrationOptions CreateExecuteOptions(string? checkpointPath = null) => new()
    {
        Execute = true,
        ConfirmDatabaseName = IntegrationDbName,
        ExpectedDatabaseName = IntegrationDbName,
        BatchSize = 25,
        CheckpointFilePath = checkpointPath
    };

    private static int NextId() => Random.Shared.Next(100_000_000, int.MaxValue);

    private static void AssertEncryptedEnvelope(BsonValue value)
    {
        Assert.True(value.IsString, $"Expected encrypted BSON string but got {value.BsonType}.");
        string str = value.AsString;
        Assert.StartsWith("v1:", str, StringComparison.Ordinal);
        EncryptedPayload parsed = EncryptedPayload.Parse(str);
        Assert.Equal("v1", parsed.Version);
    }

    [Fact]
    public async Task PlaintextLegacyDocuments_AllCollections_MigrateAndVerifyRoundTripAndLogin()
    {
        var (atlasUri, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var accountsCol = rawDb.GetCollection<BsonDocument>("Accounts");
        var adminsCol = rawDb.GetCollection<BsonDocument>("admin_users");
        var storiesCol = rawDb.GetCollection<BsonDocument>("Stories");
        var articlesCol = rawDb.GetCollection<BsonDocument>("articles");

        int accountId = NextId();
        int adminId = NextId();
        int storyId = NextId();
        int articleId = NextId();
        int childId = NextId();

        string rawAccountEmail = $"  Legacy.User.{accountId}@Example.COM  ";
        string expectedAccountHash = blindIndex.ComputeIndex(rawAccountEmail);
        string rawAdminEmail = $"  Legacy.Admin.{adminId}@Example.COM ";
        string expectedAdminHash = blindIndex.ComputeIndex(rawAdminEmail);

        string checkpointFile = Path.Combine(Path.GetTempPath(), $"sk_mig_ckpt_{Guid.NewGuid():N}.json");

        try
        {
            var dob = new DateTime(1994, 8, 20, 0, 0, 0, DateTimeKind.Utc);
            var purchasedAt = new DateTime(2025, 11, 5, 10, 30, 0, DateTimeKind.Utc);

            await accountsCol.InsertOneAsync(new BsonDocument
            {
                ["_id"] = accountId,
                ["FirstName"] = "عبدالله",
                ["LastName"] = "السالم",
                ["Email"] = rawAccountEmail,
                ["Password"] = "LegacyPass123!",
                ["DateOfBirth"] = dob,
                ["Gender"] = "ذكر",
                ["ProfilePictureUrl"] = BsonNull.Value,
                ["OwnedStoryIds"] = new BsonArray { 1, 2 },
                ["CreatedAt"] = DateTime.UtcNow,
                ["IsDeleted"] = false,
                ["IsUpdated"] = false,
                ["Children"] = new BsonArray
                {
                    new BsonDocument
                    {
                        ["Id"] = childId,
                        ["Name"] = "سلمى",
                        ["Age"] = 6,
                        ["Gender"] = BsonNull.Value,
                        ["Interests"] = new BsonArray { "القراءة", "الرسم" },
                        ["CreatedAt"] = DateTime.UtcNow,
                        ["IsDeleted"] = false,
                        ["IsUpdated"] = false
                    }
                },
                ["PurchasedStories"] = new BsonArray
                {
                    new BsonDocument
                    {
                        ["StoryId"] = 77,
                        ["StoryTitle"] = "الأمانة",
                        ["PricePaid"] = new BsonDecimal128(19.95m),
                        ["PurchasedAt"] = purchasedAt
                    }
                }
            });

            await adminsCol.InsertOneAsync(new BsonDocument
            {
                ["_id"] = adminId,
                ["FullName"] = "مشرف قديم",
                ["Email"] = rawAdminEmail,
                ["Password"] = "AdminPass123!",
                ["Role"] = "Admin",
                ["Status"] = "Approved",
                ["RequestedAt"] = DateTime.UtcNow
            });

            await storiesCol.InsertOneAsync(new BsonDocument
            {
                ["_id"] = storyId,
                ["Title"] = "قصة قديمة",
                ["Slug"] = $"legacy-story-{storyId}",
                ["Category"] = "القيم",
                ["Description"] = "وصف",
                ["Price"] = new BsonDecimal128(10.0m),
                ["CoverImage"] = "/img/c.png",
                ["PdfUrl"] = "https://cdn.example.test/legacy.pdf",
                ["PageCount"] = 1,
                ["CreatedAt"] = DateTime.UtcNow,
                ["IsDeleted"] = false,
                ["IsUpdated"] = false,
                ["Pages"] = new BsonArray
                {
                    new BsonDocument
                    {
                        ["PageNum"] = 1,
                        ["Headline"] = "البداية",
                        ["HasSeparator"] = false,
                        ["Content"] = "نص عربي قديم 🌟",
                        ["IllustrationUrl"] = "https://cdn.example.test/p1.png"
                    }
                },
                ["Ratings"] = new BsonArray
                {
                    new BsonDocument
                    {
                        ["AccountId"] = accountId,
                        ["AccountName"] = "عبدالله السالم",
                        ["Score"] = 5.0,
                        ["CreatedAt"] = DateTime.UtcNow
                    },
                    new BsonDocument
                    {
                        ["AccountId"] = accountId + 1,
                        ["AccountName"] = BsonNull.Value,
                        ["Score"] = 4.0,
                        ["CreatedAt"] = DateTime.UtcNow
                    }
                }
            });

            await articlesCol.InsertOneAsync(new BsonDocument
            {
                ["_id"] = articleId,
                ["Title"] = "مقال قديم",
                ["Category"] = "التربية",
                ["ImageUrl"] = "/img/a.png",
                ["Introduction"] = "مقدمة",
                ["BodyContent"] = "محتوى",
                ["Conclusion"] = "خاتمة",
                ["AuthorName"] = "د. كريم",
                ["AuthorEmail"] = $"karim.{articleId}@example.com",
                ["PublishedAt"] = DateTime.UtcNow
            });

            var migrator = new LegacyEncryptionMigrator(rawDb, encryption, blindIndex);

            // Execute first migration pass
            MigrationReport report1 = await migrator.RunAsync(CreateExecuteOptions(checkpointFile));
            Assert.False(report1.HasBlockers, report1.BlockerReason);
            Assert.True(report1.ExecutedWrites);
            Assert.True(File.Exists(checkpointFile));

            // Verify raw BSON encryption & native types preserved (Scenarios 1, 2, 5, 6, 7, 8, 9, 10, 11, 15)
            BsonDocument rawAcc = (await accountsCol.Find(Builders<BsonDocument>.Filter.Eq("_id", accountId)).FirstOrDefaultAsync())!;
            AssertEncryptedEnvelope(rawAcc["FirstName"]);
            AssertEncryptedEnvelope(rawAcc["LastName"]);
            AssertEncryptedEnvelope(rawAcc["Email"]);
            AssertEncryptedEnvelope(rawAcc["Gender"]);
            Assert.True(rawAcc["ProfilePictureUrl"].IsBsonNull);
            Assert.Matches(LowercaseHex64Regex, rawAcc["EmailHash"].AsString);
            Assert.Equal(expectedAccountHash, rawAcc["EmailHash"].AsString);
            Assert.True(rawAcc["DateOfBirth"].IsValidDateTime);
            Assert.True(rawAcc["OwnedStoryIds"].IsBsonArray);

            BsonDocument rawChild = rawAcc["Children"].AsBsonArray[0].AsBsonDocument;
            AssertEncryptedEnvelope(rawChild["Name"]);
            Assert.True(rawChild["Gender"].IsBsonNull);
            Assert.True(rawChild["Age"].IsInt32);
            AssertEncryptedEnvelope(rawChild["Interests"]);

            BsonDocument rawPurchase = rawAcc["PurchasedStories"].AsBsonArray[0].AsBsonDocument;
            AssertEncryptedEnvelope(rawPurchase["StoryTitle"]);
            Assert.True(rawPurchase["StoryId"].IsInt32);
            Assert.True(rawPurchase["PricePaid"].IsDecimal128);
            Assert.True(rawPurchase["PurchasedAt"].IsValidDateTime);

            BsonDocument rawAdm = (await adminsCol.Find(Builders<BsonDocument>.Filter.Eq("_id", adminId)).FirstOrDefaultAsync())!;
            AssertEncryptedEnvelope(rawAdm["FullName"]);
            AssertEncryptedEnvelope(rawAdm["Email"]);
            Assert.Matches(LowercaseHex64Regex, rawAdm["EmailHash"].AsString);
            Assert.Equal(expectedAdminHash, rawAdm["EmailHash"].AsString);

            BsonDocument rawStory = (await storiesCol.Find(Builders<BsonDocument>.Filter.Eq("_id", storyId)).FirstOrDefaultAsync())!;
            AssertEncryptedEnvelope(rawStory["PdfUrl"]);
            BsonDocument rawPage = rawStory["Pages"].AsBsonArray[0].AsBsonDocument;
            Assert.True(rawPage["PageNum"].IsInt32);
            AssertEncryptedEnvelope(rawPage["Headline"]);
            AssertEncryptedEnvelope(rawPage["Content"]);
            AssertEncryptedEnvelope(rawPage["IllustrationUrl"]);
            BsonArray rawRatings = rawStory["Ratings"].AsBsonArray;
            AssertEncryptedEnvelope(rawRatings[0]["AccountName"]);
            Assert.True(rawRatings[1]["AccountName"].IsBsonNull);

            BsonDocument rawArticle = (await articlesCol.Find(Builders<BsonDocument>.Filter.Eq("_id", articleId)).FirstOrDefaultAsync())!;
            AssertEncryptedEnvelope(rawArticle["AuthorName"]);
            AssertEncryptedEnvelope(rawArticle["AuthorEmail"]);

            // Idempotency: second run modifies 0 documents (Scenario 13)
            MigrationReport report2 = await migrator.RunAsync(CreateExecuteOptions());
            Assert.False(report2.HasBlockers);
            Assert.True(report2.ExecutedWrites);
            Assert.All(report2.Collections, c => Assert.Equal(0, c.DocumentsModified));

            // Decryption via SuperKayyemDbContext & Arabic UTF-8 round-trip (Scenarios 6, 14, 17, 18)
            await using var ctx = CreateDbContext(atlasUri, encryption, blindIndex);
            Account? loadedAccount = await ctx.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.EmailHash == expectedAccountHash);
            Assert.NotNull(loadedAccount);
            Assert.Equal("عبدالله", loadedAccount!.FirstName);
            Assert.Equal("السالم", loadedAccount.LastName);
            Assert.Equal(rawAccountEmail, loadedAccount.Email);
            Assert.Null(loadedAccount.ProfilePictureUrl);
            Assert.Equal("سلمى", loadedAccount.Children[0].Name);
            Assert.Null(loadedAccount.Children[0].Gender);
            Assert.Equal(new[] { "القراءة", "الرسم" }, loadedAccount.Children[0].Interests);
            Assert.Equal("الأمانة", loadedAccount.PurchasedStories![0].StoryTitle);

            // Migrate legacy plaintext password via LegacyPasswordMigrator, then verify AccountsController.Login via EmailHash (Scenario 18)
            var accountHasher = new PasswordHasher<Account>();
            var adminHasher = new PasswordHasher<AdminUser>();
            var pwdMigrator = new LegacyPasswordMigrator(accountHasher, adminHasher);
            await pwdMigrator.RunAsync(ctx, new PasswordMigrationOptions { Execute = true });

            var jwtOptions = Options.Create(new JwtOptions
            {
                SigningKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
                Issuer = "SuperKayyem.AtlasTests",
                Audience = "SuperKayyem.Client.AtlasTests",
                ExpirationMinutes = 30
            });
            using var tokenService = new CustomerJwtTokenService(jwtOptions);
            var cloudinary = new Cloudinary(new CloudinaryDotNet.Account("test", "test", "test"));
            var accountsController = new AccountsController(ctx, Mock.Of<ILogger<AccountsController>>(), cloudinary, blindIndex, accountHasher, tokenService);
            IActionResult loginRes = await accountsController.Login(new LoginDto
            {
                Email = rawAccountEmail.Trim().ToLowerInvariant(),
                Password = "LegacyPass123!"
            });
            var okLogin = Assert.IsType<OkObjectResult>(loginRes);
            var loggedIn = Assert.IsType<AccountResponseDto>(okLogin.Value);
            Assert.Equal(accountId, loggedIn.Id);
            Assert.Equal("عبدالله", loggedIn.FirstName);
            Assert.False(string.IsNullOrWhiteSpace(loggedIn.Token));
        }
        finally
        {
            await accountsCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", accountId));
            await adminsCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", adminId));
            await storiesCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", storyId));
            await articlesCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", articleId));
            if (File.Exists(checkpointFile))
            {
                File.Delete(checkpointFile);
            }
        }
    }

    [Fact]
    public async Task NullableFields_RemainBsonNull_And_AlreadyEncryptedValues_ArePreservedByteForByte()
    {
        var (_, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var accountsCol = rawDb.GetCollection<BsonDocument>("Accounts");
        var storiesCol = rawDb.GetCollection<BsonDocument>("Stories");

        int accountId = NextId();
        int storyId = NextId();
        int childId = NextId();

        string preEncryptedEmail = encryption.Encrypt($"pre.{accountId}@example.com", "Accounts:Account:Email");
        string preEncryptedFirstName = encryption.Encrypt("PreEncrypted", "Accounts:Account:FirstName");
        string emailHash = blindIndex.ComputeIndex($"pre.{accountId}@example.com");

        try
        {
            await accountsCol.InsertOneAsync(new BsonDocument
            {
                ["_id"] = accountId,
                ["FirstName"] = preEncryptedFirstName,
                ["LastName"] = "PlainLast",
                ["Email"] = preEncryptedEmail,
                ["EmailHash"] = emailHash,
                ["Password"] = "hash",
                ["DateOfBirth"] = DateTime.UtcNow,
                ["Gender"] = "Male",
                ["ProfilePictureUrl"] = BsonNull.Value,
                ["Children"] = new BsonArray
                {
                    new BsonDocument
                    {
                        ["Id"] = childId,
                        ["Name"] = "Kid",
                        ["Age"] = 5,
                        ["Gender"] = BsonNull.Value,
                        ["Interests"] = BsonNull.Value
                    }
                }
            });

            await storiesCol.InsertOneAsync(new BsonDocument
            {
                ["_id"] = storyId,
                ["Title"] = "Nulls",
                ["Slug"] = $"nulls-{storyId}",
                ["PdfUrl"] = BsonNull.Value,
                ["Pages"] = new BsonArray
                {
                    new BsonDocument
                    {
                        ["PageNum"] = 1,
                        ["Headline"] = BsonNull.Value,
                        ["Content"] = "Page content",
                        ["IllustrationUrl"] = BsonNull.Value
                    }
                },
                ["Ratings"] = new BsonArray
                {
                    new BsonDocument
                    {
                        ["AccountId"] = 1,
                        ["AccountName"] = BsonNull.Value,
                        ["Score"] = 5
                    }
                }
            });

            var migrator = new LegacyEncryptionMigrator(rawDb, encryption, blindIndex);
            MigrationReport report = await migrator.RunAsync(CreateExecuteOptions());
            Assert.False(report.HasBlockers, report.BlockerReason);
            Assert.True(report.ExecutedWrites);

            BsonDocument rawAcc = (await accountsCol.Find(Builders<BsonDocument>.Filter.Eq("_id", accountId)).FirstOrDefaultAsync())!;
            Assert.Equal(preEncryptedEmail, rawAcc["Email"].AsString);
            Assert.Equal(preEncryptedFirstName, rawAcc["FirstName"].AsString);
            AssertEncryptedEnvelope(rawAcc["LastName"]);
            Assert.True(rawAcc["ProfilePictureUrl"].IsBsonNull);

            BsonDocument rawChild = rawAcc["Children"].AsBsonArray[0].AsBsonDocument;
            Assert.True(rawChild["Gender"].IsBsonNull);
            Assert.True(rawChild["Interests"].IsBsonNull);

            BsonDocument rawStory = (await storiesCol.Find(Builders<BsonDocument>.Filter.Eq("_id", storyId)).FirstOrDefaultAsync())!;
            Assert.True(rawStory["PdfUrl"].IsBsonNull);
            BsonDocument rawPage = rawStory["Pages"].AsBsonArray[0].AsBsonDocument;
            Assert.True(rawPage["Headline"].IsBsonNull);
            Assert.True(rawPage["IllustrationUrl"].IsBsonNull);
            Assert.True(rawStory["Ratings"].AsBsonArray[0]["AccountName"].IsBsonNull);
        }
        finally
        {
            await accountsCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", accountId));
            await storiesCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", storyId));
        }
    }

    [Fact]
    public async Task MalformedEncryptedValue_QuarantinesAndBlocksExecution()
    {
        var (_, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var articlesCol = rawDb.GetCollection<BsonDocument>("articles");
        int articleId = NextId();

        try
        {
            await articlesCol.InsertOneAsync(new BsonDocument
            {
                ["_id"] = articleId,
                ["Title"] = "Malformed",
                ["AuthorName"] = "Plain Author",
                ["AuthorEmail"] = "v1:k1:bad_base64:bad:bad"
            });

            var migrator = new LegacyEncryptionMigrator(rawDb, encryption, blindIndex);
            MigrationReport report = await migrator.RunAsync(CreateExecuteOptions());

            Assert.True(report.HasBlockers);
            Assert.False(report.ExecutedWrites);
            Assert.True(report.TotalMalformedFields > 0);

            var articleStats = report.Collections.Single(c => c.CollectionName == "articles");
            Assert.Contains(articleStats.QuarantinedItems, q => q.DocId == articleId.ToString() && q.Field == "AuthorEmail");

            // Confirm AuthorName was NOT modified because execution was blocked
            BsonDocument rawArticle = (await articlesCol.Find(Builders<BsonDocument>.Filter.Eq("_id", articleId)).FirstOrDefaultAsync())!;
            Assert.Equal("Plain Author", rawArticle["AuthorName"].AsString);
        }
        finally
        {
            await articlesCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", articleId));
        }
    }

    [Fact]
    public async Task DuplicateNormalizedEmails_AreDetectedAndBlockExecution()
    {
        var (_, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var accountsCol = rawDb.GetCollection<BsonDocument>("Accounts");
        int id1 = NextId();
        int id2 = NextId();
        string tag = Guid.NewGuid().ToString("N")[..8];

        try
        {
            await accountsCol.InsertOneAsync(new BsonDocument
            {
                ["_id"] = id1,
                ["FirstName"] = "One",
                ["LastName"] = "User",
                ["Email"] = $"Dup.{tag}@Example.COM",
                ["Password"] = "h1",
                ["Gender"] = "Male"
            });

            await accountsCol.InsertOneAsync(new BsonDocument
            {
                ["_id"] = id2,
                ["FirstName"] = "Two",
                ["LastName"] = "User",
                ["Email"] = $"  dup.{tag}@example.com ",
                ["Password"] = "h2",
                ["Gender"] = "Female"
            });

            var migrator = new LegacyEncryptionMigrator(rawDb, encryption, blindIndex);
            MigrationReport report = await migrator.RunAsync(CreateExecuteOptions());

            Assert.True(report.HasBlockers);
            Assert.False(report.ExecutedWrites);
            Assert.True(report.TotalDuplicateEmails > 0);
        }
        finally
        {
            await accountsCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id1));
            await accountsCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id2));
        }
    }

    [Fact]
    public async Task ConcurrencyConflict_ExternalModificationBetweenReadAndWrite_DoesNotOverwrite()
    {
        var (_, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var articlesCol = rawDb.GetCollection<BsonDocument>("articles");
        int articleId = NextId();

        try
        {
            await articlesCol.InsertOneAsync(new BsonDocument
            {
                ["_id"] = articleId,
                ["Title"] = "Concurrency",
                ["AuthorName"] = "Original Author",
                ["AuthorEmail"] = $"conc.{articleId}@example.com"
            });

            IMongoDatabase conflictDb = DispatchProxy.Create<IMongoDatabase, ExternalConflictDatabaseProxy>();
            ((ExternalConflictDatabaseProxy)(object)conflictDb).Init(rawDb, "articles", articleId, "AuthorName", "External Live Update");

            var migrator = new LegacyEncryptionMigrator(conflictDb, encryption, blindIndex);
            MigrationReport report = await migrator.RunAsync(CreateExecuteOptions());

            var articleStats = report.Collections.Single(c => c.CollectionName == "articles");
            Assert.Equal(1, articleStats.ConcurrencyConflicts);
            Assert.Equal(0, articleStats.DocumentsModified);

            BsonDocument rawDoc = (await articlesCol.Find(Builders<BsonDocument>.Filter.Eq("_id", articleId)).FirstOrDefaultAsync())!;
            Assert.Equal("External Live Update", rawDoc["AuthorName"].AsString);
        }
        finally
        {
            await articlesCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", articleId));
        }
    }

    public class ExternalConflictDatabaseProxy : DispatchProxy
    {
        private IMongoDatabase _inner = null!;
        private string _targetCollection = string.Empty;
        private int _targetId;
        private string _conflictField = string.Empty;
        private string _conflictValue = string.Empty;

        public void Init(IMongoDatabase inner, string targetCollection, int targetId, string conflictField, string conflictValue)
        {
            _inner = inner;
            _targetCollection = targetCollection;
            _targetId = targetId;
            _conflictField = conflictField;
            _conflictValue = conflictValue;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            object? result = targetMethod!.Invoke(_inner, args);
            if (targetMethod.Name == nameof(IMongoDatabase.GetCollection) &&
                args is { Length: >= 1 } &&
                args[0] is string colName &&
                colName == _targetCollection &&
                result is IMongoCollection<BsonDocument> innerCol)
            {
                var proxyCol = DispatchProxy.Create<IMongoCollection<BsonDocument>, ExternalConflictCollectionProxy>();
                ((ExternalConflictCollectionProxy)(object)proxyCol).Init(innerCol, _targetId, _conflictField, _conflictValue);
                return proxyCol;
            }

            return result;
        }
    }

    public class ExternalConflictCollectionProxy : DispatchProxy
    {
        private IMongoCollection<BsonDocument> _inner = null!;
        private int _targetId;
        private string _conflictField = string.Empty;
        private string _conflictValue = string.Empty;
        private bool _injected;

        public void Init(IMongoCollection<BsonDocument> inner, int targetId, string conflictField, string conflictValue)
        {
            _inner = inner;
            _targetId = targetId;
            _conflictField = conflictField;
            _conflictValue = conflictValue;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (!_injected && targetMethod!.Name == nameof(IMongoCollection<BsonDocument>.UpdateOneAsync))
            {
                _injected = true;
                _inner.UpdateOne(
                    Builders<BsonDocument>.Filter.Eq("_id", _targetId),
                    Builders<BsonDocument>.Update.Set(_conflictField, _conflictValue));
            }

            return targetMethod!.Invoke(_inner, args);
        }
    }
}
