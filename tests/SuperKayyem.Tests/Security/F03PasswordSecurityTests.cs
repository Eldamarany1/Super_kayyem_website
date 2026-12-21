using System.Security.Claims;
using System.Text.Json;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SuperKayyem.Controllers;
using SuperKayyem.Data;
using SuperKayyem.Models;
using SuperKayyem.Security.Migration;
using SuperKayyem.ViewModels;
using Account = SuperKayyem.Models.Account;

namespace SuperKayyem.Tests.Security;

public sealed class F03PasswordSecurityTests
{
    private static SuperKayyemDbContext CreateInMemoryContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<SuperKayyemDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;

        return new SuperKayyemDbContext(options);
    }

    private static void SetupController(Controller controller, ClaimsPrincipal? principal = null)
    {
        var services = new ServiceCollection();
        services.AddMvc();

        var authServiceMock = new Mock<IAuthenticationService>();
        authServiceMock
            .Setup(a => a.SignInAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<ClaimsPrincipal>(), It.IsAny<AuthenticationProperties>()))
            .Returns(Task.CompletedTask);
        authServiceMock
            .Setup(a => a.SignOutAsync(It.IsAny<HttpContext>(), It.IsAny<string>(), It.IsAny<AuthenticationProperties>()))
            .Returns(Task.CompletedTask);
        services.AddSingleton(authServiceMock.Object);

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider()
        };

        if (principal != null)
        {
            httpContext.User = principal;
        }

        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());

        var urlHelperMock = new Mock<IUrlHelper>();
        urlHelperMock.Setup(u => u.Action(It.IsAny<UrlActionContext>())).Returns("/Admin/Index");
        urlHelperMock.Setup(u => u.IsLocalUrl(It.IsAny<string>())).Returns(true);
        controller.Url = urlHelperMock.Object;
    }

    [Fact]
    public async Task AdminAuth_JoinTeam_And_Login_HashAndVerifyPassword()
    {
        using var context = CreateInMemoryContext(nameof(AdminAuth_JoinTeam_And_Login_HashAndVerifyPassword));
        var hasher = new PasswordHasher<AdminUser>();
        var controller = new AdminAuthController(context, passwordHasher: hasher);
        SetupController(controller);

        const string rawPassword = "StrongAdminPassword!99";
        var joinModel = new JoinTeamViewModel
        {
            FullName = "Test Admin",
            Email = "admin-test@example.com",
            Password = rawPassword,
            ConfirmPassword = rawPassword
        };

        await controller.JoinTeam(joinModel);

        AdminUser? created = await context.AdminUsers.FirstOrDefaultAsync(u => u.Email == "admin-test@example.com");
        Assert.NotNull(created);
        Assert.NotEqual(rawPassword, created.Password);
        Assert.StartsWith("AQAAAA", created.Password, StringComparison.Ordinal);

        created.Status = "Approved";
        await context.SaveChangesAsync();

        // Wrong password fails
        var badLogin = await controller.Login(new AdminLoginViewModel
        {
            Email = "admin-test@example.com",
            Password = "WrongPassword!"
        });
        var badView = Assert.IsType<ViewResult>(badLogin);
        Assert.NotNull(badView.ViewData["ErrorMessage"]);

        // Valid password succeeds
        var goodLogin = await controller.Login(new AdminLoginViewModel
        {
            Email = "admin-test@example.com",
            Password = rawPassword
        });
        Assert.IsType<RedirectToActionResult>(goodLogin);
    }

    [Fact]
    public async Task AdminAuth_Profile_GetAndPost_NeverPopulateViewModelPassword()
    {
        using var context = CreateInMemoryContext(nameof(AdminAuth_Profile_GetAndPost_NeverPopulateViewModelPassword));
        var hasher = new PasswordHasher<AdminUser>();
        var admin = new AdminUser
        {
            Id = 10,
            FullName = "Profile Admin",
            Email = "profile@example.com",
            Role = "Admin",
            Status = "Approved"
        };
        admin.Password = hasher.HashPassword(admin, "InitialPass!123");
        context.AdminUsers.Add(admin);
        await context.SaveChangesAsync();

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "10"),
            new Claim(ClaimTypes.Name, admin.FullName),
            new Claim(ClaimTypes.Email, admin.Email),
            new Claim(ClaimTypes.Role, "Admin")
        ], "AdminCookie"));

        var controller = new AdminAuthController(context, passwordHasher: hasher);
        SetupController(controller, principal);

        var getResult = Assert.IsType<ViewResult>(await controller.Profile());
        var getModel = Assert.IsType<AdminProfileViewModel>(getResult.Model);
        Assert.Null(getModel.Password);

        var postResult = Assert.IsType<ViewResult>(await controller.Profile(new AdminProfileViewModel
        {
            Id = 10,
            FullName = "Updated Admin",
            Email = "profile@example.com",
            Password = "NewStrongPassword!456"
        }));
        var postModel = Assert.IsType<AdminProfileViewModel>(postResult.Model);
        Assert.Null(postModel.Password);

        AdminUser updated = await context.AdminUsers.FirstAsync(u => u.Id == 10);
        Assert.NotEqual("NewStrongPassword!456", updated.Password);
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(updated, updated.Password, "NewStrongPassword!456"));
    }

    [Fact]
    public async Task AccountController_Create_RejectsMissingPassword_AndHashesProvidedPassword()
    {
        using var context = CreateInMemoryContext(nameof(AccountController_Create_RejectsMissingPassword_AndHashesProvidedPassword));
        var hasher = new PasswordHasher<Account>();
        var cloudinary = new Cloudinary(new CloudinaryDotNet.Account("test", "key", "secret"));
        var controller = new AccountController(context, NullLogger<AccountController>.Instance, cloudinary, passwordHasher: hasher);
        SetupController(controller);

        // Missing password must fail validation (no hardcoded "password123" fallback)
        var missingPassModel = new Account
        {
            FirstName = "Ali",
            LastName = "Hassan",
            Email = "ali@example.com",
            Password = string.Empty,
            Gender = "ذكر",
            DateOfBirth = new DateTime(1990, 1, 1)
        };
        var invalidResult = await controller.Create(missingPassModel, null);
        Assert.IsType<ViewResult>(invalidResult);
        Assert.Empty(context.Accounts);

        controller.ModelState.Clear();

        // Valid password is hashed
        var validModel = new Account
        {
            FirstName = "Ali",
            LastName = "Hassan",
            Email = "ali@example.com",
            Password = "CustomerPass!2026",
            Gender = "ذكر",
            DateOfBirth = new DateTime(1990, 1, 1)
        };
        var validResult = await controller.Create(validModel, null);
        Assert.IsType<RedirectToActionResult>(validResult);

        Account saved = await context.Accounts.FirstAsync();
        Assert.NotEqual("CustomerPass!2026", saved.Password);
        Assert.NotEqual("password123", saved.Password);
        Assert.StartsWith("AQAAAA", saved.Password, StringComparison.Ordinal);
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(saved, saved.Password, "CustomerPass!2026"));
    }

    [Fact]
    public async Task AdminUserSeedData_ReadsFromConfig_HashesPassword_AndNeverOverwritesExisting()
    {
        using var context = CreateInMemoryContext(nameof(AdminUserSeedData_ReadsFromConfig_HashesPassword_AndNeverOverwritesExisting));
        var hasher = new PasswordHasher<AdminUser>();

        // Without config, does not seed any hardcoded credentials
        await AdminUserSeedData.EnsureSuperAdminSeededAsync(context, passwordHasher: hasher);
        Assert.Empty(context.AdminUsers);

        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SeedAdmin:Email"] = "leader@example.com",
                ["SeedAdmin:Password"] = "ConfiguredSeed!99"
            })
            .Build();

        await AdminUserSeedData.EnsureSuperAdminSeededAsync(context, configuration: config, passwordHasher: hasher);
        AdminUser seeded = await context.AdminUsers.FirstAsync();
        Assert.NotEqual("ConfiguredSeed!99", seeded.Password);
        Assert.Equal(PasswordVerificationResult.Success, hasher.VerifyHashedPassword(seeded, seeded.Password, "ConfiguredSeed!99"));

        // Change password and re-run seeder: must NEVER overwrite existing password
        string rotatedHash = hasher.HashPassword(seeded, "RotatedLeader!77");
        seeded.Password = rotatedHash;
        await context.SaveChangesAsync();

        await AdminUserSeedData.EnsureSuperAdminSeededAsync(context, configuration: config, passwordHasher: hasher);
        AdminUser afterReseed = await context.AdminUsers.FirstAsync();
        Assert.Equal(rotatedHash, afterReseed.Password);
    }

    [Fact]
    public void AccountSeedData_DoesNotContainPlaintextDefaultPassword()
    {
        List<Account> samples = AccountSeedData.BuildSampleAccounts();
        Assert.NotEmpty(samples);
        Assert.All(samples, a =>
        {
            Assert.NotEqual("password123", a.Password);
            Assert.StartsWith("AQAAAA", a.Password, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task LegacyPasswordMigrator_DryRun_Execute_And_Idempotency()
    {
        using var context = CreateInMemoryContext(nameof(LegacyPasswordMigrator_DryRun_Execute_And_Idempotency));
        var accountHasher = new PasswordHasher<Account>();
        var adminHasher = new PasswordHasher<AdminUser>();

        var alreadyHashedAdmin = new AdminUser { Id = 2, FullName = "Hashed", Email = "h@example.com", Role = "Admin", Status = "Approved" };
        alreadyHashedAdmin.Password = adminHasher.HashPassword(alreadyHashedAdmin, "AlreadyHashed!1");

        context.Accounts.Add(new Account
        {
            Id = 1,
            FirstName = "Legacy",
            LastName = "User",
            Email = "legacy@example.com",
            Password = "legacy-plaintext-password",
            Gender = "ذكر",
            DateOfBirth = new DateTime(1990, 1, 1)
        });
        context.AdminUsers.Add(new AdminUser
        {
            Id = 1,
            FullName = "Legacy Admin",
            Email = "legacy-admin@example.com",
            Password = "legacy-admin-password",
            Role = "Admin",
            Status = "Approved"
        });
        context.AdminUsers.Add(alreadyHashedAdmin);
        await context.SaveChangesAsync();

        var migrator = new LegacyPasswordMigrator(accountHasher, adminHasher);

        // 1. Dry-run: zero modifications
        PasswordMigrationReport dryRun = await migrator.RunAsync(context, new PasswordMigrationOptions { Execute = false });
        Assert.False(dryRun.ExecuteRequested);
        Assert.Equal(1, dryRun.AccountsPlaintext);
        Assert.Equal(0, dryRun.AccountsMigrated);
        Assert.Equal(1, dryRun.AdminUsersPlaintext);
        Assert.Equal(1, dryRun.AdminUsersAlreadyHashed);
        Assert.Equal(0, dryRun.AdminUsersMigrated);
        Assert.Equal("legacy-plaintext-password", (await context.Accounts.FirstAsync(a => a.Id == 1)).Password);

        // 2. Execute: hashes plaintext only
        PasswordMigrationReport exec = await migrator.RunAsync(context, new PasswordMigrationOptions { Execute = true });
        Assert.Equal(1, exec.AccountsMigrated);
        Assert.Equal(1, exec.AdminUsersMigrated);

        Account migratedAcc = await context.Accounts.FirstAsync(a => a.Id == 1);
        AdminUser migratedAdm = await context.AdminUsers.FirstAsync(u => u.Id == 1);
        AdminUser untouchedAdm = await context.AdminUsers.FirstAsync(u => u.Id == 2);

        Assert.StartsWith("AQAAAA", migratedAcc.Password, StringComparison.Ordinal);
        Assert.Equal(PasswordVerificationResult.Success, accountHasher.VerifyHashedPassword(migratedAcc, migratedAcc.Password, "legacy-plaintext-password"));
        Assert.Equal(PasswordVerificationResult.Success, adminHasher.VerifyHashedPassword(migratedAdm, migratedAdm.Password, "legacy-admin-password"));
        Assert.Equal(alreadyHashedAdmin.Password, untouchedAdm.Password);

        // 3. Second run: idempotent (no double-hashing)
        PasswordMigrationReport rerun = await migrator.RunAsync(context, new PasswordMigrationOptions { Execute = true });
        Assert.Equal(0, rerun.AccountsPlaintext);
        Assert.Equal(0, rerun.AccountsMigrated);
        Assert.Equal(1, rerun.AccountsAlreadyHashed);
        Assert.Equal(0, rerun.AdminUsersPlaintext);
        Assert.Equal(0, rerun.AdminUsersMigrated);
        Assert.Equal(2, rerun.AdminUsersAlreadyHashed);
    }

    [Fact]
    public void JsonSerialization_OmitsPasswordOnAccountAndAdminUser()
    {
        var account = new Account
        {
            Id = 1,
            FirstName = "Test",
            LastName = "User",
            Email = "test@example.com",
            Password = "ShouldNeverSerializePassword"
        };
        var admin = new AdminUser
        {
            Id = 1,
            FullName = "Admin",
            Email = "admin@example.com",
            Password = "ShouldNeverSerializeAdminPassword"
        };

        string accountJson = JsonSerializer.Serialize(account);
        string adminJson = JsonSerializer.Serialize(admin);

        Assert.DoesNotContain("ShouldNeverSerializePassword", accountJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Password\"", accountJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ShouldNeverSerializeAdminPassword", adminJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Password\"", adminJson, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Views", "AdminAuth", "Profile.cshtml")]
    [InlineData("Views", "AdminAuth", "TeamRequests.cshtml")]
    [InlineData("Views", "Account", "AccountList.cshtml")]
    [InlineData("Views", "Account", "Read.cshtml")]
    [InlineData("Views", "Account", "Update.cshtml")]
    public void RazorViews_DoNotRenderPasswordsInHtmlOrJavaScript(params string[] relativePathParts)
    {
        string serverRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "server"));
        string viewPath = Path.Combine(new[] { serverRoot }.Concat(relativePathParts).ToArray());
        Assert.True(File.Exists(viewPath), $"Expected view file at {viewPath}");

        string content = File.ReadAllText(viewPath);
        Assert.DoesNotContain("@Model.Password", content, StringComparison.Ordinal);
        Assert.DoesNotContain("@user.Password", content, StringComparison.Ordinal);
        Assert.DoesNotContain("@req.Password", content, StringComparison.Ordinal);
        Assert.DoesNotContain("@account.Password", content, StringComparison.Ordinal);
        Assert.DoesNotContain("toggleAdminPassword", content, StringComparison.Ordinal);
        Assert.DoesNotContain("toggleCustPass", content, StringComparison.Ordinal);
        Assert.DoesNotContain("toggleReadPass", content, StringComparison.Ordinal);
    }
}
