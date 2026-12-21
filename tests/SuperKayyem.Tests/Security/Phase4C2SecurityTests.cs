using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using SuperKayyem.Controllers;
using SuperKayyem.Models;
using SuperKayyem.Security.Files;
using SuperKayyem.Security.Mongo;
using SuperKayyem.Security.RateLimiting;
using Xunit;

namespace SuperKayyem.Tests.Security;

public class Phase4C2SecurityTests
{
    private const string IntegrationDbName = "SuperKayyem_IntegrationTests";
    private const string UserSecretsId = "5d6946f6-f7a5-4fb5-87ac-911aeac1d0d4";

    private static IFormFile CreateFormFile(string fileName, string contentType, byte[] bytes)
    {
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, bytes.Length, "file", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    // ---------- F-06: Rate Limiting Attributes ----------
    [Fact]
    public void F06_AuthEndpoints_HaveExpectedRateLimitingAttributes()
    {
        var accLogin = typeof(AccountsController).GetMethod(nameof(AccountsController.Login))!
            .GetCustomAttribute<EnableRateLimitingAttribute>();
        Assert.NotNull(accLogin);
        Assert.Equal(AuthRateLimitOptions.LoginPolicyName, accLogin!.PolicyName);

        var accRegister = typeof(AccountsController).GetMethod(nameof(AccountsController.Register))!
            .GetCustomAttribute<EnableRateLimitingAttribute>();
        Assert.NotNull(accRegister);
        Assert.Equal(AuthRateLimitOptions.RegisterPolicyName, accRegister!.PolicyName);

        var adminLoginPost = typeof(AdminAuthController)
            .GetMethods()
            .Single(m => m.Name == nameof(AdminAuthController.Login) && m.GetCustomAttribute<HttpPostAttribute>() != null)
            .GetCustomAttribute<EnableRateLimitingAttribute>();
        Assert.NotNull(adminLoginPost);
        Assert.Equal(AuthRateLimitOptions.LoginPolicyName, adminLoginPost!.PolicyName);

        var adminJoinPost = typeof(AdminAuthController)
            .GetMethods()
            .Single(m => m.Name == nameof(AdminAuthController.JoinTeam) && m.GetCustomAttribute<HttpPostAttribute>() != null)
            .GetCustomAttribute<EnableRateLimitingAttribute>();
        Assert.NotNull(adminJoinPost);
        Assert.Equal(AuthRateLimitOptions.RegisterPolicyName, adminJoinPost!.PolicyName);

        var adminPwd = typeof(AdminAuthController).GetMethod(nameof(AdminAuthController.UpdateAdminPassword))!
            .GetCustomAttribute<EnableRateLimitingAttribute>();
        Assert.NotNull(adminPwd);
        Assert.Equal(AuthRateLimitOptions.PasswordChangePolicyName, adminPwd!.PolicyName);
    }

    // ---------- F-08: FileUploadValidator ----------
    [Fact]
    public void F08_ValidateImage_AcceptsValidJpegPngWebp_WithServerGeneratedSafeName()
    {
        var validator = new FileUploadValidator();

        var jpeg = CreateFormFile("photo.jpg", "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10]);
        var jpegRes = validator.ValidateImage(jpeg);
        Assert.True(jpegRes.IsValid);
        Assert.EndsWith(".jpg", jpegRes.SafeFileName);
        Assert.DoesNotContain("photo", jpegRes.SafeFileName);

        var png = CreateFormFile("pic.png", "image/png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00]);
        Assert.True(validator.ValidateImage(png).IsValid);

        var webp = CreateFormFile("img.webp", "image/webp", [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50]);
        Assert.True(validator.ValidateImage(webp).IsValid);
    }

    [Fact]
    public void F08_ValidateImage_RejectsInvalidExtensionMimeMagicBytesOversizedEmptyAndTraversal()
    {
        var validator = new FileUploadValidator(Options.Create(new FileUploadValidationOptions { MaxImageBytes = 10 }));

        // Invalid extension
        Assert.False(validator.ValidateImage(CreateFormFile("shell.exe", "image/png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])).IsValid);
        // MIME mismatch
        Assert.False(validator.ValidateImage(CreateFormFile("a.png", "application/octet-stream", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])).IsValid);
        // Magic-byte mismatch
        Assert.False(validator.ValidateImage(CreateFormFile("fake.png", "image/png", Encoding.UTF8.GetBytes("not a png"))).IsValid);
        // Oversized
        Assert.False(validator.ValidateImage(CreateFormFile("big.jpg", "image/jpeg", new byte[12])).IsValid);
        // Empty
        Assert.False(validator.ValidateImage(CreateFormFile("empty.jpg", "image/jpeg", [])).IsValid);
        // Path traversal
        Assert.False(validator.ValidateImage(CreateFormFile("../../evil.jpg", "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0])).IsValid);
    }

    [Fact]
    public void F08_ValidatePdf_AcceptsValidPdf_AndRejectsSpoofedOversizedAndTraversal()
    {
        var validator = new FileUploadValidator(Options.Create(new FileUploadValidationOptions { MaxPdfBytes = 20 }));

        var validPdf = CreateFormFile("story.pdf", "application/pdf", Encoding.ASCII.GetBytes("%PDF-1.7\nhello"));
        var validRes = validator.ValidatePdf(validPdf);
        Assert.True(validRes.IsValid);
        Assert.EndsWith(".pdf", validRes.SafeFileName);
        Assert.DoesNotContain("story", validRes.SafeFileName);

        // Spoofed magic bytes
        Assert.False(validator.ValidatePdf(CreateFormFile("fake.pdf", "application/pdf", Encoding.ASCII.GetBytes("<html>x</html>"))).IsValid);
        // MIME mismatch
        Assert.False(validator.ValidatePdf(CreateFormFile("story.pdf", "text/html", Encoding.ASCII.GetBytes("%PDF-1.4"))).IsValid);
        // Oversized
        Assert.False(validator.ValidatePdf(CreateFormFile("huge.pdf", "application/pdf", Encoding.ASCII.GetBytes("%PDF-1.7" + new string('A', 30)))).IsValid);
        // Path traversal
        Assert.False(validator.ValidatePdf(CreateFormFile("../story.pdf", "application/pdf", Encoding.ASCII.GetBytes("%PDF-1.7"))).IsValid);
    }

    // ---------- F-09: Mass Assignment [Bind] Allowlist ----------
    [Fact]
    public void F09_AccountController_CreateAndUpdate_UseExplicitBindAllowlistExcludingSensitiveFields()
    {
        var createParam = typeof(AccountController).GetMethods()
            .Single(m => m.Name == nameof(AccountController.Create) && m.GetCustomAttribute<HttpPostAttribute>() != null)
            .GetParameters().Single(p => p.Name == "model");
        var createBind = createParam.GetCustomAttribute<BindAttribute>();
        Assert.NotNull(createBind);
        Assert.DoesNotContain("EmailHash", createBind!.Include);
        Assert.DoesNotContain("OwnedStoryIds", createBind.Include);
        Assert.DoesNotContain("PurchasedStories", createBind.Include);
        Assert.DoesNotContain("IsDeleted", createBind.Include);

        var updateParam = typeof(AccountController).GetMethods()
            .Single(m => m.Name == nameof(AccountController.Update) && m.GetCustomAttribute<HttpPostAttribute>() != null)
            .GetParameters().Single(p => p.Name == "model");
        var updateBind = updateParam.GetCustomAttribute<BindAttribute>();
        Assert.NotNull(updateBind);
        Assert.DoesNotContain("EmailHash", updateBind!.Include);
        Assert.DoesNotContain("OwnedStoryIds", updateBind.Include);
        Assert.DoesNotContain("PurchasedStories", updateBind.Include);
        Assert.DoesNotContain("IsDeleted", updateBind.Include);
    }

    [Fact]
    public void F09_StoriesController_UsesStoryInputDtoForApi_AndBindAllowlistForMvc()
    {
        var addParam = typeof(StoriesController).GetMethod(nameof(StoriesController.Add))!
            .GetParameters().Single(p => p.Name == "input");
        Assert.Equal(typeof(StoryInputDto), addParam.ParameterType);

        var apiEditParam = typeof(StoriesController).GetMethod(nameof(StoriesController.ApiEdit))!
            .GetParameters().Single(p => p.Name == "story");
        Assert.Equal(typeof(StoryInputDto), apiEditParam.ParameterType);

        var createParam = typeof(StoriesController).GetMethods()
            .Single(m => m.Name == nameof(StoriesController.Create) && m.GetCustomAttribute<HttpPostAttribute>() != null)
            .GetParameters().Single(p => p.Name == "story");
        var createBind = createParam.GetCustomAttribute<BindAttribute>();
        Assert.NotNull(createBind);
        Assert.DoesNotContain("IsDeleted", createBind!.Include);
        Assert.DoesNotContain("Ratings", createBind.Include);
        Assert.DoesNotContain("PdfUrl", createBind.Include);

        var editParam = typeof(StoriesController).GetMethods()
            .Single(m => m.Name == nameof(StoriesController.Edit) && m.GetCustomAttribute<HttpPostAttribute>() != null)
            .GetParameters().Single(p => p.Name == "story");
        var editBind = editParam.GetCustomAttribute<BindAttribute>();
        Assert.NotNull(editBind);
        Assert.DoesNotContain("IsDeleted", editBind!.Include);
        Assert.DoesNotContain("Ratings", editBind.Include);
        Assert.DoesNotContain("PdfUrl", editBind.Include);
    }

    [Fact]
    public async Task F08_StoriesController_Create_RejectsInvalidPageImage_BeforeCloudinaryUpload()
    {
        var options = new DbContextOptionsBuilder<SuperKayyemDbContext>()
            .UseInMemoryDatabase(nameof(F08_StoriesController_Create_RejectsInvalidPageImage_BeforeCloudinaryUpload))
            .Options;
        using var ctx = new SuperKayyemDbContext(options);
        var cloudinary = new CloudinaryDotNet.Cloudinary(new CloudinaryDotNet.Account("test", "test", "test"));
        var controller = new StoriesController(ctx, NullLogger<StoriesController>.Instance, cloudinary)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext(),
                RouteData = new Microsoft.AspNetCore.Routing.RouteData()
            },
            TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(
                new DefaultHttpContext(),
                Moq.Mock.Of<Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider>())
        };

        var badFile = CreateFormFile("evil.exe", "image/png", Encoding.UTF8.GetBytes("MZ-not-an-image"));
        var story = new Story
        {
            Title = "قصة اختبار",
            Category = "الصدق",
            Price = 10m,
            Pages = [new StoryPageItem { PageNum = 1, Content = "محتوى قصير" }]
        };

        var result = await controller.Create(story, "editor", null, null, [badFile]);
        Assert.IsType<ViewResult>(result);
        Assert.False(controller.ModelState.IsValid);
        Assert.Empty(ctx.Stories);
    }

    // ---------- F-12: /Admin/Error Endpoint ----------
    [Fact]
    public void F12_AdminController_Error_IsAllowAnonymous_ReturnsGenericErrorViewModel()
    {
        var errorMethod = typeof(AdminController).GetMethod(nameof(AdminController.Error));
        Assert.NotNull(errorMethod);
        Assert.NotNull(errorMethod!.GetCustomAttribute<AllowAnonymousAttribute>());

        var options = new DbContextOptionsBuilder<SuperKayyemDbContext>()
            .UseInMemoryDatabase(nameof(F12_AdminController_Error_IsAllowAnonymous_ReturnsGenericErrorViewModel))
            .Options;
        using var ctx = new SuperKayyemDbContext(options);
        var controller = new AdminController(ctx, NullLogger<AdminController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { TraceIdentifier = "trace-123" }
            }
        };

        var result = Assert.IsType<ViewResult>(controller.Error());
        var model = Assert.IsType<ErrorViewModel>(result.Model);
        Assert.Equal("trace-123", model.RequestId);
    }

    // ---------- F-07: Atlas Integration Unique Partial EmailHash Index Verification ----------
    [Fact]
    [Trait("Category", "AtlasIntegration")]
    public async Task F07_MongoIndexProvisioner_EnforcesUniquePartialEmailHash_OnIntegrationDatabase()
    {
        var config = new ConfigurationBuilder()
            .AddUserSecrets(UserSecretsId)
            .AddEnvironmentVariables()
            .Build();
        var atlasUri = config["MongoDBSettings:AtlasURI"];
        Assert.False(string.IsNullOrWhiteSpace(atlasUri));

        var client = new MongoClient(atlasUri);
        var db = client.GetDatabase(IntegrationDbName);

        await MongoIndexProvisioner.EnsureEmailHashIndexesAsync(db);

        var accountsCol = db.GetCollection<BsonDocument>("Accounts");
        var id1 = Random.Shared.Next(100_000_000, int.MaxValue);
        var id2 = id1 - 1;
        string dupHash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

        try
        {
            await accountsCol.InsertOneAsync(new BsonDocument { { "_id", id1 }, { "EmailHash", dupHash } });

            await Assert.ThrowsAsync<MongoWriteException>(() =>
                accountsCol.InsertOneAsync(new BsonDocument { { "_id", id2 }, { "EmailHash", dupHash } }));
        }
        finally
        {
            await accountsCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id1));
            await accountsCol.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", id2));
        }

        var indexes = await (await accountsCol.Indexes.ListAsync()).ToListAsync();
        Assert.Contains(indexes, idx => idx.GetValue("name", "").AsString == MongoIndexProvisioner.AccountsEmailHashIndexName);
    }
}
