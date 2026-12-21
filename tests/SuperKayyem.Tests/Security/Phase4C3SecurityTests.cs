using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Security.Claims;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SuperKayyem.Controllers;
using SuperKayyem.Models;
using SuperKayyem.Security.Mongo;
using Xunit;

namespace SuperKayyem.Tests.Security;

public class Phase4C3SecurityTests
{
    // ---------- F-14: RateStory Requires JWT, Uses Token Claim, Never Modifies OwnedStoryIds ----------
    [Fact]
    public void F14_RateStory_RequiresJwtBearerAuthorize_NotAllowAnonymous()
    {
        var method = typeof(StoriesController).GetMethod(nameof(StoriesController.RateStory))!;
        Assert.Null(method.GetCustomAttribute<AllowAnonymousAttribute>());
        var authorize = method.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(authorize);
        Assert.Equal(JwtBearerDefaults.AuthenticationScheme, authorize!.AuthenticationSchemes);
    }

    [Fact]
    public async Task F14_RateStory_RejectsMissingSubClaim_AndDoesNotGrantOwnership()
    {
        var options = new DbContextOptionsBuilder<SuperKayyemDbContext>()
            .UseInMemoryDatabase(nameof(F14_RateStory_RejectsMissingSubClaim_AndDoesNotGrantOwnership))
            .Options;
        using var ctx = new SuperKayyemDbContext(options);
        ctx.Stories.Add(new Story { Id = 1, Title = "قصة", Price = 50m });
        ctx.Accounts.Add(new Models.Account
        {
            Id = 7,
            FirstName = "Test",
            LastName = "User",
            Email = "t@example.com",
            Password = "hashed-value",
            Gender = "ذكر",
            OwnedStoryIds = []
        });
        await ctx.SaveChangesAsync();

        var cloudinary = new Cloudinary(new CloudinaryDotNet.Account("test", "test", "test"));
        var controller = new StoriesController(ctx, NullLogger<StoriesController>.Instance, cloudinary)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity())
                }
            }
        };

        var unauthResult = await controller.RateStory(1, new RateStoryDto { AccountId = 7, Score = 5 });
        Assert.IsType<ForbidResult>(unauthResult);

        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(JwtRegisteredClaimNames.Sub, "7"),
            new Claim(ClaimTypes.Role, "Customer")
        ], JwtBearerDefaults.AuthenticationScheme));

        var okResult = await controller.RateStory(1, new RateStoryDto { AccountId = 999, Score = 5 });
        Assert.IsType<OkObjectResult>(okResult);

        var story = await ctx.Stories.FirstAsync(s => s.Id == 1);
        Assert.Single(story.Ratings);
        Assert.Equal(7, story.Ratings[0].AccountId);

        var account = await ctx.Accounts.FirstAsync(a => a.Id == 7);
        Assert.Empty(account.OwnedStoryIds!);
    }

    // ---------- F-16: Fail-Closed MongoDB URI / TLS Validation ----------
    [Theory]
    [InlineData(null, true)]
    [InlineData("", false)]
    [InlineData("http://localhost:27017", true)]
    [InlineData("mongodb+srv://user:pass@cluster.example.net/?tls=false", true)]
    [InlineData("mongodb://localhost:27017/db?ssl=false", true)]
    [InlineData("mongodb://prod-host:27017/db", false)]
    public void F16_MongoConnectionValidator_RejectsMissingInvalidOrInsecureUris(string? uri, bool isDev)
    {
        Assert.Throws<InvalidOperationException>(() => MongoConnectionValidator.ValidateOrThrow(uri, isDev));
    }

    [Theory]
    [InlineData("mongodb+srv://user:pass@cluster.example.net/db", false)]
    [InlineData("mongodb://prod-host:27017/db?tls=true", false)]
    [InlineData("mongodb://localhost:27017/db", true)]
    public void F16_MongoConnectionValidator_AcceptsValidUris(string uri, bool isDev)
    {
        var ex = Record.Exception(() => MongoConnectionValidator.ValidateOrThrow(uri, isDev));
        Assert.Null(ex);
    }

    // ---------- F-17: Hardcoded ngrok & Wildcard AllowedHosts Removed ----------
    [Fact]
    public void F17_ViteConfig_And_AppSettingsExample_DoNotContainNgrokOrWildcardAllowedHosts()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string viteConfig = File.ReadAllText(Path.Combine(repoRoot, "client", "vite.config.js"));
        Assert.DoesNotContain("ngrok-free.dev", viteConfig, StringComparison.OrdinalIgnoreCase);

        string exampleSettings = File.ReadAllText(Path.Combine(repoRoot, "server", "appsettings.Example.json"));
        Assert.DoesNotContain("\"AllowedHosts\": \"*\"", exampleSettings, StringComparison.Ordinal);
        Assert.Contains("\"AllowedOrigins\"", exampleSettings, StringComparison.Ordinal);
    }
}
