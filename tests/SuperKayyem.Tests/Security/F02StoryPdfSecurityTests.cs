using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using CloudinaryDotNet;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using SuperKayyem.Controllers;
using SuperKayyem.Models;
using SuperKayyem.Security.Pdf;
using AccountModel = SuperKayyem.Models.Account;

namespace SuperKayyem.Tests.Security;

public class F02StoryPdfSecurityTests
{
    private static SuperKayyemDbContext CreateInMemoryContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<SuperKayyemDbContext>()
            .UseInMemoryDatabase(databaseName: dbName)
            .Options;
        return new SuperKayyemDbContext(options);
    }

    private static StoriesController CreateController(
        SuperKayyemDbContext context,
        IStoryPdfService? pdfService = null,
        ClaimsPrincipal? user = null)
    {
        var cloudinary = new Cloudinary(new CloudinaryDotNet.Account("test", "test", "test"));
        var controller = new StoriesController(
            context,
            Mock.Of<ILogger<StoriesController>>(),
            cloudinary,
            pdfService);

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
        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.NameIdentifier, accountId.ToString()),
                new Claim("sub", accountId.ToString()),
                new Claim(ClaimTypes.Role, "Customer")
            },
            JwtBearerDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    private static ClaimsPrincipal CreateAdminPrincipal()
    {
        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "1"),
                new Claim(ClaimTypes.Role, "Admin")
            },
            "AdminCookie");
        return new ClaimsPrincipal(identity);
    }

    private static IHttpClientFactory CreateMockHttpClientFactory(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(StoryPdfService.HttpClientName)).Returns(client);
        return factory.Object;
    }

    [Fact]
    public void StoriesApiCrudEndpoints_MustRequireAdminCookieAndAdminRoles()
    {
        foreach (string methodName in new[]
        {
            nameof(StoriesController.Add),
            nameof(StoriesController.ApiEdit),
            nameof(StoriesController.ApiDelete)
        })
        {
            MethodInfo? method = typeof(StoriesController).GetMethod(methodName);
            Assert.NotNull(method);

            var auth = method!.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(auth);
            Assert.Equal("AdminCookie", auth!.AuthenticationSchemes);
            Assert.Equal("SuperAdmin,Admin", auth.Roles);
            Assert.Null(method.GetCustomAttribute<AllowAnonymousAttribute>());
        }
    }

    [Fact]
    public void GetStoryPdf_MustRequireJwtOrAdminCookie()
    {
        MethodInfo? method = typeof(StoriesController).GetMethod(nameof(StoriesController.GetStoryPdf));
        Assert.NotNull(method);

        var auth = method!.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(auth);
        Assert.Equal($"{JwtBearerDefaults.AuthenticationScheme},AdminCookie", auth!.AuthenticationSchemes);
        Assert.Null(method.GetCustomAttribute<AllowAnonymousAttribute>());
    }

    [Fact]
    public async Task PublicStoriesCatalog_MustStripPdfUrlForPaidStories_AndKeepForFreeStories()
    {
        using var context = CreateInMemoryContext(nameof(PublicStoriesCatalog_MustStripPdfUrlForPaidStories_AndKeepForFreeStories));
        context.Stories.Add(new Story
        {
            Id = 1,
            Title = "قصة مجانية",
            Price = 0m,
            PdfUrl = "https://res.cloudinary.com/demo/raw/upload/free.pdf"
        });
        context.Stories.Add(new Story
        {
            Id = 2,
            Title = "قصة مدفوعة",
            Price = 50m,
            PdfUrl = "https://res.cloudinary.com/demo/raw/upload/paid.pdf"
        });
        await context.SaveChangesAsync();

        var controller = CreateController(context);

        var allActionResult = await controller.GetAll();
        var allRes = Assert.IsType<OkObjectResult>(allActionResult.Result);
        var allDtos = Assert.IsAssignableFrom<IEnumerable<PublicStoryDto>>(allRes.Value).ToList();
        Assert.Equal(2, allDtos.Count);

        var freeDto = allDtos.Single(s => s.Id == 1);
        var paidDto = allDtos.Single(s => s.Id == 2);
        Assert.True(freeDto.HasPdf);
        Assert.Equal("https://res.cloudinary.com/demo/raw/upload/free.pdf", freeDto.PdfUrl);
        Assert.True(paidDto.HasPdf);
        Assert.Null(paidDto.PdfUrl);

        var singleRes = Assert.IsType<OkObjectResult>(await controller.GetById(2));
        var singleDto = Assert.IsType<PublicStoryDto>(singleRes.Value);
        Assert.True(singleDto.HasPdf);
        Assert.Null(singleDto.PdfUrl);
    }

    [Fact]
    public async Task GetStoryPdf_PaidStory_NonOwnerCustomer_ReturnsForbid()
    {
        using var context = CreateInMemoryContext(nameof(GetStoryPdf_PaidStory_NonOwnerCustomer_ReturnsForbid));
        context.Stories.Add(new Story
        {
            Id = 10,
            Title = "قصة مدفوعة",
            Price = 45m,
            PdfUrl = "https://res.cloudinary.com/demo/raw/upload/paid.pdf"
        });
        context.Accounts.Add(new AccountModel
        {
            Id = 7,
            FirstName = "Sara",
            LastName = "Ali",
            Email = "sara@example.com",
            Password = "hash",
            Gender = "أنثى",
            OwnedStoryIds = [1, 2]
        });
        await context.SaveChangesAsync();

        var mockPdfService = new Mock<IStoryPdfService>(MockBehavior.Strict);
        var controller = CreateController(context, mockPdfService.Object, CreateCustomerPrincipal(7));

        IActionResult result = await controller.GetStoryPdf(10);
        Assert.IsType<ForbidResult>(result);
    }

    [Fact]
    public async Task GetStoryPdf_PaidStory_OwnerCustomer_ReturnsPdfFile()
    {
        using var context = CreateInMemoryContext(nameof(GetStoryPdf_PaidStory_OwnerCustomer_ReturnsPdfFile));
        context.Stories.Add(new Story
        {
            Id = 11,
            Title = "قصة مملوكة",
            Price = 45m,
            PdfUrl = "https://res.cloudinary.com/demo/raw/upload/owned.pdf"
        });
        context.Accounts.Add(new AccountModel
        {
            Id = 8,
            FirstName = "Omar",
            LastName = "Hassan",
            Email = "omar@example.com",
            Password = "hash",
            Gender = "ذكر",
            OwnedStoryIds = [11]
        });
        await context.SaveChangesAsync();

        byte[] samplePdf = "%PDF-1.4\n1 0 obj\n<<>>\nendobj\n"u8.ToArray();
        var mockPdfService = new Mock<IStoryPdfService>();
        mockPdfService
            .Setup(s => s.FetchPdfAsync("https://res.cloudinary.com/demo/raw/upload/owned.pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync(StoryPdfFetchResult.Ok(samplePdf));

        var controller = CreateController(context, mockPdfService.Object, CreateCustomerPrincipal(8));

        IActionResult result = await controller.GetStoryPdf(11);
        var fileResult = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/pdf", fileResult.ContentType);
        Assert.Equal(samplePdf, fileResult.FileContents);
    }

    [Fact]
    public async Task GetStoryPdf_FreeStory_AuthenticatedCustomer_ReturnsPdfFile()
    {
        using var context = CreateInMemoryContext(nameof(GetStoryPdf_FreeStory_AuthenticatedCustomer_ReturnsPdfFile));
        context.Stories.Add(new Story
        {
            Id = 12,
            Title = "قصة مجانية",
            Price = 0m,
            PdfUrl = "https://res.cloudinary.com/demo/raw/upload/free.pdf"
        });
        await context.SaveChangesAsync();

        byte[] samplePdf = "%PDF-1.7\ncontent"u8.ToArray();
        var mockPdfService = new Mock<IStoryPdfService>();
        mockPdfService
            .Setup(s => s.FetchPdfAsync("https://res.cloudinary.com/demo/raw/upload/free.pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync(StoryPdfFetchResult.Ok(samplePdf));

        var controller = CreateController(context, mockPdfService.Object, CreateCustomerPrincipal(99));

        IActionResult result = await controller.GetStoryPdf(12);
        var fileResult = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/pdf", fileResult.ContentType);
    }

    [Fact]
    public async Task GetStoryPdf_AdminRole_CanAccessPaidStoryWithoutAccountOwnership()
    {
        using var context = CreateInMemoryContext(nameof(GetStoryPdf_AdminRole_CanAccessPaidStoryWithoutAccountOwnership));
        context.Stories.Add(new Story
        {
            Id = 13,
            Title = "قصة مدفوعة للمشرف",
            Price = 99m,
            PdfUrl = "https://res.cloudinary.com/demo/raw/upload/admin.pdf"
        });
        await context.SaveChangesAsync();

        byte[] samplePdf = "%PDF-1.5\nadmin"u8.ToArray();
        var mockPdfService = new Mock<IStoryPdfService>();
        mockPdfService
            .Setup(s => s.FetchPdfAsync("https://res.cloudinary.com/demo/raw/upload/admin.pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync(StoryPdfFetchResult.Ok(samplePdf));

        var controller = CreateController(context, mockPdfService.Object, CreateAdminPrincipal());

        IActionResult result = await controller.GetStoryPdf(13);
        var fileResult = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/pdf", fileResult.ContentType);
    }

    [Theory]
    [InlineData("http://res.cloudinary.com/demo/raw/upload/story.pdf")]
    [InlineData("https://127.0.0.1/story.pdf")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://localhost/story.pdf")]
    [InlineData("https://evil.example.com/story.pdf")]
    [InlineData("file:///etc/passwd")]
    public async Task StoryPdfService_RejectsSsrfUrls(string url)
    {
        var handler = new StubHttpMessageHandler(_ =>
            throw new InvalidOperationException("HTTP client must not be invoked for disallowed URL"));
        var service = new StoryPdfService(
            CreateMockHttpClientFactory(handler),
            Mock.Of<ILogger<StoryPdfService>>(),
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("104.18.0.1") }));

        StoryPdfFetchResult result = await service.FetchPdfAsync(url);

        Assert.False(result.Success);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("172.16.0.5")]
    [InlineData("192.168.1.1")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    public async Task StoryPdfService_RejectsDnsResolutionToPrivateOrMetadataIps(string resolvedIp)
    {
        var handler = new StubHttpMessageHandler(_ =>
            throw new InvalidOperationException("HTTP client must not be invoked for private DNS resolution"));
        var service = new StoryPdfService(
            CreateMockHttpClientFactory(handler),
            Mock.Of<ILogger<StoryPdfService>>(),
            (_, _) => Task.FromResult(new[] { IPAddress.Parse(resolvedIp) }));

        StoryPdfFetchResult result = await service.FetchPdfAsync("https://res.cloudinary.com/demo/raw/upload/story.pdf");

        Assert.False(result.Success);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
    }

    [Fact]
    public async Task StoryPdfService_RejectsHttp3xxRedirects()
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("http://169.254.169.254/latest/meta-data/");
            return resp;
        });

        var service = new StoryPdfService(
            CreateMockHttpClientFactory(handler),
            Mock.Of<ILogger<StoryPdfService>>(),
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("104.18.0.1") }));

        StoryPdfFetchResult result = await service.FetchPdfAsync("https://res.cloudinary.com/demo/raw/upload/story.pdf");

        Assert.False(result.Success);
        Assert.Equal(StatusCodes.Status502BadGateway, result.StatusCode);
    }

    [Fact]
    public async Task StoryPdfService_RejectsNonPdfContentTypeOrMissingMagicBytes()
    {
        var wrongMimeHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("<html>not a pdf</html>"))
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/html") }
            }
        });

        var service1 = new StoryPdfService(
            CreateMockHttpClientFactory(wrongMimeHandler),
            Mock.Of<ILogger<StoryPdfService>>(),
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("104.18.0.1") }));

        var res1 = await service1.FetchPdfAsync("https://res.cloudinary.com/demo/raw/upload/story.pdf");
        Assert.False(res1.Success);
        Assert.Equal(StatusCodes.Status502BadGateway, res1.StatusCode);

        var badMagicHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("NOTAPDF_PAYLOAD"))
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf") }
            }
        });

        var service2 = new StoryPdfService(
            CreateMockHttpClientFactory(badMagicHandler),
            Mock.Of<ILogger<StoryPdfService>>(),
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("104.18.0.1") }));

        var res2 = await service2.FetchPdfAsync("https://res.cloudinary.com/demo/raw/upload/story.pdf");
        Assert.False(res2.Success);
        Assert.Equal(StatusCodes.Status502BadGateway, res2.StatusCode);
    }

    [Fact]
    public async Task StoryPdfService_RejectsOversizedPdf()
    {
        byte[] oversized = new byte[StoryPdfService.MaxPdfBytes + 1];
        "%PDF-"u8.CopyTo(oversized);

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(oversized)
            {
                Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf") }
            }
        });

        var service = new StoryPdfService(
            CreateMockHttpClientFactory(handler),
            Mock.Of<ILogger<StoryPdfService>>(),
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("104.18.0.1") }));

        StoryPdfFetchResult result = await service.FetchPdfAsync("https://res.cloudinary.com/demo/raw/upload/huge.pdf");

        Assert.False(result.Success);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, result.StatusCode);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(_responder(request));
        }
    }
}
