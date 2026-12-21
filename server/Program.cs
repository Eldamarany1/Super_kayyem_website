using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.CookiePolicy;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using MongoDB.Driver;
using SuperKayyem.Data;
using SuperKayyem.Models;
using SuperKayyem.Security;
using SuperKayyem.Security.Auth;
using SuperKayyem.Security.Files;
using SuperKayyem.Security.Migration;
using SuperKayyem.Security.Mongo;
using SuperKayyem.Security.Pdf;
using SuperKayyem.Security.RateLimiting;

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

// Bind and validate MongoDBSettings fail-closed at startup (F-16)
var mongoSettings = builder.Configuration.GetSection("MongoDBSettings").Get<MongoDBSettings>();
builder.Services.Configure<MongoDBSettings>(builder.Configuration.GetSection("MongoDBSettings"));
MongoConnectionValidator.ValidateOrThrow(mongoSettings?.AtlasURI, builder.Environment.IsDevelopment());

// Register SuperKayyemDbContext using MongoDB EF Core provider
builder.Services.AddDbContext<SuperKayyemDbContext>(options =>
    options.UseMongoDB(
        mongoSettings!.AtlasURI,
        mongoSettings.DatabaseName ?? "SuperKayyemDb"));

// Register field-level AES-256-GCM encryption and HMAC-SHA256 blind-index services
builder.Services.AddFieldSecurity(builder.Configuration);

// Register password hashers, customer JWT options/service, and SSRF-safe PDF client
builder.Services.AddScoped<IPasswordHasher<SuperKayyem.Models.Account>, PasswordHasher<SuperKayyem.Models.Account>>();
builder.Services.AddScoped<IPasswordHasher<AdminUser>, PasswordHasher<AdminUser>>();
builder.Services.AddSingleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>();
builder.Services.AddOptions<JwtOptions>()
    .BindConfiguration(JwtOptions.SectionName)
    .ValidateOnStart();
builder.Services.AddSingleton<ICustomerJwtTokenService, CustomerJwtTokenService>();
builder.Services.AddHttpClient(StoryPdfService.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false
});
builder.Services.AddScoped<IStoryPdfService, StoryPdfService>();

// File upload validation & multipart body limit (F-08)
builder.Services.Configure<FileUploadValidationOptions>(builder.Configuration.GetSection(FileUploadValidationOptions.SectionName));
builder.Services.AddSingleton<IFileUploadValidator, FileUploadValidator>();
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 30 * 1024 * 1024; // 30 MB ceiling for PDF + form fields
});

// Configurable authentication rate limiting (F-06)
var rateLimitOptions = builder.Configuration.GetSection(AuthRateLimitOptions.SectionName).Get<AuthRateLimitOptions>()
    ?? new AuthRateLimitOptions();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
        }
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            error = "Too many requests. Please try again later."
        }, cancellationToken: token);
    };

    options.AddPolicy(AuthRateLimitOptions.LoginPolicyName, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, rateLimitOptions.LoginPermitLimit),
                Window = TimeSpan.FromSeconds(Math.Max(1, rateLimitOptions.LoginWindowSeconds)),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy(AuthRateLimitOptions.RegisterPolicyName, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, rateLimitOptions.RegisterPermitLimit),
                Window = TimeSpan.FromSeconds(Math.Max(1, rateLimitOptions.RegisterWindowSeconds)),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy(AuthRateLimitOptions.PasswordChangePolicyName, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = Math.Max(1, rateLimitOptions.PasswordChangePermitLimit),
                Window = TimeSpan.FromSeconds(Math.Max(1, rateLimitOptions.PasswordChangeWindowSeconds)),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

// HSTS (F-11) — 365 days without includeSubDomains/preload until domain topology is confirmed
builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = false;
    options.Preload = false;
});

// Forwarded headers (F-11) — trust only explicitly configured KnownProxies; never blindly clear
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    var knownProxies = builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>();
    if (knownProxies != null)
    {
        foreach (var proxy in knownProxies)
        {
            if (System.Net.IPAddress.TryParse(proxy, out var ip))
            {
                options.KnownProxies.Add(ip);
            }
        }
    }
});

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
                var blindIndexService = context.HttpContext.RequestServices.GetRequiredService<IBlindIndexService>();
                var emailHash = !string.IsNullOrWhiteSpace(email) ? blindIndexService.ComputeIndex(email) : null;
                var user = await db.AdminUsers.AsNoTracking()
                    .FirstOrDefaultAsync(u => (userId > 0 && u.Id == userId) ||
                                              (emailHash != null && u.EmailHash == emailHash));

                // If user was explicitly found and is revoked, rejected, or pending, reject the cookie
                if (user != null && user.Status != "Approved")
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync("AdminCookie");
                }
            }
            catch (Exception ex)
            {
                var logger = context.HttpContext.RequestServices.GetService<ILogger<Program>>();
                logger?.LogWarning(ex, "AdminCookie OnValidatePrincipal lookup failed.");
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

// Configure strict CORS policy from configuration (F-17)
var configuredCorsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
if (configuredCorsOrigins.Any(o => o.Trim() == "*"))
{
    throw new InvalidOperationException("Cors:AllowedOrigins must not contain wildcard '*'.");
}
string[] effectiveCorsOrigins = configuredCorsOrigins.Length > 0
    ? configuredCorsOrigins
    : builder.Environment.IsDevelopment()
        ? ["http://localhost:5173", "http://localhost:3000", "http://localhost:5080"]
        : [];
if (!builder.Environment.IsDevelopment() && effectiveCorsOrigins.Length == 0)
{
    throw new InvalidOperationException("Cors:AllowedOrigins must be explicitly configured in non-development environments.");
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        if (effectiveCorsOrigins.Length > 0)
        {
            policy.WithOrigins(effectiveCorsOrigins)
                  .WithHeaders("Content-Type", "Authorization")
                  .WithMethods("GET", "POST", "PUT", "DELETE");
        }
    });
});

var app = builder.Build();

if (!isCloudinaryConfigured)
{
    app.Logger.LogWarning("Cloudinary is not configured (missing Cloudinary:CloudName, ApiKey, or ApiSecret in appsettings.json). Media upload features will not work until configured.");
}

if (args.Contains("--migrate-legacy-encryption", StringComparer.Ordinal))
{
    bool execute = args.Contains("--execute", StringComparer.Ordinal);
    string confirmDb = args
        .FirstOrDefault(a => a.StartsWith("--confirm-db=", StringComparison.Ordinal))?
        .Substring("--confirm-db=".Length) ?? string.Empty;
    string? checkpointPath = args
        .FirstOrDefault(a => a.StartsWith("--checkpoint=", StringComparison.Ordinal))?
        .Substring("--checkpoint=".Length);

    var migrationOptions = new MigrationOptions
    {
        Execute = execute,
        ConfirmDatabaseName = confirmDb,
        ExpectedDatabaseName = "SuperKayyemDb",
        CheckpointFilePath = string.IsNullOrWhiteSpace(checkpointPath) ? null : checkpointPath
    };

    try
    {
        using IServiceScope scope = app.Services.CreateScope();
        MongoDBSettings settings = scope.ServiceProvider.GetRequiredService<IOptions<MongoDBSettings>>().Value;
        if (string.IsNullOrWhiteSpace(settings.AtlasURI))
        {
            Console.Error.WriteLine("Migration aborted: MongoDBSettings:AtlasURI is not configured.");
            Environment.ExitCode = 1;
            return;
        }

        string dbName = string.IsNullOrWhiteSpace(settings.DatabaseName) ? "SuperKayyemDb" : settings.DatabaseName;
        var mongoClient = new MongoClient(settings.AtlasURI);
        IMongoDatabase database = mongoClient.GetDatabase(dbName);

        var encryptionService = scope.ServiceProvider.GetRequiredService<IFieldEncryptionService>();
        var blindIndexService = scope.ServiceProvider.GetRequiredService<IBlindIndexService>();

        var migrator = new LegacyEncryptionMigrator(database, encryptionService, blindIndexService);
        MigrationReport report = await migrator.RunAsync(migrationOptions);

        Console.WriteLine($"Legacy Encryption Migration Report (Database={report.DatabaseName}, Execute={report.ExecuteRequested}, ExecutedWrites={report.ExecutedWrites})");
        foreach (CollectionMigrationStats c in report.Collections)
        {
            Console.WriteLine(
                $"  [{c.CollectionName}] Docs={c.RootDocuments} Scanned={c.DocumentsScanned} Eligible={c.DocumentsEligibleForMigration} " +
                $"Modified={c.DocumentsModified} Conflicts={c.ConcurrencyConflicts} Failed={c.DocumentsFailed} | " +
                $"Fields(Plaintext={c.PlaintextFields}, Valid={c.EncryptedValidFields}, Null={c.NullFields}, Malformed={c.EncryptedMalformedFields}) | " +
                $"MissingEmailHash={c.MissingEmailHashCount} DupEmails={c.DuplicateNormalizedEmails}");

            foreach (QuarantinedItem q in c.QuarantinedItems)
            {
                Console.WriteLine($"    QUARANTINE: Collection={q.Collection} DocId={q.DocId} Field={q.Field} Reason={q.Reason}");
            }
        }

        if (report.HasBlockers)
        {
            Console.Error.WriteLine($"Migration blocked: {report.BlockerReason ?? $"Malformed={report.TotalMalformedFields}, DuplicateEmails={report.TotalDuplicateEmails}, FailedDocs={report.TotalDocumentsFailed}"}");
            Environment.ExitCode = 1;
            return;
        }

        Environment.ExitCode = 0;
        return;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Migration failed with {ex.GetType().Name}.");
        Environment.ExitCode = 1;
        return;
    }
}

if (args.Contains("--security-closeout-db", StringComparer.Ordinal))
{
    bool execute = args.Contains("--execute", StringComparer.Ordinal);
    string confirmDb = args
        .FirstOrDefault(a => a.StartsWith("--confirm-db=", StringComparison.Ordinal))?
        .Substring("--confirm-db=".Length) ?? string.Empty;

    try
    {
        using IServiceScope scope = app.Services.CreateScope();
        MongoDBSettings settings = scope.ServiceProvider.GetRequiredService<IOptions<MongoDBSettings>>().Value;
        string dbName = string.IsNullOrWhiteSpace(settings.DatabaseName) ? "SuperKayyemDb" : settings.DatabaseName;

        if (!string.Equals(dbName, "SuperKayyemDb", StringComparison.Ordinal) ||
            !string.Equals(confirmDb, "SuperKayyemDb", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Closeout aborted: database identity mismatch (configured='{dbName}', confirmed='{confirmDb}').");
            Environment.ExitCode = 1;
            return;
        }

        if (string.IsNullOrWhiteSpace(settings.AtlasURI))
        {
            Console.Error.WriteLine("Closeout aborted: MongoDBSettings:AtlasURI is not configured.");
            Environment.ExitCode = 1;
            return;
        }

        var accountHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<SuperKayyem.Models.Account>>();
        var adminHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AdminUser>>();
        var mongoClient = new MongoClient(settings.AtlasURI);
        IMongoDatabase database = mongoClient.GetDatabase(dbName);

        var accountsCol = database.GetCollection<MongoDB.Bson.BsonDocument>("Accounts");
        var adminsCol = database.GetCollection<MongoDB.Bson.BsonDocument>("admin_users");

        int accScanned = 0, accPlain = 0, accHashed = 0, accMigrated = 0, emptyPw = 0;
        foreach (var doc in await (await accountsCol.FindAsync(MongoDB.Bson.BsonDocument.Parse("{}"))).ToListAsync())
        {
            accScanned++;
            string? pw = doc.Contains("Password") && doc["Password"].IsString ? doc["Password"].AsString : null;
            if (string.IsNullOrWhiteSpace(pw)) { emptyPw++; continue; }
            if (LegacyPasswordMigrator.IsIdentityHash(pw)) { accHashed++; continue; }
            accPlain++;
            if (execute)
            {
                string hashed = accountHasher.HashPassword(new SuperKayyem.Models.Account(), pw);
                var filter = Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("_id", doc["_id"]);
                var update = Builders<MongoDB.Bson.BsonDocument>.Update.Set("Password", hashed);
                await accountsCol.UpdateOneAsync(filter, update);
                accMigrated++;
            }
        }

        int admScanned = 0, admPlain = 0, admHashed = 0, admMigrated = 0;
        foreach (var doc in await (await adminsCol.FindAsync(MongoDB.Bson.BsonDocument.Parse("{}"))).ToListAsync())
        {
            admScanned++;
            string? pw = doc.Contains("Password") && doc["Password"].IsString ? doc["Password"].AsString : null;
            if (string.IsNullOrWhiteSpace(pw)) { emptyPw++; continue; }
            if (LegacyPasswordMigrator.IsIdentityHash(pw)) { admHashed++; continue; }
            admPlain++;
            if (execute)
            {
                string hashed = adminHasher.HashPassword(new AdminUser(), pw);
                var filter = Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("_id", doc["_id"]);
                var update = Builders<MongoDB.Bson.BsonDocument>.Update.Set("Password", hashed);
                await adminsCol.UpdateOneAsync(filter, update);
                admMigrated++;
            }
        }

        Console.WriteLine(
            $"PasswordMigration(Database={dbName}, Execute={execute}) | " +
            $"Accounts(Scanned={accScanned}, Plaintext={accPlain}, AlreadyHashed={accHashed}, Migrated={accMigrated}) | " +
            $"Admins(Scanned={admScanned}, Plaintext={admPlain}, AlreadyHashed={admHashed}, Migrated={admMigrated}) | " +
            $"EmptyOrMissing={emptyPw}");

        if (execute)
        {
            await MongoIndexProvisioner.EnsureEmailHashIndexesAsync(database);
            Console.WriteLine($"IndexesProvisioned: {MongoIndexProvisioner.AccountsEmailHashIndexName}, {MongoIndexProvisioner.AdminUsersEmailHashIndexName}");
        }

        var accIndexes = await (await accountsCol.Indexes.ListAsync()).ToListAsync();
        var admIndexes = await (await adminsCol.Indexes.ListAsync()).ToListAsync();
        Console.WriteLine($"AccountsIndexes: {string.Join(", ", accIndexes.Select(i => i["name"].AsString))}");
        Console.WriteLine($"AdminUsersIndexes: {string.Join(", ", admIndexes.Select(i => i["name"].AsString))}");

        if (args.Contains("--inspect-admin-meta", StringComparer.Ordinal))
        {
            var enc = scope.ServiceProvider.GetRequiredService<IFieldEncryptionService>();
            var blind = scope.ServiceProvider.GetRequiredService<IBlindIndexService>();
            var groupMap = new Dictionary<string, string>(StringComparer.Ordinal);
            int nextGroup = 1;

            string ClassifyField(MongoDB.Bson.BsonDocument doc, string field, string aad)
            {
                if (!doc.Contains(field) || doc[field].IsBsonNull) return "Null";
                if (!doc[field].IsString) return $"NonString({doc[field].BsonType})";
                string val = doc[field].AsString;
                if (string.IsNullOrEmpty(val)) return "Empty";
                if (val.StartsWith("v1:", StringComparison.Ordinal))
                {
                    try { _ = enc.Decrypt(val, aad); return "EncryptedValid"; }
                    catch { return "EncryptedMalformed"; }
                }
                return "Plaintext";
            }

            string? ResolveNormalizedHash(MongoDB.Bson.BsonDocument doc)
            {
                if (!doc.Contains("Email") || !doc["Email"].IsString) return null;
                string raw = doc["Email"].AsString;
                string plain = raw.StartsWith("v1:", StringComparison.Ordinal)
                    ? enc.Decrypt(raw, "admin_users:AdminUser:Email")
                    : raw;
                return string.IsNullOrWhiteSpace(plain) ? null : blind.ComputeIndex(plain);
            }

            Console.WriteLine("=== admin_users non-sensitive metadata ===");
            foreach (var doc in await (await adminsCol.FindAsync(MongoDB.Bson.BsonDocument.Parse("{}"))).ToListAsync())
            {
                string id = doc.Contains("_id") ? doc["_id"].ToString() ?? "?" : "?";
                string role = doc.Contains("Role") && doc["Role"].IsString ? doc["Role"].AsString : "-";
                string status = doc.Contains("Status") && doc["Status"].IsString ? doc["Status"].AsString : "-";
                string created = doc.Contains("CreatedAt") ? doc["CreatedAt"].ToString() ?? "-" : "-";
                string emailState = ClassifyField(doc, "Email", "admin_users:AdminUser:Email");
                string nameState = ClassifyField(doc, "FullName", "admin_users:AdminUser:FullName");
                string pwState = !doc.Contains("Password") || doc["Password"].IsBsonNull || !doc["Password"].IsString
                    ? "Empty"
                    : LegacyPasswordMigrator.IsIdentityHash(doc["Password"].AsString) ? "IdentityHash" : "Plaintext";
                string storedHashState = !doc.Contains("EmailHash") || doc["EmailHash"].IsBsonNull || !doc["EmailHash"].IsString || string.IsNullOrWhiteSpace(doc["EmailHash"].AsString)
                    ? "Missing"
                    : (doc["EmailHash"].AsString.Length == 64 ? "Present64Hex" : $"PresentInvalidLen({doc["EmailHash"].AsString.Length})");

                string groupLabel = "None";
                string hashMatch = "N/A";
                if (emailState is "EncryptedValid" or "Plaintext")
                {
                    string? computed = ResolveNormalizedHash(doc);
                    if (computed != null)
                    {
                        if (!groupMap.TryGetValue(computed, out groupLabel!))
                        {
                            groupLabel = $"G{nextGroup++}";
                            groupMap[computed] = groupLabel;
                        }
                        if (storedHashState == "Present64Hex")
                        {
                            hashMatch = string.Equals(doc["EmailHash"].AsString, computed, StringComparison.OrdinalIgnoreCase)
                                ? "MatchesComputed"
                                : "Mismatch";
                        }
                        else
                        {
                            hashMatch = "Missing";
                        }
                    }
                }

                Console.WriteLine($"  Id={id} | Role={role} | Status={status} | CreatedAt={created} | Email={emailState} | FullName={nameState} | Password={pwState} | StoredEmailHash={storedHashState} | HashCheck={hashMatch} | EmailGroup={groupLabel}");
            }

            // Read-only Accounts EmailHash & Password summary
            int accMissingHash = 0, accHashMismatch = 0;
            var accHashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int accDupGroups = 0;
            var accEnc = scope.ServiceProvider.GetRequiredService<IFieldEncryptionService>();
            var accBlind = scope.ServiceProvider.GetRequiredService<IBlindIndexService>();
            foreach (var doc in await (await accountsCol.FindAsync(MongoDB.Bson.BsonDocument.Parse("{}"))).ToListAsync())
            {
                string? stored = doc.Contains("EmailHash") && doc["EmailHash"].IsString ? doc["EmailHash"].AsString : null;
                if (string.IsNullOrWhiteSpace(stored)) { accMissingHash++; continue; }
                if (!accHashSet.Add(stored)) accDupGroups++;
                if (doc.Contains("Email") && doc["Email"].IsString)
                {
                    string raw = doc["Email"].AsString;
                    string plain = raw.StartsWith("v1:", StringComparison.Ordinal)
                        ? accEnc.Decrypt(raw, "Accounts:Account:Email")
                        : raw;
                    if (!string.Equals(stored, accBlind.ComputeIndex(plain), StringComparison.OrdinalIgnoreCase))
                        accHashMismatch++;
                }
            }
            Console.WriteLine($"AccountsEmailHashCheck: Missing={accMissingHash}, Mismatch={accHashMismatch}, Duplicates={accDupGroups}");
        }

        if (args.Contains("--remove-dup-admin-3", StringComparer.Ordinal) && execute)
        {
            var enc = scope.ServiceProvider.GetRequiredService<IFieldEncryptionService>();
            var blind = scope.ServiceProvider.GetRequiredService<IBlindIndexService>();

            var doc1 = await (await adminsCol.FindAsync(Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("_id", 1))).FirstOrDefaultAsync();
            var doc3 = await (await adminsCol.FindAsync(Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("_id", 3))).FirstOrDefaultAsync();
            long beforeCount = await adminsCol.CountDocumentsAsync(MongoDB.Bson.BsonDocument.Parse("{}"));
            Console.WriteLine($"BeforeDelete: admin_users Count={beforeCount}");

            if (doc1 == null || doc3 == null)
            {
                Console.Error.WriteLine("Aborted: Id=1 or Id=3 not found.");
                Environment.ExitCode = 1;
                return;
            }

            string? hash1 = doc1.Contains("EmailHash") && doc1["EmailHash"].IsString ? doc1["EmailHash"].AsString : null;
            bool doc3MissingHash = !doc3.Contains("EmailHash") || doc3["EmailHash"].IsBsonNull || !doc3["EmailHash"].IsString || string.IsNullOrWhiteSpace(doc3["EmailHash"].AsString);
            bool doc3EmailPlain = doc3.Contains("Email") && doc3["Email"].IsString && !doc3["Email"].AsString.StartsWith("v1:", StringComparison.Ordinal);

            string? hash3Computed = doc3EmailPlain ? blind.ComputeIndex(doc3["Email"].AsString) : null;
            if (!doc3MissingHash || !doc3EmailPlain || string.IsNullOrWhiteSpace(hash1) || !string.Equals(hash1, hash3Computed, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine($"Aborted: safety precondition failed (MissingHash={doc3MissingHash}, EmailPlain={doc3EmailPlain}, HashMatchesId1={string.Equals(hash1, hash3Computed, StringComparison.OrdinalIgnoreCase)}).");
                Environment.ExitCode = 1;
                return;
            }

            // Check references to Id=3 across collections (numeric Admin/Author fields if present)
            var refFields = new[] { "AdminId", "AuthorId", "CreatedByAdminId", "ApprovedByAdminId", "ReviewedByAdminId" };
            long refCount = 0;
            foreach (var colName in new[] { "Accounts", "Stories", "articles" })
            {
                var col = database.GetCollection<MongoDB.Bson.BsonDocument>(colName);
                foreach (var rf in refFields)
                {
                    refCount += await col.CountDocumentsAsync(Builders<MongoDB.Bson.BsonDocument>.Filter.Eq(rf, 3));
                }
            }
            Console.WriteLine($"ReferenceCheck: CrossCollectionRefsToId3={refCount}");
            if (refCount > 0)
            {
                Console.Error.WriteLine("Aborted: Id=3 is referenced by another collection.");
                Environment.ExitCode = 1;
                return;
            }

            // Delete ONLY Id=3 where EmailHash is missing/null
            var deleteFilter = Builders<MongoDB.Bson.BsonDocument>.Filter.And(
                Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("_id", 3),
                Builders<MongoDB.Bson.BsonDocument>.Filter.Or(
                    Builders<MongoDB.Bson.BsonDocument>.Filter.Exists("EmailHash", false),
                    Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("EmailHash", MongoDB.Bson.BsonNull.Value),
                    Builders<MongoDB.Bson.BsonDocument>.Filter.Eq("EmailHash", "")));

            var delResult = await adminsCol.DeleteOneAsync(deleteFilter);
            long afterCount = await adminsCol.CountDocumentsAsync(MongoDB.Bson.BsonDocument.Parse("{}"));
            Console.WriteLine($"DeleteResult: DeletedCount={delResult.DeletedCount} | AfterDelete: admin_users Count={afterCount}");

            // Verify EF Core materialization of ALL remaining admin_users (zero PII printed)
            var efContext = scope.ServiceProvider.GetRequiredService<SuperKayyemDbContext>();
            var efAdmins = await efContext.AdminUsers.AsNoTracking().OrderBy(a => a.Id).ToListAsync();
            Console.WriteLine($"EfCoreMaterialization: PASS | Count={efAdmins.Count} | Ids=[{string.Join(",", efAdmins.Select(a => a.Id))}]");
            bool allHashed = efAdmins.All(a => LegacyPasswordMigrator.IsIdentityHash(a.Password));
            bool allValidHash = efAdmins.All(a => !string.IsNullOrWhiteSpace(a.EmailHash) && a.EmailHash.Length == 64);
            Console.WriteLine($"RemainingAdminCheck: AllPasswordsHashed={allHashed}, AllEmailHashValid64Hex={allValidHash}");

            // Verify EmailHash lookup via EF Core matches Id=1 (boolean only)
            var lookup1 = await efContext.AdminUsers.AsNoTracking().FirstOrDefaultAsync(a => a.EmailHash == hash1);
            Console.WriteLine($"AdminLookupByEmailHashCheck: Found={(lookup1 != null)}, MatchedId={lookup1?.Id}");
        }

        Environment.ExitCode = 0;
        return;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Closeout DB operation failed with {ex.GetType().Name}.");
        Environment.ExitCode = 1;
        return;
    }
}

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler(exceptionApp =>
    {
        exceptionApp.Run(async context =>
        {
            var feature = context.Features.Get<IExceptionHandlerPathFeature>();
            var logger = context.RequestServices.GetRequiredService<ILogger<Program>>();
            if (feature?.Error != null)
            {
                logger.LogError(feature.Error, "Unhandled exception on {Path}", feature.Path);
            }

            if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                context.Response.ContentType = "application/problem+json";
                await context.Response.WriteAsJsonAsync(new ProblemDetails
                {
                    Status = StatusCodes.Status500InternalServerError,
                    Title = "An unexpected error occurred.",
                    Detail = "Please try again later.",
                    Instance = context.Request.Path
                });
                return;
            }

            context.Response.Redirect("/Admin/Error");
        });
    });
    app.UseHsts();
    app.UseHttpsRedirection();
}

// Browser security headers (F-11 / F-13) & Performance middleware
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; " +
        "img-src 'self' data: blob: https://res.cloudinary.com https://images.unsplash.com; " +
        "script-src 'self' https://cdnjs.cloudflare.com https://cdn.jsdelivr.net; " +
        "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com https://cdnjs.cloudflare.com https://cdn.jsdelivr.net; " +
        "font-src 'self' data: https://fonts.gstatic.com https://cdnjs.cloudflare.com; " +
        "connect-src 'self' https://res.cloudinary.com; " +
        "worker-src 'self' blob: https://cdnjs.cloudflare.com https://cdn.jsdelivr.net; " +
        "frame-ancestors 'none'; " +
        "object-src 'none'; " +
        "base-uri 'self'";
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
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=AdminAuth}/{action=Login}/{id?}");

app.Run();
