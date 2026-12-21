using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SuperKayyem.Controllers;
using SuperKayyem.Models;
using SuperKayyem.Security;
using Xunit;

namespace SuperKayyem.Tests.Security;

public class Phase4C4SecurityTests
{
    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private static SuperKayyemDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SuperKayyemDbContext>().UseInMemoryDatabase(name).Options);

    // ---------- F-18: Fail-Closed Article Ownership (No AuthorName Fallback) ----------
    [Fact]
    public async Task F18_AdminArticles_Edit_DeniesRegularAdmin_WhenAuthorEmailEmpty_EvenIfAuthorNameMatches()
    {
        using var ctx = CreateDb(nameof(F18_AdminArticles_Edit_DeniesRegularAdmin_WhenAuthorEmailEmpty_EvenIfAuthorNameMatches));
        ctx.Articles.Add(new Article
        {
            Id = 500,
            Title = "مقال قديم",
            AuthorName = "Same Display Name",
            AuthorEmail = string.Empty,
            Introduction = "intro",
            BodyContent = "body",
            Conclusion = "end"
        });
        await ctx.SaveChangesAsync();

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "Same Display Name"),
            new Claim(ClaimTypes.Email, "admin@example.com"),
            new Claim(ClaimTypes.Role, "Admin")
        ], "AdminCookie"));

        var httpContext = new DefaultHttpContext { User = principal };
        var controller = new AdminArticlesController(ctx, NullLogger<AdminArticlesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext
            },
            TempData = new TempDataDictionary(httpContext, new StubTempDataProvider())
        };

        var result = await controller.Edit(500);
        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AdminArticlesController.Index), redirect.ActionName);
        Assert.True(controller.TempData.ContainsKey("ErrorMessage"));
    }

    [Fact]
    public async Task F18_AdminArticles_Edit_AllowsMatchingAuthorEmail_AndSuperAdmin()
    {
        using var ctx = CreateDb(nameof(F18_AdminArticles_Edit_AllowsMatchingAuthorEmail_AndSuperAdmin));
        ctx.Articles.Add(new Article
        {
            Id = 501,
            Title = "مقال الكاتب",
            AuthorName = "Writer",
            AuthorEmail = "writer@example.com",
            Introduction = "intro",
            BodyContent = "body",
            Conclusion = "end"
        });
        await ctx.SaveChangesAsync();

        var authorPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "Different Name"),
            new Claim(ClaimTypes.Email, "WRITER@example.com"),
            new Claim(ClaimTypes.Role, "Admin")
        ], "AdminCookie"));

        var authorController = new AdminArticlesController(ctx, NullLogger<AdminArticlesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = authorPrincipal }
            }
        };

        Assert.IsType<ViewResult>(await authorController.Edit(501));

        var superPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "Leader"),
            new Claim(ClaimTypes.Email, "leader@example.com"),
            new Claim(ClaimTypes.Role, "SuperAdmin")
        ], "AdminCookie"));

        var superController = new AdminArticlesController(ctx, NullLogger<AdminArticlesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = superPrincipal }
            }
        };

        Assert.IsType<ViewResult>(await superController.Edit(501));
    }

    // ---------- F-19: BlindIndexKey Rotation Support ----------
    [Fact]
    public void F19_BlindIndex_SupportsPreviousKey_DuringRotation_AndEnforcesSeparation()
    {
        string aesKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        string oldBlindKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        string newBlindKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        var oldProvider = new ConfigurationKeyProvider(Options.Create(new EncryptionKeyOptions
        {
            ActiveKeyId = "v1",
            DataKeys = new() { ["v1"] = aesKey },
            BlindIndexKey = oldBlindKey
        }));
        var oldService = new HmacBlindIndexService(oldProvider);
        string oldHash = oldService.ComputeIndex("User@Example.COM");

        var rotatedProvider = new ConfigurationKeyProvider(Options.Create(new EncryptionKeyOptions
        {
            ActiveKeyId = "v1",
            DataKeys = new() { ["v1"] = aesKey },
            BlindIndexKey = newBlindKey,
            PreviousBlindIndexKey = oldBlindKey
        }));
        var rotatedService = new HmacBlindIndexService(rotatedProvider);

        string newHash = rotatedService.ComputeIndex("user@example.com");
        var lookupHashes = rotatedService.ComputeLookupIndexes("  User@Example.com ");

        Assert.NotEqual(oldHash, newHash);
        Assert.Equal(2, lookupHashes.Count);
        Assert.Equal(newHash, lookupHashes[0]);
        Assert.Equal(oldHash, lookupHashes[1]);

        var validator = new EncryptionKeyOptionsValidator();
        // Reject PreviousBlindIndexKey identical to BlindIndexKey
        Assert.True(validator.Validate(null, new EncryptionKeyOptions
        {
            ActiveKeyId = "v1",
            DataKeys = new() { ["v1"] = aesKey },
            BlindIndexKey = newBlindKey,
            PreviousBlindIndexKey = newBlindKey
        }).Failed);

        // Reject PreviousBlindIndexKey identical to DataKeys['v1']
        Assert.True(validator.Validate(null, new EncryptionKeyOptions
        {
            ActiveKeyId = "v1",
            DataKeys = new() { ["v1"] = aesKey },
            BlindIndexKey = newBlindKey,
            PreviousBlindIndexKey = aesKey
        }).Failed);

        oldProvider.Dispose();
        rotatedProvider.Dispose();
    }
}
