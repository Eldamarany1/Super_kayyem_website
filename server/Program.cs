using System.Security.Claims;
using System.Text.Json;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Driver;
using SuperKayyem.Data;
using SuperKayyem.Models;

var builder = WebApplication.CreateBuilder(args);

// Add MVC Controllers and Views with camelCase JSON serialization
builder.Services.AddControllersWithViews()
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

// Cookie Authentication for Admin Panel
builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = "AdminCookie";
    options.DefaultAuthenticateScheme = "AdminCookie";
    options.DefaultChallengeScheme = "AdminCookie";
    options.DefaultSignInScheme = "AdminCookie";
    options.DefaultSignOutScheme = "AdminCookie";
})
.AddCookie("AdminCookie", options =>
{
    options.Cookie.Name = "SuperKayyem.AdminAuth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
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

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=AdminAuth}/{action=Login}/{id?}");

app.Run();
