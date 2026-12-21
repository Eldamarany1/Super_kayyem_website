namespace SuperKayyem.Controllers;

using System.Security.Claims;
using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using SuperKayyem.Data;
using SuperKayyem.Models;
using SuperKayyem.Security.Files;
using SuperKayyem.Security.Pdf;

public class StoriesController : Controller
{
    private readonly SuperKayyemDbContext _context;
    private readonly ILogger<StoriesController> _logger;
    private readonly Cloudinary _cloudinary;
    private readonly IStoryPdfService? _storyPdfService;
    private readonly IFileUploadValidator _fileUploadValidator;

    public StoriesController(
        SuperKayyemDbContext context,
        ILogger<StoriesController> logger,
        Cloudinary cloudinary,
        IStoryPdfService? storyPdfService = null,
        IFileUploadValidator? fileUploadValidator = null)
    {
        _context = context;
        _logger = logger;
        _cloudinary = cloudinary;
        _storyPdfService = storyPdfService;
        _fileUploadValidator = fileUploadValidator ?? new FileUploadValidator();
    }

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (User.IsInRole("SuperAdmin"))
        {
            try
            {
                ViewBag.PendingRequestsCount = await _context.AdminUsers.CountAsync(u => u.Status == "Pending");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to query pending admin requests count.");
            }
        }
        await base.OnActionExecutionAsync(context, next);
    }

    // ============================================================
    // Public REST API Endpoints (For React Client & Mobile)
    // ============================================================

    // GET: /api/stories
    [AllowAnonymous]
    [HttpGet("/api/stories")]
    public async Task<ActionResult<IEnumerable<Story>>> GetAll(CancellationToken ct = default)
    {
        _logger.LogInformation("Fetching all stories");
        var stories = await _context.Stories.ToListAsync(ct);

        if (!stories.Any())
        {
            _logger.LogInformation("Database is empty. Seeding initial stories from SeedData");
            var seedStories = SeedData.GetStories();
            await _context.Stories.AddRangeAsync(seedStories, ct);
            await _context.SaveChangesAsync(ct);
            stories = seedStories;
        }

        bool needsUpdate = false;
        foreach (var s in stories)
        {
            if (!s.TargetAge.HasValue)
            {
                s.TargetAge = s.Id switch
                {
                    1 => 6,
                    2 => 4,
                    3 => 8,
                    4 => 6,
                    5 => 4,
                    6 => 8,
                    7 => 8,
                    8 => 7,
                    _ => 6
                };
                needsUpdate = true;
            }
        }
        if (needsUpdate)
        {
            await _context.SaveChangesAsync(ct);
        }

        return Ok(stories.Select(ToPublicStoryDto).ToList());
    }

    // GET: /api/stories/{id}
    [AllowAnonymous]
    [HttpGet("/api/stories/{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct = default)
    {
        _logger.LogInformation("Fetching story with ID: {Id}", id);
        var story = await _context.Stories.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (story == null)
        {
            _logger.LogWarning("Story with ID {Id} not found", id);
            return NotFound(new { error = "Story not found" });
        }

        return Ok(ToPublicStoryDto(story));
    }

    // GET: /api/stories/{id}/pdf
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme + ",AdminCookie")]
    [HttpGet("/api/stories/{id:int}/pdf")]
    public async Task<IActionResult> GetStoryPdf(int id, CancellationToken ct = default)
    {
        var story = await _context.Stories
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == id, ct);

        if (story == null || string.IsNullOrWhiteSpace(story.PdfUrl))
        {
            return NotFound(new { error = "PDF not found for this story" });
        }

        bool isAdmin = User.IsInRole("SuperAdmin") || User.IsInRole("Admin");
        if (!isAdmin && story.Price > 0)
        {
            string? subClaim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            if (!int.TryParse(subClaim, out int accountId) || accountId <= 0)
            {
                return Forbid();
            }

            var account = await _context.Accounts
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == accountId, ct);

            if (account == null || account.OwnedStoryIds == null || !account.OwnedStoryIds.Contains(id))
            {
                return Forbid();
            }
        }

        if (_storyPdfService == null)
        {
            _logger.LogError("IStoryPdfService is not registered; refusing PDF download for story {StoryId}", id);
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = "PDF service is unavailable" });
        }

        StoryPdfFetchResult fetchResult = await _storyPdfService.FetchPdfAsync(story.PdfUrl, ct);
        if (!fetchResult.Success || fetchResult.Content == null)
        {
            return StatusCode(fetchResult.StatusCode, new { error = fetchResult.ErrorMessage ?? "Could not stream PDF file" });
        }

        Response.Headers["Content-Disposition"] = $"inline; filename=\"story-{id}.pdf\"";
        return File(fetchResult.Content, "application/pdf");
    }

    // POST: /api/stories
    [Authorize(AuthenticationSchemes = "AdminCookie", Roles = "SuperAdmin,Admin")]
    [IgnoreAntiforgeryToken]
    [HttpPost("/api/stories")]
    public async Task<IActionResult> Add([FromForm] StoryInputDto input, IFormFile? pdfFile, IFormFile? imageFile, CancellationToken ct = default)
    {
        if (input == null || string.IsNullOrWhiteSpace(input.Title))
        {
            return BadRequest(new { error = "Invalid story data" });
        }

        bool hasStories = await _context.Stories.AnyAsync(ct);
        int nextId = hasStories ? (await _context.Stories.MaxAsync(s => s.Id, ct)) + 1 : 1;

        var story = new Story
        {
            Id = nextId,
            Title = input.Title.Trim(),
            Slug = !string.IsNullOrWhiteSpace(input.Slug)
                ? input.Slug.Trim()
                : input.Title.Replace(' ', '-').ToLowerInvariant(),
            Category = input.Category?.Trim() ?? string.Empty,
            ValueLearned = input.ValueLearned?.Trim() ?? string.Empty,
            TargetAge = input.TargetAge,
            TargetAgeGroup = input.TargetAgeGroup,
            Description = input.Description ?? string.Empty,
            IsFree = input.IsFree,
            Price = input.IsFree ? 0m : input.Price,
            CoverImage = input.CoverImage ?? string.Empty,
            CoverImageUrl = input.CoverImageUrl ?? string.Empty,
            PageCount = input.PageCount,
            Pages = input.Pages ?? [],
            Ratings = [],
            IsDeleted = false,
            IsUpdated = false,
            UpdatedAt = null,
            CreatedAt = DateTime.UtcNow,
            Rating = null
        };

        if (imageFile != null && imageFile.Length > 0)
        {
            var imgCheck = _fileUploadValidator.ValidateImage(imageFile);
            if (!imgCheck.IsValid) return BadRequest(new { error = imgCheck.ErrorMessage });

            using var stream = imageFile.OpenReadStream();
            var uploadParams = new ImageUploadParams
            {
                File = new FileDescription(imgCheck.SafeFileName!, stream),
                Folder = "super_kayyem/covers"
            };

            var uploadResult = await _cloudinary.UploadAsync(uploadParams);
            story.CoverImage = uploadResult.SecureUrl.ToString();
        }

        if (pdfFile != null && pdfFile.Length > 0)
        {
            var pdfCheck = _fileUploadValidator.ValidatePdf(pdfFile);
            if (!pdfCheck.IsValid) return BadRequest(new { error = pdfCheck.ErrorMessage });

            using var pdfStream = pdfFile.OpenReadStream();
            var rawParams = new RawUploadParams
            {
                File = new FileDescription(pdfCheck.SafeFileName!, pdfStream),
                Folder = "super_kayyem/pdfs",
                PublicId = pdfCheck.SafeFileName!
            };

            var pdfResult = await _cloudinary.UploadAsync(rawParams);
            if (pdfResult.SecureUrl != null)
            {
                story.PdfUrl = pdfResult.SecureUrl.ToString();
            }
        }

        await _context.Stories.AddAsync(story, ct);
        await _context.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(GetById), new { id = story.Id }, story);
    }

    // PUT: /api/stories/{id}
    [Authorize(AuthenticationSchemes = "AdminCookie", Roles = "SuperAdmin,Admin")]
    [IgnoreAntiforgeryToken]
    [HttpPut("/api/stories/{id:int}")]
    public async Task<IActionResult> ApiEdit(int id, [FromForm] StoryInputDto story, IFormFile? imageFile, IFormFile? pdfFile, CancellationToken ct = default)
    {
        if (story == null || id <= 0)
        {
            return BadRequest(new { error = "Invalid story data" });
        }

        var existing = await _context.Stories.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (existing == null)
        {
            return NotFound(new { error = "Story not found" });
        }

        existing.Title = story.Title;
        existing.Slug = string.IsNullOrWhiteSpace(story.Slug) ? existing.Slug : story.Slug;
        existing.Category = story.Category;
        existing.TargetAge = story.TargetAge;
        existing.Description = story.Description;
        existing.IsFree = story.IsFree;
        existing.Price = story.IsFree ? 0m : story.Price;
        existing.PageCount = story.PageCount;

        if (imageFile != null && imageFile.Length > 0)
        {
            var imgCheck = _fileUploadValidator.ValidateImage(imageFile);
            if (!imgCheck.IsValid) return BadRequest(new { error = imgCheck.ErrorMessage });

            using var stream = imageFile.OpenReadStream();
            var uploadParams = new ImageUploadParams
            {
                File = new FileDescription(imgCheck.SafeFileName!, stream),
                Folder = "super_kayyem/covers"
            };
            var uploadResult = await _cloudinary.UploadAsync(uploadParams);
            existing.CoverImage = uploadResult.SecureUrl.ToString();
        }

        if (pdfFile != null && pdfFile.Length > 0)
        {
            var pdfCheck = _fileUploadValidator.ValidatePdf(pdfFile);
            if (!pdfCheck.IsValid) return BadRequest(new { error = pdfCheck.ErrorMessage });

            using var pdfStream = pdfFile.OpenReadStream();
            var rawParams = new RawUploadParams
            {
                File = new FileDescription(pdfCheck.SafeFileName!, pdfStream),
                Folder = "super_kayyem/pdfs",
                PublicId = pdfCheck.SafeFileName!
            };
            var pdfResult = await _cloudinary.UploadAsync(rawParams);
            if (pdfResult.SecureUrl != null)
            {
                existing.PdfUrl = pdfResult.SecureUrl.ToString();
            }
        }

        if (story.Pages != null)
        {
            existing.Pages = story.Pages;
        }

        existing.IsUpdated = true;
        existing.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync(ct);
        return Ok(existing);
    }

    // DELETE: /api/stories/{id}
    [Authorize(AuthenticationSchemes = "AdminCookie", Roles = "SuperAdmin,Admin")]
    [IgnoreAntiforgeryToken]
    [HttpDelete("/api/stories/{id:int}")]
    public async Task<IActionResult> ApiDelete(int id, CancellationToken ct = default)
    {
        var story = await _context.Stories.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (story == null)
        {
            return NotFound(new { error = "Story not found" });
        }

        _context.Stories.Remove(story);
        await _context.SaveChangesAsync(ct);
        return Ok(new { message = "Story deleted successfully" });
    }

    // POST: /api/stories/{id}/rate
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [IgnoreAntiforgeryToken]
    [HttpPost("/api/stories/{id:int}/rate")]
    public async Task<IActionResult> RateStory(int id, [FromBody] RateStoryDto? dto, CancellationToken ct = default)
    {
        if (dto == null)
        {
            return BadRequest(new { error = "بيانات التقييم غير صالحة" });
        }

        string? subValue = User.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)
            ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(subValue, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int authenticatedAccountId) || authenticatedAccountId <= 0)
        {
            return Forbid();
        }

        double score = dto.Score ?? dto.Rating ?? 0;
        if (score < 1 || score > 5)
        {
            return BadRequest(new { error = "التقييم يجب أن يكون بين 1 و 5 نجوم" });
        }

        var story = await _context.Stories.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (story == null)
        {
            return NotFound(new { error = "القصة غير موجودة" });
        }

        string accountName = dto.AccountName?.Trim() ?? "";
        var account = await _context.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == authenticatedAccountId, ct);
        if (account != null && string.IsNullOrWhiteSpace(accountName))
        {
            accountName = $"{account.FirstName} {account.LastName}".Trim();
        }

        if (string.IsNullOrWhiteSpace(accountName))
        {
            accountName = "قارئ سوبر قيم";
        }

        story.Ratings ??= [];
        var existingRating = story.Ratings.FirstOrDefault(r => r.AccountId == authenticatedAccountId);

        if (existingRating != null)
        {
            existingRating.Score = score;
            existingRating.AccountName = accountName;
            existingRating.CreatedAt = DateTime.UtcNow;
        }
        else
        {
            story.Ratings.Add(new StoryRating
            {
                AccountId = authenticatedAccountId,
                AccountName = accountName,
                Score = score,
                CreatedAt = DateTime.UtcNow
            });
        }

        story.Rating = Math.Round(story.Ratings.Average(r => r.Score), 1);
        story.IsUpdated = true;
        story.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync(ct);
        _logger.LogInformation("Story {StoryId} rated with score {Score} by account {AccountId}", id, score, authenticatedAccountId);

        return Ok(new
        {
            success = true,
            message = "تم تسجيل تقييمك بنجاح! ⭐",
            rating = story.Rating,
            ratingsCount = story.Ratings.Count,
            userScore = score
        });
    }

    // ============================================================
    // Admin Razor Views CRUD Operations
    // ============================================================

    // GET: /Stories or /Stories/Index
    [Authorize(Roles = "SuperAdmin,Admin", AuthenticationSchemes = "AdminCookie")]
    [HttpGet("/Stories")]
    [HttpGet("/Stories/Index")]
    public async Task<IActionResult> Index(string? search = null, string? category = null, CancellationToken ct = default)
    {
        var query = _context.Stories.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            query = query.Where(st => st.Title.Contains(s) || st.Description.Contains(s));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            query = query.Where(st => st.Category == category);
        }

        var stories = await query.ToListAsync(ct);

        if (!stories.Any() && string.IsNullOrWhiteSpace(search) && string.IsNullOrWhiteSpace(category))
        {
            var seedStories = SeedData.GetStories();
            await _context.Stories.AddRangeAsync(seedStories, ct);
            await _context.SaveChangesAsync(ct);
            stories = seedStories;
        }

        ViewBag.Search = search;
        ViewBag.Category = category;
        return View(stories);
    }

    // GET: /Stories/Details/{id}
    [Authorize(Roles = "SuperAdmin,Admin", AuthenticationSchemes = "AdminCookie")]
    [HttpGet("/Stories/Details/{id:int}")]
    public async Task<IActionResult> Details(int id, CancellationToken ct = default)
    {
        var story = await _context.Stories.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (story == null)
        {
            return NotFound();
        }
        return View(story);
    }

    private static List<StoryPageItem> ExtractPagesFromForm(HttpRequest request)
    {
        var extracted = new List<StoryPageItem>();
        if (!request.HasFormContentType)
        {
            return extracted;
        }

        int index = 0;
        while (request.Form.ContainsKey($"Pages[{index}].Content") || request.Form.ContainsKey($"Pages[{index}].PageNum"))
        {
            var content = request.Form[$"Pages[{index}].Content"].ToString();
            var headline = request.Form[$"Pages[{index}].Headline"].ToString();
            var separatorStr = request.Form[$"Pages[{index}].HasSeparator"].ToString();
            var illUrl = request.Form[$"Pages[{index}].IllustrationUrl"].ToString();

            bool hasSeparator = bool.TryParse(separatorStr, out bool sep) && sep;
            if (!hasSeparator && separatorStr.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                hasSeparator = true;
            }

            if (!string.IsNullOrWhiteSpace(content))
            {
                extracted.Add(new StoryPageItem
                {
                    PageNum = index + 1,
                    Headline = string.IsNullOrWhiteSpace(headline) ? null : headline.Trim(),
                    HasSeparator = hasSeparator,
                    Content = content.Trim(),
                    IllustrationUrl = string.IsNullOrWhiteSpace(illUrl) ? null : illUrl.Trim()
                });
            }
            index++;
        }

        return extracted;
    }

    // GET: /Stories/Create
    [Authorize(Roles = "SuperAdmin,Admin", AuthenticationSchemes = "AdminCookie")]
    [HttpGet("/Stories/Create")]
    public IActionResult Create()
    {
        return View(new Story());
    }

    // POST: /Stories/Create
    [Authorize(Roles = "SuperAdmin,Admin", AuthenticationSchemes = "AdminCookie")]
    [HttpPost("/Stories/Create")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        [Bind("Title,Slug,Category,ValueLearned,TargetAge,TargetAgeGroup,Description,Price,CoverImage,CoverImageUrl,PageCount,Pages")] Story story,
        string? contentMode = null,
        IFormFile? imageFile = null,
        IFormFile? pdfFile = null,
        List<IFormFile>? pageImages = null,
        List<StoryPageItem>? pages = null,
        CancellationToken ct = default)
    {
        contentMode = contentMode?.Trim().ToLowerInvariant() ?? "";

        if (string.IsNullOrWhiteSpace(contentMode))
        {
            ModelState.AddModelError("ContentMode", "طريقة إدخال محتوى القصة إجبارية. يرجى الاختيار بين رفع PDF أو كتابة الصفحات عبر المحرر.");
        }
        else if (contentMode == "pdf")
        {
            ModelState.Remove(nameof(story.Pages));
            foreach (var key in ModelState.Keys.Where(k => k.StartsWith("Pages")).ToList())
            {
                ModelState.Remove(key);
            }

            if (pdfFile == null || pdfFile.Length == 0)
            {
                ModelState.AddModelError("PdfFile", "يرجى اختيار ملف PDF صالح للقصة.");
            }
        }
        else if (contentMode == "editor")
        {
            ModelState.Remove("PdfFile");
            ModelState.Remove(nameof(story.PdfUrl));

            if (story.Pages == null || story.Pages.Count == 0)
            {
                if (pages != null && pages.Count > 0)
                {
                    story.Pages = pages;
                }
                else
                {
                    story.Pages = ExtractPagesFromForm(Request);
                }
            }

            story.Pages = story.Pages?.Where(p => !string.IsNullOrWhiteSpace(p.Content)).ToList() ?? [];
            if (!story.Pages.Any())
            {
                ModelState.AddModelError("Pages", "يجب إضافة صفحة واحدة على الأقل تحتوي على نص في محرر الصفحات.");
            }
            else
            {
                ModelState.Remove("Pages");
                for (int i = 0; i < story.Pages.Count; i++)
                {
                    var p = story.Pages[i];
                    bool hasImage = !string.IsNullOrWhiteSpace(p.IllustrationUrl);
                    if (Request.HasFormContentType && Request.Form.Files.Count > 0)
                    {
                        var f = Request.Form.Files[$"pageImage_{i}"] ?? Request.Form.Files.FirstOrDefault(file => file.Name == $"pageImage_{i}");
                        if (f != null && f.Length > 0) hasImage = true;
                    }
                    if (hasImage && p.Content?.Length > 160)
                    {
                        ModelState.AddModelError($"Pages[{i}].Content", $"تجاوز نص الصفحة {i + 1} الحد الأقصى المسموح به (160 حرف) للصفحات التي تحتوي على صورة.");
                    }
                }
            }
        }
        else
        {
            ModelState.AddModelError("ContentMode", "طريقة إدخال غير صالحة.");
        }

        if (story.IsFree)
        {
            story.Price = 0m;
            ModelState.Remove(nameof(story.Price));
        }

        if (ModelState.ContainsKey(nameof(story.CoverImage)))
        {
            ModelState.Remove(nameof(story.CoverImage));
        }

        if (!ModelState.IsValid)
        {
            ViewBag.ContentMode = contentMode;
            return View(story);
        }

        bool anyStories = await _context.Stories.AnyAsync(ct);
        int nextId = anyStories ? (await _context.Stories.MaxAsync(s => s.Id, ct)) + 1 : 1;
        story.Id = nextId;

        if (string.IsNullOrWhiteSpace(story.Slug))
        {
            story.Slug = !string.IsNullOrWhiteSpace(story.Title)
                ? story.Title.Replace(' ', '-').ToLowerInvariant()
                : $"story-{nextId}";
        }

        story.CreatedAt = DateTime.UtcNow;
        story.Rating = null;

        // Cover image upload
        if (imageFile != null && imageFile.Length > 0)
        {
            var imgCheck = _fileUploadValidator.ValidateImage(imageFile);
            if (!imgCheck.IsValid)
            {
                ModelState.AddModelError("imageFile", imgCheck.ErrorMessage ?? "ملف الصورة غير صالح.");
                return View(story);
            }

            try
            {
                using var stream = imageFile.OpenReadStream();
                var safeCoverId = $"cover_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}_{Guid.NewGuid().ToString("N")[..8]}";
                var uploadParams = new ImageUploadParams
                {
                    File = new FileDescription(imgCheck.SafeFileName!, stream),
                    Folder = "super_kayyem/covers",
                    PublicId = safeCoverId
                };
                var uploadResult = await _cloudinary.UploadAsync(uploadParams);
                if (uploadResult?.SecureUrl != null)
                {
                    story.CoverImage = uploadResult.SecureUrl.ToString();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to upload cover image for story: {Title}", story.Title);
            }
        }

        if (string.IsNullOrWhiteSpace(story.CoverImage))
        {
            story.CoverImage = "/images/covers/story1.svg";
        }

        // Mode handling
        if (contentMode == "pdf" && pdfFile != null && pdfFile.Length > 0)
        {
            var pdfCheck = _fileUploadValidator.ValidatePdf(pdfFile);
            if (!pdfCheck.IsValid)
            {
                ModelState.AddModelError("pdfFile", pdfCheck.ErrorMessage ?? "ملف PDF غير صالح.");
                return View(story);
            }

            try
            {
                using var pdfStream = pdfFile.OpenReadStream();
                var safePublicId = $"pdf_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}_{Guid.NewGuid().ToString("N")[..8]}";
                var rawParams = new RawUploadParams
                {
                    File = new FileDescription(pdfCheck.SafeFileName!, pdfStream),
                    Folder = "super_kayyem/pdfs",
                    PublicId = $"{safePublicId}.pdf"
                };
                var pdfResult = await _cloudinary.UploadAsync(rawParams);
                if (pdfResult?.SecureUrl != null)
                {
                    story.PdfUrl = pdfResult.SecureUrl.ToString();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to upload PDF file for story: {Title}", story.Title);
            }
            story.Pages = [];
            story.PageCount = story.PageCount > 0 ? story.PageCount : 10;
        }
        else if (contentMode == "editor")
        {
            story.PdfUrl = null;
            story.Pages ??= [];

            for (int i = 0; i < story.Pages.Count; i++)
            {
                var page = story.Pages[i];
                page.PageNum = i + 1;

                IFormFile? file = null;
                if (Request.HasFormContentType && Request.Form.Files.Count > 0)
                {
                    file = Request.Form.Files[$"pageImage_{i}"]
                           ?? Request.Form.Files.FirstOrDefault(f => f.Name == $"pageImage_{i}");
                }
                if (file == null && pageImages != null && i < pageImages.Count && pageImages[i]?.Length > 0)
                {
                    file = pageImages[i];
                }

                if (file != null && file.Length > 0)
                {
                    var pageImgCheck = _fileUploadValidator.ValidateImage(file);
                    if (!pageImgCheck.IsValid)
                    {
                        ModelState.AddModelError($"pageImage_{i}", pageImgCheck.ErrorMessage ?? "ملف صورة الصفحة غير صالح.");
                        return View(story);
                    }

                    try
                    {
                        using var stream = file.OpenReadStream();
                        var safeImgId = $"page_{i + 1}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}_{Guid.NewGuid().ToString("N")[..8]}";
                        var uploadParams = new ImageUploadParams
                        {
                            File = new FileDescription(pageImgCheck.SafeFileName!, stream),
                            Folder = "super_kayyem/story_pages",
                            PublicId = safeImgId
                        };
                        var uploadResult = await _cloudinary.UploadAsync(uploadParams);
                        if (uploadResult?.SecureUrl != null)
                        {
                            page.IllustrationUrl = uploadResult.SecureUrl.ToString();
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to upload page illustration image for page {PageNum}", page.PageNum);
                    }
                }
            }
            story.PageCount = story.Pages.Count;
        }

        await _context.Stories.AddAsync(story, ct);
        await _context.SaveChangesAsync(ct);

        TempData["SuccessMessage"] = $"تمت إضافة القصة «{story.Title}» بنجاح.";
        return RedirectToAction(nameof(Index));
    }

    // GET: /Stories/Edit/{id}
    [Authorize(Roles = "SuperAdmin,Admin", AuthenticationSchemes = "AdminCookie")]
    [HttpGet("/Stories/Edit/{id:int}")]
    public async Task<IActionResult> Edit(int id, CancellationToken ct = default)
    {
        var story = await _context.Stories.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (story == null)
        {
            return NotFound();
        }
        return View(story);
    }

    // POST: /Stories/Edit/{id}
    [Authorize(Roles = "SuperAdmin,Admin", AuthenticationSchemes = "AdminCookie")]
    [HttpPost("/Stories/Edit/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(
        int id,
        [Bind("Id,Title,Slug,Category,ValueLearned,TargetAge,TargetAgeGroup,Description,Price,CoverImage,CoverImageUrl,PageCount,Pages")] Story story,
        string? contentMode = null,
        IFormFile? imageFile = null,
        IFormFile? pdfFile = null,
        List<IFormFile>? pageImages = null,
        List<StoryPageItem>? pages = null,
        CancellationToken ct = default)
    {
        if (id != story.Id)
        {
            return BadRequest();
        }

        var existing = await _context.Stories.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (existing == null)
        {
            return NotFound();
        }

        contentMode = contentMode?.Trim().ToLowerInvariant() ?? "";

        if (string.IsNullOrWhiteSpace(contentMode))
        {
            // Keep existing story content untouched when no content mode change is requested on Edit
            ModelState.Remove("PdfFile");
            ModelState.Remove(nameof(story.PdfUrl));
            ModelState.Remove(nameof(story.Pages));
            foreach (var key in ModelState.Keys.Where(k => k.StartsWith("Pages")).ToList())
            {
                ModelState.Remove(key);
            }
        }
        else if (contentMode == "pdf")
        {
            ModelState.Remove(nameof(story.Pages));
            foreach (var key in ModelState.Keys.Where(k => k.StartsWith("Pages")).ToList())
            {
                ModelState.Remove(key);
            }

            if (string.IsNullOrWhiteSpace(existing.PdfUrl) && (pdfFile == null || pdfFile.Length == 0))
            {
                ModelState.AddModelError("PdfFile", "يرجى رفع ملف PDF للقصة.");
            }
        }
        else if (contentMode == "editor")
        {
            ModelState.Remove("PdfFile");
            ModelState.Remove(nameof(story.PdfUrl));

            if (story.Pages == null || story.Pages.Count == 0)
            {
                if (pages != null && pages.Count > 0)
                {
                    story.Pages = pages;
                }
                else
                {
                    story.Pages = ExtractPagesFromForm(Request);
                }
            }

            story.Pages = story.Pages?.Where(p => !string.IsNullOrWhiteSpace(p.Content)).ToList() ?? [];
            if (!story.Pages.Any())
            {
                ModelState.AddModelError("Pages", "يجب توفير صفحة واحدة على الأقل في محرر الصفحات.");
            }
            else
            {
                ModelState.Remove("Pages");
                for (int i = 0; i < story.Pages.Count; i++)
                {
                    var p = story.Pages[i];
                    bool hasImage = !string.IsNullOrWhiteSpace(p.IllustrationUrl);
                    if (Request.HasFormContentType && Request.Form.Files.Count > 0)
                    {
                        var f = Request.Form.Files[$"pageImage_{i}"] ?? Request.Form.Files.FirstOrDefault(file => file.Name == $"pageImage_{i}");
                        if (f != null && f.Length > 0) hasImage = true;
                    }
                    if (hasImage && p.Content?.Length > 160)
                    {
                        ModelState.AddModelError($"Pages[{i}].Content", $"تجاوز نص الصفحة {i + 1} الحد الأقصى المسموح به (160 حرف) للصفحات التي تحتوي على صورة.");
                    }
                }
            }
        }

        if (story.IsFree)
        {
            story.Price = 0m;
            ModelState.Remove(nameof(story.Price));
        }

        if (ModelState.ContainsKey(nameof(story.CoverImage)))
        {
            ModelState.Remove(nameof(story.CoverImage));
        }

        if (!ModelState.IsValid)
        {
            if (string.IsNullOrWhiteSpace(story.PdfUrl))
            {
                story.PdfUrl = existing.PdfUrl;
            }
            if ((story.Pages == null || story.Pages.Count == 0) && existing.Pages != null && existing.Pages.Count > 0)
            {
                story.Pages = existing.Pages;
            }
            ViewBag.ContentMode = contentMode;
            return View(story);
        }

        existing.Title = story.Title;
        existing.Slug = string.IsNullOrWhiteSpace(story.Slug)
            ? (!string.IsNullOrWhiteSpace(story.Title) ? story.Title.Replace(' ', '-').ToLowerInvariant() : existing.Slug)
            : story.Slug;
        existing.Category = story.Category;
        existing.TargetAge = story.TargetAge;
        existing.Description = story.Description;
        existing.IsFree = story.IsFree;
        existing.Price = story.IsFree ? 0m : story.Price;

        // Cover image
        if (imageFile != null && imageFile.Length > 0)
        {
            var imgCheck = _fileUploadValidator.ValidateImage(imageFile);
            if (!imgCheck.IsValid)
            {
                ModelState.AddModelError("imageFile", imgCheck.ErrorMessage ?? "ملف الصورة غير صالح.");
                return View(existing);
            }

            try
            {
                using var stream = imageFile.OpenReadStream();
                var safeCoverId = $"cover_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}_{Guid.NewGuid().ToString("N")[..8]}";
                var uploadParams = new ImageUploadParams
                {
                    File = new FileDescription(imgCheck.SafeFileName!, stream),
                    Folder = "super_kayyem/covers",
                    PublicId = safeCoverId
                };
                var uploadResult = await _cloudinary.UploadAsync(uploadParams);
                if (uploadResult?.SecureUrl != null)
                {
                    existing.CoverImage = uploadResult.SecureUrl.ToString();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to update cover image for story: {Title}", existing.Title);
            }
        }

        if (string.IsNullOrWhiteSpace(existing.CoverImage))
        {
            existing.CoverImage = !string.IsNullOrWhiteSpace(story.CoverImage) ? story.CoverImage : "/images/covers/story1.svg";
        }

        // Mode handling
        if (contentMode == "pdf")
        {
            if (pdfFile != null && pdfFile.Length > 0)
            {
                var pdfCheck = _fileUploadValidator.ValidatePdf(pdfFile);
                if (!pdfCheck.IsValid)
                {
                    ModelState.AddModelError("pdfFile", pdfCheck.ErrorMessage ?? "ملف PDF غير صالح.");
                    return View(existing);
                }

                try
                {
                    using var pdfStream = pdfFile.OpenReadStream();
                    var safePublicId = $"pdf_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}_{Guid.NewGuid().ToString("N")[..8]}";
                    var rawParams = new RawUploadParams
                    {
                        File = new FileDescription(pdfCheck.SafeFileName!, pdfStream),
                        Folder = "super_kayyem/pdfs",
                        PublicId = $"{safePublicId}.pdf"
                    };
                    var pdfResult = await _cloudinary.UploadAsync(rawParams);
                    if (pdfResult?.SecureUrl != null)
                    {
                        existing.PdfUrl = pdfResult.SecureUrl.ToString();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to update PDF file for story: {Title}", existing.Title);
                }
            }
            existing.Pages?.Clear();
            existing.PageCount = story.PageCount > 0 ? story.PageCount : (existing.PageCount > 0 ? existing.PageCount : 10);
        }
        else if (contentMode == "editor")
        {
            existing.PdfUrl = null;
            var updatedPages = story.Pages ?? [];

            for (int i = 0; i < updatedPages.Count; i++)
            {
                var page = updatedPages[i];
                page.PageNum = i + 1;

                IFormFile? file = null;
                if (Request.HasFormContentType && Request.Form.Files.Count > 0)
                {
                    file = Request.Form.Files[$"pageImage_{i}"]
                           ?? Request.Form.Files.FirstOrDefault(f => f.Name == $"pageImage_{i}");
                }
                if (file == null && pageImages != null && i < pageImages.Count && pageImages[i]?.Length > 0)
                {
                    file = pageImages[i];
                }

                if (file != null && file.Length > 0)
                {
                    var pageImgCheck = _fileUploadValidator.ValidateImage(file);
                    if (!pageImgCheck.IsValid)
                    {
                        ModelState.AddModelError($"pageImage_{i}", pageImgCheck.ErrorMessage ?? "ملف صورة الصفحة غير صالح.");
                        return View(existing);
                    }

                    try
                    {
                        using var stream = file.OpenReadStream();
                        var safeImgId = $"page_{i + 1}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}_{Guid.NewGuid().ToString("N")[..8]}";
                        var uploadParams = new ImageUploadParams
                        {
                            File = new FileDescription(pageImgCheck.SafeFileName!, stream),
                            Folder = "super_kayyem/story_pages",
                            PublicId = safeImgId
                        };
                        var uploadResult = await _cloudinary.UploadAsync(uploadParams);
                        if (uploadResult?.SecureUrl != null)
                        {
                            page.IllustrationUrl = uploadResult.SecureUrl.ToString();
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to update page illustration image for page {PageNum}", page.PageNum);
                    }
                }
            }

            if (existing.Pages == null)
            {
                existing.Pages = new List<StoryPageItem>(updatedPages);
            }
            else
            {
                existing.Pages.Clear();
                existing.Pages.AddRange(updatedPages);
            }
            existing.PageCount = existing.Pages.Count;
        }

        existing.IsUpdated = true;
        existing.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync(ct);
        TempData["SuccessMessage"] = $"تم تحديث القصة «{existing.Title}» بنجاح.";
        return RedirectToAction(nameof(Index));
    }

    // GET: /Stories/Delete/{id}
    [Authorize(Roles = "SuperAdmin,Admin", AuthenticationSchemes = "AdminCookie")]
    [HttpGet("/Stories/Delete/{id:int}")]
    public async Task<IActionResult> Delete(int id, CancellationToken ct = default)
    {
        var story = await _context.Stories.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (story == null)
        {
            return NotFound();
        }
        return View(story);
    }

    // POST: /Stories/Delete/{id}
    [Authorize(Roles = "SuperAdmin,Admin", AuthenticationSchemes = "AdminCookie")]
    [HttpPost("/Stories/Delete/{id:int}"), ActionName("Delete")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteConfirmed(int id, CancellationToken ct = default)
    {
        var story = await _context.Stories.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (story == null)
        {
            return NotFound();
        }

        _context.Stories.Remove(story);
        await _context.SaveChangesAsync(ct);

        TempData["SuccessMessage"] = $"تم حذف القصة «{story.Title}» بنجاح.";
        return RedirectToAction(nameof(Index));
    }

    private static PublicStoryDto ToPublicStoryDto(Story story) => new()
    {
        Id = story.Id,
        Title = story.Title,
        Slug = story.Slug,
        Category = story.Category,
        ValueLearned = story.ValueLearned,
        TargetAge = story.TargetAge,
        TargetAgeGroup = story.TargetAgeGroup,
        Description = story.Description,
        Price = story.Price,
        Rating = story.Rating,
        CoverImage = story.CoverImage,
        CoverImageUrl = story.CoverImageUrl,
        HasPdf = !string.IsNullOrWhiteSpace(story.PdfUrl),
        PdfUrl = story.Price == 0 ? story.PdfUrl : null,
        PageCount = story.PageCount,
        Pages = story.Pages ?? [],
        Ratings = story.Ratings ?? [],
        CreatedAt = story.CreatedAt
    };
}

public class PublicStoryDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string ValueLearned { get; set; } = string.Empty;
    public int? TargetAge { get; set; }
    public int? TargetAgeGroup { get; set; }
    public string Description { get; set; } = string.Empty;
    public bool IsFree { get; set; }
    public decimal Price { get; set; }
    public double? Rating { get; set; }
    public string CoverImage { get; set; } = string.Empty;
    public string CoverImageUrl { get; set; } = string.Empty;
    public bool HasPdf { get; set; }
    public string? PdfUrl { get; set; }
    public int PageCount { get; set; }
    public List<StoryPageItem> Pages { get; set; } = [];
    public List<StoryRating> Ratings { get; set; } = [];
    public DateTime CreatedAt { get; set; }
}

public class StoryInputDto
{
    public string Title { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string ValueLearned { get; set; } = string.Empty;
    public int? TargetAge { get; set; }
    public int? TargetAgeGroup { get; set; }
    public string Description { get; set; } = string.Empty;
    public bool IsFree { get; set; }
    public decimal Price { get; set; }
    public string CoverImage { get; set; } = string.Empty;
    public string CoverImageUrl { get; set; } = string.Empty;
    public int PageCount { get; set; }
    public List<StoryPageItem>? Pages { get; set; }
}

public class RateStoryDto
{
    public int AccountId { get; set; }
    public string? AccountName { get; set; }
    public double? Rating { get; set; }
    public double? Score { get; set; }
}
