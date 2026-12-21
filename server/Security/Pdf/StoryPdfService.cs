using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace SuperKayyem.Security.Pdf;

public interface IStoryPdfService
{
    Task<StoryPdfFetchResult> FetchPdfAsync(string? pdfUrl, CancellationToken ct = default);
}

public sealed record StoryPdfFetchResult(
    bool Success,
    int StatusCode,
    byte[]? Content,
    string? ErrorMessage)
{
    public static StoryPdfFetchResult Ok(byte[] content) =>
        new(true, StatusCodes.Status200OK, content, null);

    public static StoryPdfFetchResult Fail(int statusCode, string errorMessage) =>
        new(false, statusCode, null, errorMessage);
}

public sealed class StoryPdfService : IStoryPdfService
{
    public const string HttpClientName = "StoryPdfClient";
    public const int MaxPdfBytes = 25 * 1024 * 1024; // 25 MB
    public const string AllowedCloudinaryHost = "res.cloudinary.com";

    private static readonly byte[] PdfMagicBytes = "%PDF-"u8.ToArray();

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<StoryPdfService> _logger;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _dnsResolver;

    public StoryPdfService(
        IHttpClientFactory httpClientFactory,
        ILogger<StoryPdfService> logger,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _dnsResolver = dnsResolver ?? ((host, token) => Dns.GetHostAddressesAsync(host, token));
    }

    public async Task<StoryPdfFetchResult> FetchPdfAsync(string? pdfUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pdfUrl))
        {
            return StoryPdfFetchResult.Fail(StatusCodes.Status404NotFound, "PDF not found for this story");
        }

        if (!Uri.TryCreate(pdfUrl.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return StoryPdfFetchResult.Fail(StatusCodes.Status400BadRequest, "Invalid PDF URL");
        }

        // 1. HTTPS-only
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Rejected non-HTTPS PDF URL scheme: {Scheme}", uri.Scheme);
            return StoryPdfFetchResult.Fail(StatusCodes.Status400BadRequest, "PDF URL must use HTTPS");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return StoryPdfFetchResult.Fail(StatusCodes.Status400BadRequest, "Invalid PDF URL");
        }

        if (!uri.IsDefaultPort && uri.Port != 443)
        {
            return StoryPdfFetchResult.Fail(StatusCodes.Status400BadRequest, "Invalid PDF URL port");
        }

        // 2. Reject IP literals, localhost, and non-Cloudinary hosts
        string host = uri.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host) ||
            IPAddress.TryParse(host, out _) ||
            string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(host, AllowedCloudinaryHost, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Rejected disallowed PDF host: {Host}", host);
            return StoryPdfFetchResult.Fail(StatusCodes.Status400BadRequest, "PDF host is not allowed");
        }

        // 3. DNS resolution check against private / loopback / link-local / reserved IPs
        IPAddress[] addresses;
        try
        {
            addresses = await _dnsResolver(host, ct);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            if (ex is OperationCanceledException) throw;
            _logger.LogWarning(ex, "DNS resolution failed for PDF host {Host}", host);
            return StoryPdfFetchResult.Fail(StatusCodes.Status502BadGateway, "Unable to resolve PDF storage host");
        }

        if (addresses.Length == 0 || addresses.Any(IsDisallowedIpAddress))
        {
            _logger.LogWarning("Rejected PDF host resolving to disallowed IP address");
            return StoryPdfFetchResult.Fail(StatusCodes.Status400BadRequest, "PDF storage host resolved to a disallowed IP address");
        }

        // 4. Fetch using named HttpClient with AllowAutoRedirect = false
        try
        {
            HttpClient client = _httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            // Reject HTTP 3xx redirects explicitly (SSRF redirect bypass prevention)
            int statusCode = (int)response.StatusCode;
            if (statusCode >= 300 && statusCode < 400)
            {
                _logger.LogWarning("Rejected HTTP {StatusCode} redirect from PDF storage", statusCode);
                return StoryPdfFetchResult.Fail(StatusCodes.Status502BadGateway, "Redirects are not allowed when fetching PDF");
            }

            if (!response.IsSuccessStatusCode)
            {
                return StoryPdfFetchResult.Fail(statusCode, "Failed to fetch PDF from storage");
            }

            // 5. Validate Content-Length if present
            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value > MaxPdfBytes)
            {
                return StoryPdfFetchResult.Fail(StatusCodes.Status413PayloadTooLarge, "PDF exceeds maximum allowed size");
            }

            // 6. Validate Content-Type (must be application/pdf)
            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.Equals(mediaType, "application/pdf", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Rejected PDF response with invalid Content-Type: {MediaType}", mediaType);
                return StoryPdfFetchResult.Fail(StatusCodes.Status502BadGateway, "Storage did not return a valid PDF content type");
            }

            // 7. Stream with strict 25 MB cap
            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            using var ms = new MemoryStream(contentLength is > 0 and <= MaxPdfBytes ? (int)contentLength.Value : 8192);
            byte[] buffer = new byte[81920];
            int totalRead = 0;
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > MaxPdfBytes)
                {
                    return StoryPdfFetchResult.Fail(StatusCodes.Status413PayloadTooLarge, "PDF exceeds maximum allowed size");
                }

                ms.Write(buffer, 0, bytesRead);
            }

            byte[] pdfBytes = ms.ToArray();

            // 8. Validate %PDF- magic bytes
            if (pdfBytes.Length < PdfMagicBytes.Length ||
                !pdfBytes.AsSpan(0, PdfMagicBytes.Length).SequenceEqual(PdfMagicBytes))
            {
                _logger.LogWarning("Rejected PDF response missing %PDF- magic bytes");
                return StoryPdfFetchResult.Fail(StatusCodes.Status502BadGateway, "Storage did not return a valid PDF file");
            }

            return StoryPdfFetchResult.Ok(pdfBytes);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return StoryPdfFetchResult.Fail(StatusCodes.Status504GatewayTimeout, "Timed out fetching PDF from storage");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error fetching PDF from storage");
            return StoryPdfFetchResult.Fail(StatusCodes.Status500InternalServerError, "Could not stream PDF file");
        }
    }

    public static bool IsDisallowedIpAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = ip.GetAddressBytes();
            // 0.0.0.0/8 (current network)
            if (b[0] == 0) return true;
            // 10.0.0.0/8 (RFC1918)
            if (b[0] == 10) return true;
            // 100.64.0.0/10 (CGNAT RFC6598)
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;
            // 127.0.0.0/8 (loopback)
            if (b[0] == 127) return true;
            // 169.254.0.0/16 (link-local / cloud metadata)
            if (b[0] == 169 && b[1] == 254) return true;
            // 172.16.0.0/12 (RFC1918)
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            // 192.0.0.0/24, 192.0.2.0/24 (TEST-NET-1)
            if (b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2)) return true;
            // 192.168.0.0/16 (RFC1918)
            if (b[0] == 192 && b[1] == 168) return true;
            // 198.18.0.0/15 (benchmarking), 198.51.100.0/24 (TEST-NET-2)
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19 || (b[1] == 51 && b[2] == 100))) return true;
            // 203.0.113.0/24 (TEST-NET-3)
            if (b[0] == 203 && b[1] == 0 && b[2] == 113) return true;
            // 224.0.0.0/4 (multicast) and 240.0.0.0/4 (reserved/broadcast)
            if (b[0] >= 224) return true;
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal)
            {
                return true;
            }

            byte[] b = ip.GetAddressBytes();
            // fc00::/7 (Unique Local Addresses)
            if ((b[0] & 0xfe) == 0xfc) return true;
            // :: (unspecified) or ::1 (loopback)
            if (b.All(x => x == 0)) return true;
            return false;
        }

        return true;
    }
}
