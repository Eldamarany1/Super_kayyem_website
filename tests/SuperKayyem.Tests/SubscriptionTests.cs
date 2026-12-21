using System.Text;
using System.Text.Json;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Moq;
using SuperKayyem.Controllers;
using SuperKayyem.Models;
using SuperKayyem.ViewModels;
using Xunit;
using Account = SuperKayyem.Models.Account;

namespace SuperKayyem.Tests
{
    public class SubscriptionTests
    {
        private static SuperKayyemDbContext CreateInMemoryContext(string dbName)
        {
            var options = new DbContextOptionsBuilder<SuperKayyemDbContext>()
                .UseInMemoryDatabase(databaseName: dbName)
                .Options;

            return new SuperKayyemDbContext(options);
        }

        private static StoriesController CreateStoriesController(SuperKayyemDbContext context)
        {
            var cloudinary = new Cloudinary(new CloudinaryDotNet.Account("test", "test", "test"));
            var controller = new StoriesController(context, Mock.Of<ILogger<StoriesController>>(), cloudinary);
            var httpContext = new DefaultHttpContext();
            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
            controller.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());
            return controller;
        }

        private static AccountsController CreateAccountsController(SuperKayyemDbContext context, string? jsonBody = null, int? authenticatedAccountId = null)
        {
            var cloudinary = new Cloudinary(new CloudinaryDotNet.Account("test", "test", "test"));
            var controller = new AccountsController(context, Mock.Of<ILogger<AccountsController>>(), cloudinary);
            var httpContext = new DefaultHttpContext();

            if (authenticatedAccountId.HasValue)
            {
                var identity = new System.Security.Claims.ClaimsIdentity(new[]
                {
                    new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, authenticatedAccountId.Value.ToString())
                }, "Bearer");
                httpContext.User = new System.Security.Claims.ClaimsPrincipal(identity);
            }

            if (jsonBody != null)
            {
                var bytes = Encoding.UTF8.GetBytes(jsonBody);
                httpContext.Request.ContentType = "application/json";
                httpContext.Request.Body = new MemoryStream(bytes);
                httpContext.Request.ContentLength = bytes.Length;
            }

            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
            return controller;
        }

        private static FormCollection CreateSinglePageForm(string content = "محتوى الصفحة الأولى")
        {
            return new FormCollection(new Dictionary<string, StringValues>
            {
                { "Pages[0].PageNum", "1" },
                { "Pages[0].Headline", "عنوان الصفحة" },
                { "Pages[0].HasSeparator", "false" },
                { "Pages[0].Content", content }
            });
        }

        // ==========================================
        // 1. StoriesController: IsFree forces Price = 0
        // ==========================================

        [Fact]
        public async Task StoriesController_Create_Should_Force_Price_Zero_When_IsFree_Is_True()
        {
            using var context = CreateInMemoryContext(nameof(StoriesController_Create_Should_Force_Price_Zero_When_IsFree_Is_True));
            var controller = CreateStoriesController(context);
            controller.ControllerContext.HttpContext.Request.Form = CreateSinglePageForm();

            // Simulate a stale ModelState error on Price to verify server clears it when IsFree is true
            controller.ModelState.AddModelError(nameof(Story.Price), "السعر مطلوب");

            var story = new Story
            {
                Title = "قصة مجانية تجريبية",
                Category = "الصدق",
                TargetAge = 6,
                IsFree = true,
                Price = 45m,
                Description = "وصف قصة مجانية"
            };

            var result = await controller.Create(story, "editor");

            var redirect = Assert.IsType<RedirectToActionResult>(result);
            Assert.Equal(nameof(StoriesController.Index), redirect.ActionName);

            var saved = await context.Stories.FirstOrDefaultAsync(s => s.Title == "قصة مجانية تجريبية");
            Assert.NotNull(saved);
            Assert.True(saved.IsFree);
            Assert.Equal(0m, saved.Price);
        }

        [Fact]
        public async Task StoriesController_Create_Should_Keep_Price_When_IsFree_Is_False()
        {
            using var context = CreateInMemoryContext(nameof(StoriesController_Create_Should_Keep_Price_When_IsFree_Is_False));
            var controller = CreateStoriesController(context);
            controller.ControllerContext.HttpContext.Request.Form = CreateSinglePageForm();

            var story = new Story
            {
                Title = "قصة مدفوعة تجريبية",
                Category = "الأمانة",
                TargetAge = 7,
                IsFree = false,
                Price = 45m,
                Description = "وصف قصة مدفوعة"
            };

            var result = await controller.Create(story, "editor");

            var redirect = Assert.IsType<RedirectToActionResult>(result);
            Assert.Equal(nameof(StoriesController.Index), redirect.ActionName);

            var saved = await context.Stories.FirstOrDefaultAsync(s => s.Title == "قصة مدفوعة تجريبية");
            Assert.NotNull(saved);
            Assert.False(saved.IsFree);
            Assert.Equal(45m, saved.Price);
        }

        [Fact]
        public async Task StoriesController_Edit_Should_Force_Price_Zero_When_IsFree_Is_True()
        {
            using var context = CreateInMemoryContext(nameof(StoriesController_Edit_Should_Force_Price_Zero_When_IsFree_Is_True));
            context.Stories.Add(new Story
            {
                Id = 10,
                Title = "قصة كانت مدفوعة",
                Category = "التعاون",
                TargetAge = 6,
                IsFree = false,
                Price = 50m,
                Description = "وصف",
                CoverImage = "/images/covers/story1.svg",
                Pages = [new StoryPageItem { PageNum = 1, Content = "صفحة 1" }]
            });
            await context.SaveChangesAsync();

            var controller = CreateStoriesController(context);
            controller.ControllerContext.HttpContext.Request.Form = CreateSinglePageForm("صفحة محدثة");

            var updated = new Story
            {
                Id = 10,
                Title = "قصة أصبحت مجانية",
                Category = "التعاون",
                TargetAge = 6,
                IsFree = true,
                Price = 60m,
                Description = "وصف محدث"
            };

            var result = await controller.Edit(10, updated, "editor");

            var redirect = Assert.IsType<RedirectToActionResult>(result);
            Assert.Equal(nameof(StoriesController.Index), redirect.ActionName);

            var saved = await context.Stories.FirstAsync(s => s.Id == 10);
            Assert.True(saved.IsFree);
            Assert.Equal(0m, saved.Price);
        }

        [Fact]
        public async Task StoriesController_Edit_Should_Restore_Price_When_Changed_From_Free_To_Paid()
        {
            using var context = CreateInMemoryContext(nameof(StoriesController_Edit_Should_Restore_Price_When_Changed_From_Free_To_Paid));
            context.Stories.Add(new Story
            {
                Id = 11,
                Title = "قصة كانت مجانية",
                Category = "الرحمة",
                TargetAge = 5,
                IsFree = true,
                Price = 0m,
                Description = "وصف",
                CoverImage = "/images/covers/story1.svg",
                Pages = [new StoryPageItem { PageNum = 1, Content = "صفحة 1" }]
            });
            await context.SaveChangesAsync();

            var controller = CreateStoriesController(context);
            controller.ControllerContext.HttpContext.Request.Form = CreateSinglePageForm("صفحة محدثة");

            var updated = new Story
            {
                Id = 11,
                Title = "قصة أصبحت مدفوعة",
                Category = "الرحمة",
                TargetAge = 5,
                IsFree = false,
                Price = 55m,
                Description = "وصف محدث"
            };

            var result = await controller.Edit(11, updated, "editor");

            var redirect = Assert.IsType<RedirectToActionResult>(result);
            Assert.Equal(nameof(StoriesController.Index), redirect.ActionName);

            var saved = await context.Stories.FirstAsync(s => s.Id == 11);
            Assert.False(saved.IsFree);
            Assert.Equal(55m, saved.Price);
        }

        // ==========================================
        // 2. AccountsController: Subscription Lifecycle
        // ==========================================

        [Fact]
        public async Task AccountsController_Subscribe_Should_Activate_Premium_With_Launch_Price_And_Future_Expiry()
        {
            using var context = CreateInMemoryContext(nameof(AccountsController_Subscribe_Should_Activate_Premium_With_Launch_Price_And_Future_Expiry));
            context.Accounts.Add(new Account
            {
                Id = 1001,
                FirstName = "سلمى",
                LastName = "حسن",
                Email = "salma@test.local",
                Password = "SecretPassword!",
                Gender = "أنثى",
                DateOfBirth = new DateTime(1992, 5, 10),
                SubscriptionTier = "Free"
            });
            await context.SaveChangesAsync();

            var controller = CreateAccountsController(context, "{\"paymentMethod\":\"demo\",\"promoCode\":\"LAUNCH25\"}", authenticatedAccountId: 1001);
            var before = DateTime.UtcNow;

            var result = await controller.Subscribe(1001);

            var ok = Assert.IsType<OkObjectResult>(result);
            var saved = await context.Accounts.FirstAsync(a => a.Id == 1001);
            Assert.Equal("Premium", saved.SubscriptionTier);
            Assert.True(saved.IsPremiumActive);
            Assert.Equal(149m, saved.SubscriptionPricePaid);
            Assert.NotNull(saved.SubscriptionStartedAt);
            Assert.NotNull(saved.SubscriptionExpiresAt);
            Assert.True(saved.SubscriptionExpiresAt!.Value > before.AddDays(29));

            using var json = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            var accountEl = json.RootElement.GetProperty("account");
            Assert.Equal("Premium", accountEl.GetProperty("subscriptionTier").GetString());
            Assert.True(accountEl.GetProperty("isPremiumActive").GetBoolean());
            Assert.Equal(149m, accountEl.GetProperty("subscriptionPricePaid").GetDecimal());
            Assert.False(accountEl.TryGetProperty("password", out _));
        }

        [Fact]
        public async Task AccountsController_CancelSubscription_Should_Revert_To_Free_And_Preserve_PurchasedStories()
        {
            using var context = CreateInMemoryContext(nameof(AccountsController_CancelSubscription_Should_Revert_To_Free_And_Preserve_PurchasedStories));
            var purchasedAt = DateTime.UtcNow.AddDays(-10);
            context.Accounts.Add(new Account
            {
                Id = 1002,
                FirstName = "عمر",
                LastName = "خالد",
                Email = "omar@test.local",
                Password = "SecretPassword!",
                Gender = "ذكر",
                DateOfBirth = new DateTime(1990, 3, 15),
                SubscriptionTier = "Premium",
                SubscriptionStartedAt = DateTime.UtcNow.AddDays(-5),
                SubscriptionExpiresAt = DateTime.UtcNow.AddDays(25),
                SubscriptionPricePaid = 149m,
                OwnedStoryIds = [201],
                PurchasedStories =
                [
                    new StoryPurchaseRecord
                    {
                        StoryId = 201,
                        StoryTitle = "قصة مملوكة للأبد",
                        PricePaid = 40m,
                        PurchasedAt = purchasedAt
                    }
                ]
            });
            await context.SaveChangesAsync();

            var controller = CreateAccountsController(context, authenticatedAccountId: 1002);

            var result = await controller.CancelSubscription(1002);

            var ok = Assert.IsType<OkObjectResult>(result);
            var saved = await context.Accounts.FirstAsync(a => a.Id == 1002);
            Assert.Equal("Free", saved.SubscriptionTier);
            Assert.False(saved.IsPremiumActive);
            Assert.Null(saved.SubscriptionExpiresAt);
            Assert.NotNull(saved.PurchasedStories);
            Assert.Single(saved.PurchasedStories!);
            Assert.Equal(201, saved.PurchasedStories![0].StoryId);
            Assert.Equal(40m, saved.PurchasedStories[0].PricePaid);
            Assert.Contains(201, saved.OwnedStoryIds!);

            using var json = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            var accountEl = json.RootElement.GetProperty("account");
            Assert.Equal("Free", accountEl.GetProperty("subscriptionTier").GetString());
            Assert.False(accountEl.GetProperty("isPremiumActive").GetBoolean());
            Assert.Equal(1, accountEl.GetProperty("purchasedStories").GetArrayLength());
            Assert.Equal(201, accountEl.GetProperty("purchasedStoryIds")[0].GetInt32());
        }

        [Fact]
        public async Task AccountsController_PurchaseStory_Should_Work_For_Free_User_And_Avoid_Duplicates()
        {
            using var context = CreateInMemoryContext(nameof(AccountsController_PurchaseStory_Should_Work_For_Free_User_And_Avoid_Duplicates));
            context.Accounts.Add(new Account
            {
                Id = 1003,
                FirstName = "مريم",
                LastName = "سعيد",
                Email = "mariam@test.local",
                Password = "SecretPassword!",
                Gender = "أنثى",
                DateOfBirth = new DateTime(1994, 7, 20),
                SubscriptionTier = "Free"
            });
            context.Stories.Add(new Story
            {
                Id = 301,
                Title = "سر الأمانة",
                Category = "الأمانة",
                TargetAge = 7,
                IsFree = false,
                Price = 45m,
                Description = "وصف القصة"
            });
            await context.SaveChangesAsync();

            var controller = CreateAccountsController(context, authenticatedAccountId: 1003);

            var firstPurchase = await controller.PurchaseStory(1003, 301);
            Assert.IsType<OkObjectResult>(firstPurchase);

            var secondPurchase = await controller.PurchaseStory(1003, 301);
            Assert.IsType<OkObjectResult>(secondPurchase);

            var saved = await context.Accounts.FirstAsync(a => a.Id == 1003);
            Assert.NotNull(saved.PurchasedStories);
            var record = Assert.Single(saved.PurchasedStories!);
            Assert.Equal(301, record.StoryId);
            Assert.Equal("سر الأمانة", record.StoryTitle);
            Assert.Equal(45m, record.PricePaid);
            Assert.Contains(301, saved.OwnedStoryIds!);
        }

        [Fact]
        public async Task AccountsController_PurchaseStory_Should_Return_BadRequest_When_Premium_Is_Active()
        {
            using var context = CreateInMemoryContext(nameof(AccountsController_PurchaseStory_Should_Return_BadRequest_When_Premium_Is_Active));
            context.Accounts.Add(new Account
            {
                Id = 1004,
                FirstName = "يوسف",
                LastName = "علي",
                Email = "youssef@test.local",
                Password = "SecretPassword!",
                Gender = "ذكر",
                DateOfBirth = new DateTime(1988, 11, 2),
                SubscriptionTier = "Premium",
                SubscriptionStartedAt = DateTime.UtcNow.AddDays(-2),
                SubscriptionExpiresAt = DateTime.UtcNow.AddDays(28),
                SubscriptionPricePaid = 149m
            });
            context.Stories.Add(new Story
            {
                Id = 302,
                Title = "قصة مدفوعة للمشترك",
                Category = "الشجاعة",
                TargetAge = 8,
                IsFree = false,
                Price = 50m,
                Description = "وصف"
            });
            await context.SaveChangesAsync();

            var controller = CreateAccountsController(context, authenticatedAccountId: 1004);

            var result = await controller.PurchaseStory(1004, 302);

            Assert.IsType<BadRequestObjectResult>(result);
            var saved = await context.Accounts.FirstAsync(a => a.Id == 1004);
            Assert.Empty(saved.PurchasedStories!);
        }

        [Fact]
        public async Task AccountsController_PurchaseStory_Should_Return_BadRequest_For_Free_Story()
        {
            using var context = CreateInMemoryContext(nameof(AccountsController_PurchaseStory_Should_Return_BadRequest_For_Free_Story));
            context.Accounts.Add(new Account
            {
                Id = 1005,
                FirstName = "نور",
                LastName = "مصطفى",
                Email = "nour@test.local",
                Password = "SecretPassword!",
                Gender = "أنثى",
                DateOfBirth = new DateTime(1995, 1, 12),
                SubscriptionTier = "Free"
            });
            context.Stories.Add(new Story
            {
                Id = 303,
                Title = "قصة مجانية",
                Category = "الصدق",
                TargetAge = 5,
                IsFree = true,
                Price = 0m,
                Description = "وصف"
            });
            await context.SaveChangesAsync();

            var controller = CreateAccountsController(context, authenticatedAccountId: 1005);

            var result = await controller.PurchaseStory(1005, 303);

            Assert.IsType<BadRequestObjectResult>(result);
            var saved = await context.Accounts.FirstAsync(a => a.Id == 1005);
            Assert.Empty(saved.PurchasedStories!);
        }

        // ==========================================
        // 3. AdminController.AnalyticsData: Subscription KPIs
        // ==========================================

        [Fact]
        public async Task AdminController_AnalyticsData_Should_Report_Active_Subscribers_And_CurrentMonth_Revenue_Accurately()
        {
            using var context = CreateInMemoryContext(nameof(AdminController_AnalyticsData_Should_Report_Active_Subscribers_And_CurrentMonth_Revenue_Accurately));
            var now = DateTime.UtcNow;
            var currentMonthStart = new DateTime(now.Year, now.Month, 1, 12, 0, 0, DateTimeKind.Utc);
            var lastMonthStart = currentMonthStart.AddMonths(-1);

            // Seed stories and articles so AnalyticsData doesn't fall back to sample seeds
            context.Stories.Add(new Story
            {
                Id = 1,
                Title = "قصة مبيعات",
                Category = "الصدق",
                TargetAge = 6,
                IsFree = false,
                Price = 40m,
                Description = "وصف"
            });
            context.Articles.Add(new Article
            {
                Id = 1,
                Title = "مقال تجريبي",
                Category = "التربية",
                Introduction = "مقدمة",
                BodyContent = "محتوى",
                Conclusion = "خاتمة",
                PublishedAt = now
            });

            // Admin accounts must never be counted in subscription KPIs
            context.AdminUsers.AddRange(
                new AdminUser
                {
                    Id = 1,
                    FullName = "سوبر أدمن",
                    Email = "superadmin@test.local",
                    Password = "AdminPassword!",
                    Role = "SuperAdmin",
                    Status = "Approved"
                },
                new AdminUser
                {
                    Id = 2,
                    FullName = "مشرف",
                    Email = "admin@test.local",
                    Password = "AdminPassword!",
                    Role = "Admin",
                    Status = "Approved"
                }
            );

            // Customer accounts
            context.Accounts.AddRange(
                // 1. Active Premium started this month (counts in both active count and monthly revenue: 149m)
                new Account
                {
                    Id = 2001,
                    FirstName = "أحمد",
                    LastName = "نشط",
                    Email = "active1@test.local",
                    Password = "p",
                    Gender = "ذكر",
                    DateOfBirth = new DateTime(1990, 1, 1),
                    SubscriptionTier = "Premium",
                    SubscriptionStartedAt = currentMonthStart,
                    SubscriptionExpiresAt = now.AddDays(25),
                    SubscriptionPricePaid = 149m,
                    PurchasedStories =
                    [
                        new StoryPurchaseRecord
                        {
                            StoryId = 1,
                            StoryTitle = "قصة مبيعات",
                            PricePaid = 40m,
                            PurchasedAt = currentMonthStart
                        }
                    ]
                },
                // 2. Active Premium started this month (counts in both active count and monthly revenue: 149m)
                new Account
                {
                    Id = 2002,
                    FirstName = "منى",
                    LastName = "نشطة",
                    Email = "active2@test.local",
                    Password = "p",
                    Gender = "أنثى",
                    DateOfBirth = new DateTime(1991, 2, 2),
                    SubscriptionTier = "Premium",
                    SubscriptionStartedAt = currentMonthStart.AddDays(Math.Min(10, now.Day - 1)),
                    SubscriptionExpiresAt = now.AddDays(20),
                    SubscriptionPricePaid = 149m
                },
                // 3. Active Premium started LAST month (counts in active count, NOT in current month revenue)
                new Account
                {
                    Id = 2003,
                    FirstName = "كريم",
                    LastName = "سابق",
                    Email = "active_prev@test.local",
                    Password = "p",
                    Gender = "ذكر",
                    DateOfBirth = new DateTime(1989, 3, 3),
                    SubscriptionTier = "Premium",
                    SubscriptionStartedAt = lastMonthStart,
                    SubscriptionExpiresAt = now.AddDays(5),
                    SubscriptionPricePaid = 149m
                },
                // 4. Expired Premium started this month (must be EXCLUDED from both)
                new Account
                {
                    Id = 2004,
                    FirstName = "هند",
                    LastName = "منتهي",
                    Email = "expired@test.local",
                    Password = "p",
                    Gender = "أنثى",
                    DateOfBirth = new DateTime(1993, 4, 4),
                    SubscriptionTier = "Premium",
                    SubscriptionStartedAt = currentMonthStart,
                    SubscriptionExpiresAt = now.AddDays(-1),
                    SubscriptionPricePaid = 149m
                },
                // 5. Free account (must be EXCLUDED from both)
                new Account
                {
                    Id = 2005,
                    FirstName = "رامي",
                    LastName = "مجاني",
                    Email = "free@test.local",
                    Password = "p",
                    Gender = "ذكر",
                    DateOfBirth = new DateTime(1992, 5, 5),
                    SubscriptionTier = "Free",
                    SubscriptionStartedAt = null,
                    SubscriptionExpiresAt = null,
                    SubscriptionPricePaid = 0m
                }
            );
            await context.SaveChangesAsync();

            var controller = new AdminController(context, Mock.Of<ILogger<AdminController>>(), null);

            var result = await controller.AnalyticsData();

            var jsonResult = Assert.IsType<JsonResult>(result);
            var dto = Assert.IsType<DashboardAnalyticsDto>(jsonResult.Value);

            Assert.Equal(3, dto.ActivePremiumSubscribersCount);
            Assert.Equal(298m, dto.CurrentMonthSubscriptionRevenue);
            Assert.Equal(40m, dto.MonthlySalesChart.CurrentMonthStorySalesRevenue);
            Assert.Equal(298m, dto.MonthlySalesChart.CurrentMonthSubscriptionRevenue);
            Assert.Equal(338m, dto.MonthlySalesChart.CurrentMonthTotalRevenue);
            Assert.Equal(298m, dto.MonthlySalesChart.SubscriptionRevenueAmounts.Sum());
        }
    }
}
