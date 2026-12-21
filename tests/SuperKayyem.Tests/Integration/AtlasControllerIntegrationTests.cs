using System.Text.RegularExpressions;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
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
using SuperKayyem.ViewModels;
using Account = SuperKayyem.Models.Account;

namespace SuperKayyem.Tests.Integration;

[Trait("Category", "AtlasControllerIntegration")]
public class AtlasControllerIntegrationTests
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

    private static void AssertEncryptedEnvelope(BsonValue value)
    {
        Assert.True(value.IsString, $"Expected encrypted BSON string but got {value.BsonType}.");
        string str = value.AsString;
        Assert.StartsWith("v1:", str, StringComparison.Ordinal);
        EncryptedPayload parsed = EncryptedPayload.Parse(str);
        Assert.Equal("v1", parsed.Version);
    }

    [Fact]
    public async Task AccountsController_Register_Duplicate_And_Login_EndToEnd_AgainstAtlas()
    {
        var (atlasUri, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var rawCollection = rawDb.GetCollection<BsonDocument>("Accounts");
        var cloudinary = new Cloudinary(new CloudinaryDotNet.Account("test-cloud", "test-key", "test-secret"));
        var logger = Mock.Of<ILogger<AccountsController>>();

        string uniqueTag = Guid.NewGuid().ToString("N")[..8];
        string email = $"Atlas.Ctrl.{uniqueTag}@Example.COM";
        string normalizedEmail = email.Trim().ToLowerInvariant();
        string expectedHash = blindIndex.ComputeIndex(normalizedEmail);
        int? createdId = null;

        try
        {
            var jwtOptions = Options.Create(new JwtOptions
            {
                SigningKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
                Issuer = "SuperKayyem.AtlasTests",
                Audience = "SuperKayyem.Client.AtlasTests",
                ExpirationMinutes = 30
            });
            using var tokenService = new CustomerJwtTokenService(jwtOptions);
            var passwordHasher = new PasswordHasher<Account>();

            await using var ctx = CreateDbContext(atlasUri, encryption, blindIndex);
            var controller = new AccountsController(ctx, logger, cloudinary, blindIndex, passwordHasher, tokenService);

            // 1. Register creates encrypted Account with EmailHash
            IActionResult registerResult = await controller.Register(
                firstName: "سارة",
                lastName: "محمود",
                email: email,
                password: "TestPassword123!",
                dateOfBirth: new DateTime(1996, 4, 10, 0, 0, 0, DateTimeKind.Utc),
                gender: "أنثى",
                childrenJson: null,
                avatarUrl: null,
                avatarFile: null);

            var okRegister = Assert.IsType<OkObjectResult>(registerResult);
            AccountResponseDto? registeredAccount =
                okRegister.Value?.GetType().GetProperty("account")?.GetValue(okRegister.Value) as AccountResponseDto;
            Assert.NotNull(registeredAccount);
            string? registerToken = okRegister.Value?.GetType().GetProperty("token")?.GetValue(okRegister.Value) as string;
            Assert.False(string.IsNullOrWhiteSpace(registerToken));
            createdId = registeredAccount!.Id;

            // Verify raw BSON encryption + EmailHash in Atlas
            BsonDocument? rawDoc = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", createdId.Value)).FirstOrDefaultAsync();
            Assert.NotNull(rawDoc);
            AssertEncryptedEnvelope(rawDoc!["FirstName"]);
            AssertEncryptedEnvelope(rawDoc["LastName"]);
            AssertEncryptedEnvelope(rawDoc["Email"]);
            Assert.Matches(LowercaseHex64Regex, rawDoc["EmailHash"].AsString);
            Assert.Equal(expectedHash, rawDoc["EmailHash"].AsString);

            // 2. Duplicate Register with different case/whitespace is rejected (BadRequestObjectResult)
            IActionResult duplicateResult = await controller.Register(
                firstName: "سارة",
                lastName: "محمود",
                email: $"  {email.ToLowerInvariant()}  ",
                password: "TestPassword123!",
                dateOfBirth: null,
                gender: "أنثى",
                childrenJson: null,
                avatarUrl: null,
                avatarFile: null);

            Assert.IsType<BadRequestObjectResult>(duplicateResult);

            // 3. Login via EmailHash lookup in a fresh DbContext returns decrypted AccountResponseDto + JWT
            await using var loginCtx = CreateDbContext(atlasUri, encryption, blindIndex);
            var loginController = new AccountsController(loginCtx, logger, cloudinary, blindIndex, passwordHasher, tokenService);

            IActionResult loginResult = await loginController.Login(new LoginDto
            {
                Email = $"  {email.ToUpperInvariant()} ",
                Password = "TestPassword123!"
            });

            var okLogin = Assert.IsType<OkObjectResult>(loginResult);
            var loggedInAccount = Assert.IsType<AccountResponseDto>(okLogin.Value);
            Assert.Equal(createdId.Value, loggedInAccount.Id);
            Assert.Equal("سارة", loggedInAccount.FirstName);
            Assert.Equal("محمود", loggedInAccount.LastName);
            Assert.Equal(normalizedEmail, loggedInAccount.Email);
            Assert.False(string.IsNullOrWhiteSpace(loggedInAccount.Token));
        }
        finally
        {
            if (createdId.HasValue)
            {
                await rawCollection.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", createdId.Value));
            }
        }
    }

    [Fact]
    public async Task AdminAuthController_JoinTeam_And_DuplicateEmail_AgainstAtlas()
    {
        var (atlasUri, rawDb, encryption, blindIndex) = CreateAtlasDependencies();
        var rawCollection = rawDb.GetCollection<BsonDocument>("admin_users");

        string uniqueTag = Guid.NewGuid().ToString("N")[..8];
        string email = $"Admin.Join.{uniqueTag}@Example.COM";
        string normalizedEmail = email.Trim().ToLowerInvariant();
        string expectedHash = blindIndex.ComputeIndex(normalizedEmail);

        bool wasEmptyBeforeTest = await rawCollection.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty) == 0;
        var createdIds = new List<int>();

        try
        {
            await using var ctx = CreateDbContext(atlasUri, encryption, blindIndex);
            var controller = new AdminAuthController(ctx, blindIndex)
            {
                TempData = new TempDataDictionary(new DefaultHttpContext(), Mock.Of<ITempDataProvider>())
            };

            // 1. JoinTeam creates encrypted AdminUser with EmailHash
            IActionResult joinResult = await controller.JoinTeam(new JoinTeamViewModel
            {
                FullName = "أحمد الإداري",
                Email = email,
                Password = "AdminPassword123!",
                ConfirmPassword = "AdminPassword123!"
            });

            var redirect = Assert.IsType<RedirectToActionResult>(joinResult);
            Assert.Equal(nameof(AdminAuthController.Login), redirect.ActionName);

            if (wasEmptyBeforeTest)
            {
                // EnsureSuperAdminSeededAsync seeded Id=1 when collection started empty
                createdIds.Add(1);
            }

            AdminUser? createdAdmin = await ctx.AdminUsers.AsNoTracking().FirstOrDefaultAsync(u => u.EmailHash == expectedHash);
            Assert.NotNull(createdAdmin);
            createdIds.Add(createdAdmin!.Id);

            // Verify raw BSON encryption + EmailHash in Atlas
            BsonDocument? rawDoc = await rawCollection.Find(Builders<BsonDocument>.Filter.Eq("_id", createdAdmin.Id)).FirstOrDefaultAsync();
            Assert.NotNull(rawDoc);
            AssertEncryptedEnvelope(rawDoc!["FullName"]);
            AssertEncryptedEnvelope(rawDoc["Email"]);
            Assert.Matches(LowercaseHex64Regex, rawDoc["EmailHash"].AsString);
            Assert.Equal(expectedHash, rawDoc["EmailHash"].AsString);

            // 2. Duplicate JoinTeam with different case/whitespace returns ViewResult with warning
            await using var dupCtx = CreateDbContext(atlasUri, encryption, blindIndex);
            var dupController = new AdminAuthController(dupCtx, blindIndex)
            {
                TempData = new TempDataDictionary(new DefaultHttpContext(), Mock.Of<ITempDataProvider>())
            };

            IActionResult duplicateResult = await dupController.JoinTeam(new JoinTeamViewModel
            {
                FullName = "أحمد الإداري",
                Email = $"  {email.ToLowerInvariant()}  ",
                Password = "AdminPassword123!",
                ConfirmPassword = "AdminPassword123!"
            });

            var viewResult = Assert.IsType<ViewResult>(duplicateResult);
            Assert.True(viewResult.ViewData.ContainsKey("WarningMessage"));
        }
        finally
        {
            foreach (int id in createdIds.Distinct())
            {
                await rawCollection.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id));
            }
        }
    }
}
