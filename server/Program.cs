using System.Security.Claims;
using System.Text.Json;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.CookiePolicy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using MongoDB.Driver;
using SuperKayyem.Data;
using SuperKayyem.Models;
using SuperKayyem.Security;

var builder = WebApplication.CreateBuilder(args);

// Add MVC Controllers and Views with camelCase JSON serialization + global CSRF protection
builder.Services.AddControllersWithViews(options =>
    {
        options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    });

// Register Cloudinary as a singleton via DI
var cloudName = builder.Configuration["Cloudinary:CloudName"];
var apiKey = builder.Configuration["Cloudinary:ApiKey"];
var apiSecret = builder.Configuration["Cloudinary:ApiSecret"];
var isCloudinaryConfigured = !string.IsNullOrWhiteSpace(cloudName) &&
                             !string.IsNullOrWhiteSpace(apiKey) &&
                             !string.IsNullOrWhiteSpace(apiSecret);

var cloudinaryAccount = isCloudinaryConfigured
    ? new CloudinaryDotNet.Account(cloudName, apiKey, apiSecret)
    : new CloudinaryDotNet.Account("unconfigured", "unconfigured", "unconfigured");
builder.Services.AddSingleton(new Cloudinary(cloudinaryAccount));

// Bind MongoDBSettings from configuration
var mongoSettings = builder.Configuration.GetSection("MongoDBSettings").Get<MongoDBSettings>();
builder.Services.Configure<MongoDBSettings>(builder.Configuration.GetSection("MongoDBSettings"));

// Register SuperKayyemDbContext using MongoDB EF Core provider
builder.Services.AddDbContext<SuperKayyemDbContext>(options =>
    options.UseMongoDB(
        mongoSettings?.AtlasURI ?? "",
        mongoSettings?.DatabaseName ?? "SuperKayyemDb"));

// Register RSA-2048 JWT RS256 helper as a Singleton (auto-generates PEM keys in server/Keys/ if missing)
var jwtKeysDir = Path.Combine(builder.Environment.ContentRootPath, "Keys");
var jwtHelper = new JwtRs256Helper(keysDirectory: jwtKeysDir);
builder.Services.AddSingleton(jwtHelper);

// Cookie Authentication for Admin Panel + Asymmetric RS256 JWT Bearer for API endpoints
builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = "AdminCookie";
    options.DefaultAuthenticateScheme = "AdminCookie";
    options.DefaultChallengeScheme = "AdminCookie";
    options.DefaultSignInScheme = "AdminCookie";
    options.DefaultSignOutScheme = "AdminCookie";
})
.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
{
    options.MapInboundClaims = false;
    options.RequireHttpsMetadata = false; // Allow local HTTP testing on localhost:5080
    options.TokenValidationParameters = jwtHelper.CreateValidationParameters();
})
.AddCookie("AdminCookie", options =>
{
    options.Cookie.Name = "SuperKayyem.AdminAuth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.IsEssential = true;
    options.LoginPath = "/AdminAuth/Login";
    options.AccessDeniedPath = "/AdminAuth/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromHours(12);
    options.SlidingExpiration = true;
    options.Events = new CookieAuthenticationEvents
    {
        OnValidatePrincipal = async context =>
        {
            try
            {
                var userIdStr = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                var email = context.Principal?.FindFirst(ClaimTypes.Email)?.Value;

                if (!int.TryParse(userIdStr, out int userId) && string.IsNullOrEmpty(email))
                {
                    if (context.Principal?.IsInRole("SuperAdmin") == true)
                    {
                        return;
                    }

                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync("AdminCookie");
                    return;
                }

                var db = context.HttpContext.RequestServices.GetRequiredService<SuperKayyemDbContext>();
                var user = await db.AdminUsers.AsNoTracking()
                    .FirstOrDefaultAsync(u => (userId > 0 && u.Id == userId) || 
                                              (!string.IsNullOrEmpty(email) && u.Email != null && u.Email.ToLower() == email.ToLower()));

                // If user was explicitly found and is revoked, rejected, or pending, reject the cookie
                if (user != null && user.Status != "Approved")
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync("AdminCookie");
                }
            }
            catch
            {
                // Never reject on transient DB lookup errors
            }
        }
    };
});

builder.Services.AddAuthorization();

// Global Cookie Policy hardening (mitigates XSS theft, MITM sniffing, and CSRF)
builder.Services.Configure<CookiePolicyOptions>(options =>
{
    options.MinimumSameSitePolicy = SameSiteMode.Strict;
    options.HttpOnly = HttpOnlyPolicy.Always;
    options.Secure = CookieSecurePolicy.Always;
});

// Harden Antiforgery cookie.
// Note: DefaultAntiforgery.CheckSSLConfig throws InvalidOperationException on plain HTTP requests
// when SecurePolicy is Always, so use SameAsRequest in Development to keep http://localhost:5080
// working; global CookiePolicyOptions still appends the Secure flag on emitted Set-Cookie headers.
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "SuperKayyem.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.HeaderName = "X-CSRF-TOKEN";
});

// Modern Web: Native Response Compression (Brotli & Gzip)
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
});

// Configure CORS for frontend
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.WithOrigins(
                  "http://localhost:5173",
                  "http://localhost:3000",
                  "http://localhost:5080"
              )
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});

var app = builder.Build();

if (!isCloudinaryConfigured)
{
    app.Logger.LogWarning("Cloudinary is not configured (missing Cloudinary:CloudName, ApiKey, or ApiSecret in appsettings.json). Media upload features will not work until configured.");
}

// Idempotent backfill for existing MongoDB documents created before IsFree / Subscription fields were added.
// MongoDB.EntityFrameworkCore throws InvalidOperationException when required non-nullable elements are missing.
if (!string.IsNullOrWhiteSpace(mongoSettings?.AtlasURI))
{
    try
    {
        var mongoClient = new MongoClient(mongoSettings.AtlasURI);
        var database = mongoClient.GetDatabase(mongoSettings.DatabaseName ?? "SuperKayyemDb");

        var storiesCollection = database.GetCollection<BsonDocument>("Stories");
        await storiesCollection.UpdateManyAsync(
            Builders<BsonDocument>.Filter.Exists("IsFree", false),
            Builders<BsonDocument>.Update.Set("IsFree", false));

        var accountsCollection = database.GetCollection<BsonDocument>("Accounts");
        await accountsCollection.UpdateManyAsync(
            Builders<BsonDocument>.Filter.Exists("SubscriptionTier", false),
            Builders<BsonDocument>.Update.Set("SubscriptionTier", "Free"));
        await accountsCollection.UpdateManyAsync(
            Builders<BsonDocument>.Filter.Exists("SubscriptionPricePaid", false),
            Builders<BsonDocument>.Update.Set("SubscriptionPricePaid", new BsonDecimal128(Decimal128.Zero)));
        await accountsCollection.UpdateManyAsync(
            Builders<BsonDocument>.Filter.Exists("SubscriptionStartedAt", false),
            Builders<BsonDocument>.Update.Set("SubscriptionStartedAt", BsonNull.Value));
        await accountsCollection.UpdateManyAsync(
            Builders<BsonDocument>.Filter.Exists("SubscriptionExpiresAt", false),
            Builders<BsonDocument>.Update.Set("SubscriptionExpiresAt", BsonNull.Value));
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Skipped MongoDB schema backfill for IsFree/Subscription fields on startup.");
    }

    // Seed SuperAdmin and migrate any remaining plaintext passwords in admin_users & Accounts to PBKDF2-HMAC-SHA256.
    try
    {
        using var scope = app.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<SuperKayyemDbContext>();
        await AdminUserSeedData.EnsureSuperAdminSeededAsync(dbContext);
        var migratedCount = await AdminUserSeedData.MigratePlaintextPasswordsAsync(dbContext);
        if (migratedCount > 0)
        {
            app.Logger.LogInformation("Migrated {Count} plaintext password(s) to PBKDF2-HMAC-SHA256 hashes on startup.", migratedCount);
        }
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Skipped PBKDF2 password migration on startup.");
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Admin/Error");
    app.UseHsts();
}

// Modern Web Security & Performance Headers Middleware
app.Use(async (context, next) =>
{
    context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
    context.Response.Headers.Append("X-Frame-Options", "SAMEORIGIN");
    context.Response.Headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");
    context.Response.Headers.Append("Permissions-Policy", "camera=(), microphone=(), geolocation=()");
    await next();
});

app.UseResponseCompression();

// High-Performance Immutable Static File Caching
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        var path = ctx.File.Name;
        if (path.EndsWith(".css") || path.EndsWith(".js") || path.EndsWith(".svg") || path.EndsWith(".webp"))
        {
            ctx.Context.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
        }
    }
});

app.UseRouting();

app.UseCors("AllowFrontend");

app.UseCookiePolicy();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=AdminAuth}/{action=Login}/{id?}");

app.Run();
