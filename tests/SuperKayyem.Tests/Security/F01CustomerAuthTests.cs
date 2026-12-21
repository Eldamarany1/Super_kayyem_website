using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SuperKayyem.Controllers;
using SuperKayyem.Models;
using SuperKayyem.Security.Auth;

namespace SuperKayyem.Tests.Security;

public class F01CustomerAuthTests
{
    private static SuperKayyemDbContext CreateDbContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<SuperKayyemDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new SuperKayyemDbContext(options);
    }

    private static JwtOptions CreateValidJwtOptions(int expirationMinutes = 60) => new()
    {
        SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        Issuer = "SuperKayyem.Tests",
        Audience = "SuperKayyem.Client.Tests",
        ExpirationMinutes = expirationMinutes
    };

    private static Cloudinary CreateDummyCloudinary() =>
        new(new CloudinaryDotNet.Account("test-cloud", "test-key", "test-secret"));

    private static AccountsController CreateController(
        SuperKayyemDbContext db,
        JwtOptions jwtOptions,
        ClaimsPrincipal? user = null)
    {
        var blindIndex = TestCryptoFixtures.CreateBlindIndexService();
        var passwordHasher = new PasswordHasher<Models.Account>();
        var tokenService = new CustomerJwtTokenService(Options.Create(jwtOptions));

        var controller = new AccountsController(
            db,
            NullLogger<AccountsController>.Instance,
            CreateDummyCloudinary(),
            blindIndex,
            passwordHasher,
            tokenService);

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = user ?? new ClaimsPrincipal(new ClaimsIdentity())
            }
        };

        return controller;
    }

    private static ClaimsPrincipal CreateCustomerPrincipal(int accountId)
    {
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, accountId.ToString()),
            new Claim(ClaimTypes.NameIdentifier, accountId.ToString()),
            new Claim(ClaimTypes.Role, "Customer")
        };
        return new ClaimsPrincipal(new ClaimsIdentity(claims, JwtBearerDefaults.AuthenticationScheme));
    }

    [Fact]
    public void ProtectedEndpoints_RequireJwtBearerAuthorizeAttribute()
    {
        var methods = new[]
        {
            typeof(AccountsController).GetMethod(nameof(AccountsController.GetById))!,
            typeof(AccountsController).GetMethod(nameof(AccountsController.UpdateProfile))!,
            typeof(AccountsController).GetMethod(nameof(AccountsController.OwnStory))!
        };

        foreach (var method in methods)
        {
            var authorize = method.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(authorize);
            Assert.Equal(JwtBearerDefaults.AuthenticationScheme, authorize!.AuthenticationSchemes);
        }
    }

    [Fact]
    public async Task JwtBearerAuthentication_RejectsAnonymous_Invalid_AndExpiredTokens_AndAcceptsValidToken()
    {
        var jwtOptions = CreateValidJwtOptions(expirationMinutes: 30);
        byte[] keyBytes = Convert.FromBase64String(jwtOptions.SigningKey);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwtOptions.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwtOptions.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(keyBytes),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero
                };
            });
        services.AddAuthorization();

        using var provider = services.BuildServiceProvider();

        async Task<AuthenticateResult> AuthenticateWithHeaderAsync(string? authHeader)
        {
            using var scope = provider.CreateScope();
            var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            if (authHeader != null)
            {
                httpContext.Request.Headers.Authorization = authHeader;
            }
            var authService = scope.ServiceProvider.GetRequiredService<IAuthenticationService>();
            return await authService.AuthenticateAsync(httpContext, JwtBearerDefaults.AuthenticationScheme);
        }

        // 1. Anonymous (no token) -> 401 equivalent (not authenticated)
        var anonResult = await AuthenticateWithHeaderAsync(null);
        Assert.False(anonResult.Succeeded);

        // 2. Tampered / invalid JWT -> rejected
        var invalidResult = await AuthenticateWithHeaderAsync("Bearer not.a.valid.jwt");
        Assert.False(invalidResult.Succeeded);

        // 3. Expired JWT -> rejected
        var expiredDescriptor = new JwtSecurityToken(
            issuer: jwtOptions.Issuer,
            audience: jwtOptions.Audience,
            claims: [new Claim(JwtRegisteredClaimNames.Sub, "42")],
            notBefore: DateTime.UtcNow.AddMinutes(-20),
            expires: DateTime.UtcNow.AddMinutes(-5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(keyBytes), SecurityAlgorithms.HmacSha256));
        string expiredToken = new JwtSecurityTokenHandler().WriteToken(expiredDescriptor);
        var expiredResult = await AuthenticateWithHeaderAsync($"Bearer {expiredToken}");
        Assert.False(expiredResult.Succeeded);

        // 4. Valid JWT issued by CustomerJwtTokenService -> accepted, minimal claims only
        using var tokenService = new CustomerJwtTokenService(Options.Create(jwtOptions));
        var account = new Models.Account { Id = 42, Email = "parent@example.com", FirstName = "Ali", LastName = "Hassan" };
        string validToken = tokenService.CreateToken(account);

        var validResult = await AuthenticateWithHeaderAsync($"Bearer {validToken}");
        Assert.True(validResult.Succeeded);
        Assert.Equal("42", validResult.Principal!.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.True(validResult.Principal!.IsInRole("Customer"));
        Assert.Null(validResult.Principal!.FindFirst(ClaimTypes.Email));
        Assert.Null(validResult.Principal!.FindFirst("password"));
    }

    [Fact]
    public async Task RegisterAndLogin_HashPassword_IssueJwt_AndExcludePasswordAndEmailHashFromResponse()
    {
        using var db = CreateDbContext(nameof(RegisterAndLogin_HashPassword_IssueJwt_AndExcludePasswordAndEmailHashFromResponse));
        var jwtOptions = CreateValidJwtOptions();
        var controller = CreateController(db, jwtOptions);

        var registerResult = await controller.Register(
            firstName: "Sara",
            lastName: "Mahmoud",
            email: "Sara@Example.com",
            password: "StrongPassword!123",
            dateOfBirth: null,
            gender: "أنثى",
            childrenJson: null,
            avatarUrl: null,
            avatarFile: null);

        var registerOk = Assert.IsType<OkObjectResult>(registerResult);
        string registerJson = JsonSerializer.Serialize(registerOk.Value);
        Assert.DoesNotContain("StrongPassword!123", registerJson);
        Assert.DoesNotContain("EmailHash", registerJson);
        Assert.DoesNotContain("emailHash", registerJson);

        var storedAccount = await db.Accounts.SingleAsync();
        Assert.NotEqual("StrongPassword!123", storedAccount.Password);
        Assert.StartsWith("AQAAAA", storedAccount.Password);

        // Wrong password rejected
        var badLogin = await controller.Login(new LoginDto { Email = "sara@example.com", Password = "WrongPassword" });
        Assert.IsType<UnauthorizedObjectResult>(badLogin);

        // Correct password returns AccountResponseDto with JWT and no secrets
        var goodLogin = await controller.Login(new LoginDto { Email = "sara@example.com", Password = "StrongPassword!123" });
        var loginOk = Assert.IsType<OkObjectResult>(goodLogin);
        var dto = Assert.IsType<AccountResponseDto>(loginOk.Value);
        Assert.False(string.IsNullOrWhiteSpace(dto.Token));

        string loginJson = JsonSerializer.Serialize(dto);
        Assert.DoesNotContain("StrongPassword!123", loginJson);
        Assert.DoesNotContain("AQAAAA", loginJson);
        Assert.DoesNotContain("EmailHash", loginJson);
    }

    [Fact]
    public async Task GetById_PutProfile_And_OwnStory_EnforceOwnership_Return403OnMismatch()
    {
        using var db = CreateDbContext(nameof(GetById_PutProfile_And_OwnStory_EnforceOwnership_Return403OnMismatch));
        db.Accounts.AddRange(
            new Models.Account { Id = 1, FirstName = "User1", LastName = "Test", Email = "u1@example.com", Password = "h1", Gender = "ذكر" },
            new Models.Account { Id = 2, FirstName = "User2", LastName = "Test", Email = "u2@example.com", Password = "h2", Gender = "أنثى" });
        db.Stories.Add(new Story { Id = 10, Title = "Free Story", Price = 0m });
        await db.SaveChangesAsync();

        var jwtOptions = CreateValidJwtOptions();
        var controllerAsUser1 = CreateController(db, jwtOptions, CreateCustomerPrincipal(1));

        // Cross-account GET -> 403
        Assert.IsType<ForbidResult>(await controllerAsUser1.GetById(2));

        // Cross-account PUT -> 403
        Assert.IsType<ForbidResult>(await controllerAsUser1.UpdateProfile(2, "Hacked", null, null, null, null, null, null, null));

        // Cross-account OwnStory -> 403
        Assert.IsType<ForbidResult>(await controllerAsUser1.OwnStory(2, 10));

        // Owner GET -> 200 without Password
        var ownGet = await controllerAsUser1.GetById(1);
        var ownOk = Assert.IsType<OkObjectResult>(ownGet);
        Assert.IsType<AccountResponseDto>(ownOk.Value);
    }

    [Fact]
    public async Task OwnStory_RejectsSelfGrantOfPaidStory_AndAllowsFreeStory()
    {
        using var db = CreateDbContext(nameof(OwnStory_RejectsSelfGrantOfPaidStory_AndAllowsFreeStory));
        db.Accounts.Add(new Models.Account
        {
            Id = 5,
            FirstName = "Owner",
            LastName = "Test",
            Email = "owner@example.com",
            Password = "h",
            Gender = "ذكر",
            OwnedStoryIds = [1]
        });
        db.Stories.AddRange(
            new Story { Id = 10, Title = "Free Story", Price = 0m },
            new Story { Id = 20, Title = "Paid Story", Price = 50m });
        await db.SaveChangesAsync();

        var jwtOptions = CreateValidJwtOptions();
        var controller = CreateController(db, jwtOptions, CreateCustomerPrincipal(5));

        // Paid story self-grant rejected with 403
        var paidResult = await controller.OwnStory(5, 20);
        var forbidden = Assert.IsType<ObjectResult>(paidResult);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);

        var reloaded = await db.Accounts.SingleAsync(a => a.Id == 5);
        Assert.DoesNotContain(20, reloaded.OwnedStoryIds!);

        // Free story allowed
        var freeResult = await controller.OwnStory(5, 10);
        Assert.IsType<OkObjectResult>(freeResult);
        reloaded = await db.Accounts.SingleAsync(a => a.Id == 5);
        Assert.Contains(10, reloaded.OwnedStoryIds!);
    }
}
