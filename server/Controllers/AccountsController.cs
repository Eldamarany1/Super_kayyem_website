namespace SuperKayyem.Controllers;

using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SuperKayyem.Data;
using SuperKayyem.Models;
using SuperKayyem.Security;
using SuperKayyem.Security.Auth;
using SuperKayyem.Security.Files;
using SuperKayyem.Security.RateLimiting;
using Account = SuperKayyem.Models.Account;

/// <summary>
/// REST API controller for customer account operations (authentication, profile management, story ownership).
/// Exposed at /api/accounts for the React client.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class AccountsController : ControllerBase
{
    private readonly SuperKayyemDbContext _context;
    private readonly ILogger<AccountsController> _logger;
    private readonly Cloudinary _cloudinary;
    private readonly IBlindIndexService? _blindIndexService;
    private readonly IPasswordHasher<Account> _passwordHasher;
    private readonly ICustomerJwtTokenService? _jwtTokenService;
    private readonly IFileUploadValidator _fileUploadValidator;

    public AccountsController(
        SuperKayyemDbContext context,
        ILogger<AccountsController> logger,
        Cloudinary cloudinary,
        IBlindIndexService? blindIndexService = null,
        IPasswordHasher<Account>? passwordHasher = null,
        ICustomerJwtTokenService? jwtTokenService = null,
        IFileUploadValidator? fileUploadValidator = null)
    {
        _context = context;
        _logger = logger;
        _cloudinary = cloudinary;
        _blindIndexService = blindIndexService;
        _passwordHasher = passwordHasher ?? new PasswordHasher<Account>();
        _jwtTokenService = jwtTokenService;
        _fileUploadValidator = fileUploadValidator ?? new FileUploadValidator();
    }

    /// <summary>
    /// Registers a new customer account from the client-side multi-step registration flow.
    /// Supports Cloudinary profile picture upload and preset avatar selection.
    /// </summary>
    [HttpPost("register")]
    [EnableRateLimiting(AuthRateLimitOptions.RegisterPolicyName)]
    public async Task<IActionResult> Register(
        [FromForm] string firstName,
        [FromForm] string lastName,
        [FromForm] string email,
        [FromForm] string password,
        [FromForm] DateTime? dateOfBirth,
        [FromForm] string? gender,
        [FromForm] string? childrenJson,
        [FromForm] string? avatarUrl,
        IFormFile? avatarFile,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(lastName) ||
            string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return BadRequest(new { error = "جميع البيانات الأساسية مطلوبة (الاسم، البريد الإلكتروني، كلمة المرور)" });
        }

        var normalizedEmail = email.Trim().ToLowerInvariant();
        string? emailHash = _blindIndexService?.ComputeIndex(normalizedEmail);

        // Check if an account with this email already exists
        var emailExists = emailHash != null
            ? await _context.Accounts.AnyAsync(a => a.EmailHash == emailHash, ct)
            : await _context.Accounts.AnyAsync(a => a.Email.ToLower() == normalizedEmail, ct);
        if (emailExists)
        {
            return BadRequest(new { error = "هذا البريد الإلكتروني مسجل بالفعل. يرجى تسجيل الدخول أو استخدام بريد آخر." });
        }

        // Calculate next ID
        var anyAccounts = await _context.Accounts.AnyAsync(ct);
        int nextId = anyAccounts ? (await _context.Accounts.MaxAsync(a => a.Id, ct)) + 1 : 1;

        // Deserialize children if provided as JSON string
        var childrenList = new List<Child>();
        if (!string.IsNullOrWhiteSpace(childrenJson))
        {
            try
            {
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var parsed = JsonSerializer.Deserialize<List<Child>>(childrenJson, options);
                if (parsed != null)
                {
                    int childIdCounter = nextId * 100 + 1;
                    foreach (var child in parsed)
                    {
                        if (!string.IsNullOrWhiteSpace(child.Name))
                        {
                            child.Id = childIdCounter++;
                            childrenList.Add(child);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to parse children JSON in registration");
            }
        }

        string? finalProfilePictureUrl = null;

        // Upload custom avatar file to Cloudinary if provided
        if (avatarFile != null && avatarFile.Length > 0)
        {
            var fileCheck = _fileUploadValidator.ValidateImage(avatarFile);
            if (!fileCheck.IsValid)
            {
                return BadRequest(new { error = fileCheck.ErrorMessage });
            }

            using var stream = avatarFile.OpenReadStream();
            var uploadParams = new ImageUploadParams
            {
                File = new FileDescription(fileCheck.SafeFileName!, stream),
                Folder = "super_kayyem/avatars"
            };

            var uploadResult = await _cloudinary.UploadAsync(uploadParams);
            finalProfilePictureUrl = uploadResult.SecureUrl.ToString();
        }
        else if (!string.IsNullOrWhiteSpace(avatarUrl))
        {
            finalProfilePictureUrl = avatarUrl.Trim();
        }

        var newAccount = new Account
        {
            Id = nextId,
            FirstName = firstName.Trim(),
            LastName = lastName.Trim(),
            Email = normalizedEmail,
            EmailHash = emailHash ?? string.Empty,
            Password = string.Empty,
            DateOfBirth = dateOfBirth ?? DateTime.UtcNow.AddYears(-30),
            Gender = string.IsNullOrWhiteSpace(gender) ? "ذكر" : gender.Trim(),
            ProfilePictureUrl = finalProfilePictureUrl,
            OwnedStoryIds = [1, 2, 3], // Grant default access to first 3 stories upon signup
            Children = childrenList,
            CreatedAt = DateTime.UtcNow
        };
        newAccount.Password = _passwordHasher.HashPassword(newAccount, password);

        if (_jwtTokenService == null)
        {
            throw new InvalidOperationException("Customer JWT token service is not configured.");
        }

        await _context.Accounts.AddAsync(newAccount, ct);
        await _context.SaveChangesAsync(ct);

        string token = _jwtTokenService.CreateToken(newAccount);
        _logger.LogInformation("New account registered via API (ID: {Id})", newAccount.Id);

        return Ok(new
        {
            success = true,
            message = "تم إنشاء الحساب بنجاح",
            token,
            account = AccountResponseDto.FromAccount(newAccount, token)
        });
    }

    /// <summary>
    /// Authenticates a customer by email and password.
    /// Auto-seeds sample accounts if the database is currently empty.
    /// </summary>
    [HttpPost("login")]
    [EnableRateLimiting(AuthRateLimitOptions.LoginPolicyName)]
    public async Task<IActionResult> Login([FromBody] LoginDto loginDto, CancellationToken ct = default)
    {
        if (loginDto == null || string.IsNullOrWhiteSpace(loginDto.Email) || string.IsNullOrWhiteSpace(loginDto.Password))
        {
            return BadRequest(new { error = "البريد الإلكتروني وكلمة المرور مطلوبان" });
        }

        var normalizedEmail = loginDto.Email.Trim().ToLowerInvariant();
        string? emailHash = _blindIndexService?.ComputeIndex(normalizedEmail);

        // Check if database needs initial seeding
        var any = await _context.Accounts.AnyAsync(ct);
        if (!any)
        {
            _logger.LogInformation("Database empty on login: seeding accounts from AccountSeedData");
            await _context.Accounts.AddRangeAsync(AccountSeedData.Accounts, ct);
            await _context.SaveChangesAsync(ct);
        }

        var account = emailHash != null
            ? await _context.Accounts.FirstOrDefaultAsync(a => a.EmailHash == emailHash, ct)
            : await _context.Accounts.FirstOrDefaultAsync(a => a.Email.ToLower() == normalizedEmail, ct);

        if (account == null)
        {
            _logger.LogWarning("SecurityEvent: CustomerLoginFailed (account not found).");
            return Unauthorized(new { error = "البريد الإلكتروني أو كلمة المرور غير صحيحة" });
        }

        PasswordVerificationResult verificationResult;
        try
        {
            verificationResult = _passwordHasher.VerifyHashedPassword(account, account.Password, loginDto.Password);
        }
        catch (FormatException)
        {
            verificationResult = PasswordVerificationResult.Failed;
        }
        if (verificationResult == PasswordVerificationResult.Failed)
        {
            _logger.LogWarning("SecurityEvent: CustomerLoginFailed (invalid password) for account {AccountId}.", account.Id);
            return Unauthorized(new { error = "البريد الإلكتروني أو كلمة المرور غير صحيحة" });
        }

        bool needsSave = false;
        if (verificationResult == PasswordVerificationResult.SuccessRehashNeeded)
        {
            account.Password = _passwordHasher.HashPassword(account, loginDto.Password);
            needsSave = true;
        }

        // Ensure OwnedStoryIds is initialized
        if (account.OwnedStoryIds == null || !account.OwnedStoryIds.Any())
        {
            account.OwnedStoryIds = [1, 2, 3];
            needsSave = true;
        }

        if (needsSave)
        {
            await _context.SaveChangesAsync(ct);
        }

        if (_jwtTokenService == null)
        {
            throw new InvalidOperationException("Customer JWT token service is not configured.");
        }

        string token = _jwtTokenService.CreateToken(account);
        _logger.LogInformation("Customer logged in (ID: {Id})", account.Id);

        return Ok(AccountResponseDto.FromAccount(account, token));
    }

    /// <summary>
    /// Fetches the current customer account details by ID to keep the client session fresh with DB changes.
    /// </summary>
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct = default)
    {
        if (!IsAuthorizedOwner(id))
        {
            return Forbid();
        }

        var account = await _context.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account == null)
        {
            return NotFound(new { error = "الحساب غير موجود" });
        }

        return Ok(AccountResponseDto.FromAccount(account));
    }

    /// <summary>
    /// Updates customer account profile information from the client-side profile editor.
    /// Supports updating personal details, children list, and changing profile picture via Cloudinary.
    /// </summary>
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [HttpPut("{id}")]
    public async Task<IActionResult> UpdateProfile(
        int id,
        [FromForm] string? firstName,
        [FromForm] string? lastName,
        [FromForm] string? email,
        [FromForm] DateTime? dateOfBirth,
        [FromForm] string? gender,
        [FromForm] string? childrenJson,
        [FromForm] string? avatarUrl,
        IFormFile? avatarFile,
        CancellationToken ct = default)
    {
        if (!IsAuthorizedOwner(id))
        {
            return Forbid();
        }

        var existing = await _context.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (existing == null)
        {
            return NotFound(new { error = "الحساب غير موجود" });
        }

        if (!string.IsNullOrWhiteSpace(firstName)) existing.FirstName = firstName.Trim();
        if (!string.IsNullOrWhiteSpace(lastName)) existing.LastName = lastName.Trim();
        if (!string.IsNullOrWhiteSpace(email))
        {
            var normalizedEmail = email.Trim().ToLowerInvariant();
            string? emailHash = _blindIndexService?.ComputeIndex(normalizedEmail);
            var emailTaken = emailHash != null
                ? await _context.Accounts.AnyAsync(a => a.Id != id && a.EmailHash == emailHash, ct)
                : await _context.Accounts.AnyAsync(a => a.Id != id && a.Email.ToLower() == normalizedEmail, ct);
            if (emailTaken)
            {
                return Conflict(new { error = "هذا البريد الإلكتروني مسجل بالفعل." });
            }

            existing.Email = normalizedEmail;
            if (emailHash != null)
            {
                existing.EmailHash = emailHash;
            }
        }
        if (dateOfBirth.HasValue) existing.DateOfBirth = dateOfBirth.Value;
        if (!string.IsNullOrWhiteSpace(gender)) existing.Gender = gender.Trim();

        // Upload new profile picture if provided
        if (avatarFile != null && avatarFile.Length > 0)
        {
            var fileCheck = _fileUploadValidator.ValidateImage(avatarFile);
            if (!fileCheck.IsValid)
            {
                return BadRequest(new { error = fileCheck.ErrorMessage });
            }

            using var stream = avatarFile.OpenReadStream();
            var uploadParams = new ImageUploadParams
            {
                File = new FileDescription(fileCheck.SafeFileName!, stream),
                Folder = "super_kayyem/avatars"
            };

            var uploadResult = await _cloudinary.UploadAsync(uploadParams);
            existing.ProfilePictureUrl = uploadResult.SecureUrl.ToString();
        }
        else if (!string.IsNullOrWhiteSpace(avatarUrl))
        {
            existing.ProfilePictureUrl = avatarUrl.Trim();
        }

        // Update children list if provided
        if (!string.IsNullOrWhiteSpace(childrenJson))
        {
            try
            {
                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var parsed = JsonSerializer.Deserialize<List<Child>>(childrenJson, options);
                if (parsed != null)
                {
                    existing.Children.Clear();
                    int childIdCounter = id * 100 + 1;
                    foreach (var child in parsed)
                    {
                        if (!string.IsNullOrWhiteSpace(child.Name))
                        {
                            child.Id = child.Id > 0 ? child.Id : childIdCounter++;
                            existing.Children.Add(child);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to parse children JSON in profile update");
            }
        }

        existing.IsUpdated = true;
        existing.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync(ct);
        _logger.LogInformation("Profile updated via API for ID {Id}", id);

        return Ok(AccountResponseDto.FromAccount(existing));
    }

    /// <summary>
    /// Adds a free story to the user's owned stories list ("Add to My Library").
    /// Paid stories cannot be self-granted without payment/entitlement.
    /// </summary>
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [HttpPost("{id}/own-story/{storyId}")]
    public async Task<IActionResult> OwnStory(int id, int storyId, CancellationToken ct = default)
    {
        if (!IsAuthorizedOwner(id))
        {
            return Forbid();
        }

        var account = await _context.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account == null)
        {
            return NotFound(new { error = "الحساب غير موجود" });
        }

        var story = await _context.Stories.AsNoTracking().FirstOrDefaultAsync(s => s.Id == storyId, ct);
        if (story == null)
        {
            return NotFound(new { error = "القصة غير موجودة" });
        }

        if (story.Price > 0)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                error = "لا يمكن إضافة قصة مدفوعة بدون إتمام الدفع"
            });
        }

        account.OwnedStoryIds ??= [];
        if (!account.OwnedStoryIds.Contains(storyId))
        {
            account.OwnedStoryIds.Add(storyId);
            account.IsUpdated = true;
            account.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync(ct);
            _logger.LogInformation("Story {StoryId} added to owned list for user {Id}", storyId, id);
        }

        return Ok(new
        {
            success = true,
            ownedStoryIds = account.OwnedStoryIds,
            message = "تمت إضافة القصة إلى مكتبتك بنجاح"
        });
    }

    private bool IsAuthorizedOwner(int routeAccountId)
    {
        string? subValue = User.FindFirstValue(JwtRegisteredClaimNames.Sub)
            ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(subValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tokenAccountId)
            && tokenAccountId > 0
            && tokenAccountId == routeAccountId;
    }
}

public class LoginDto
{
    public string Email { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

public sealed class AccountResponseDto
{
    public int Id { get; init; }
    public string FirstName { get; init; } = string.Empty;
    public string LastName { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public DateTime DateOfBirth { get; init; }
    public string Gender { get; init; } = string.Empty;
    public string? ProfilePictureUrl { get; init; }
    public List<int> OwnedStoryIds { get; init; } = [];
    public List<Child> Children { get; init; } = [];
    public List<StoryPurchaseRecord> PurchasedStories { get; init; } = [];
    public string? Token { get; init; }

    public static AccountResponseDto FromAccount(Account account, string? token = null) => new()
    {
        Id = account.Id,
        FirstName = account.FirstName,
        LastName = account.LastName,
        Email = account.Email,
        DateOfBirth = account.DateOfBirth,
        Gender = account.Gender,
        ProfilePictureUrl = account.ProfilePictureUrl,
        OwnedStoryIds = account.OwnedStoryIds ?? [],
        Children = account.Children ?? [],
        PurchasedStories = account.PurchasedStories ?? [],
        Token = token
    };
}
