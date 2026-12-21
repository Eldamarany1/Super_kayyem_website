using System.Buffers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace SuperKayyem.Security.Files;

public sealed class FileUploadValidationOptions
{
    public const string SectionName = "FileUploads";

    public long MaxImageBytes { get; set; } = 5 * 1024 * 1024; // 5 MB
    public long MaxPdfBytes { get; set; } = 25 * 1024 * 1024;  // 25 MB
}

public sealed record FileUploadValidationResult(bool IsValid, string? ErrorMessage, string? SafeFileName)
{
    public static FileUploadValidationResult Success(string safeFileName) => new(true, null, safeFileName);
    public static FileUploadValidationResult Failure(string errorMessage) => new(false, errorMessage, null);
}

public interface IFileUploadValidator
{
    FileUploadValidationResult ValidateImage(IFormFile file);
    FileUploadValidationResult ValidatePdf(IFormFile file);
}

/// <summary>
/// Centralized file upload validator enforcing size limits, extension allowlists,
/// declared MIME type checks, magic-byte signature verification, path-traversal
/// rejection, and server-side safe filename generation.
/// </summary>
public sealed class FileUploadValidator : IFileUploadValidator
{
    private static readonly Dictionary<string, string[]> AllowedImageMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = ["image/jpeg"],
        [".jpeg"] = ["image/jpeg"],
        [".png"] = ["image/png"],
        [".webp"] = ["image/webp"]
    };

    private static readonly string[] AllowedPdfMimeTypes = ["application/pdf"];

    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] RiffSignature = [0x52, 0x49, 0x46, 0x46]; // "RIFF"
    private static readonly byte[] WebpSignature = [0x57, 0x45, 0x42, 0x50]; // "WEBP"
    private static readonly byte[] PdfSignature = [0x25, 0x50, 0x44, 0x46, 0x2D]; // "%PDF-"

    private readonly FileUploadValidationOptions _options;

    public FileUploadValidator(IOptions<FileUploadValidationOptions>? options = null)
    {
        _options = options?.Value ?? new FileUploadValidationOptions();
    }

    public FileUploadValidationResult ValidateImage(IFormFile file)
    {
        if (file == null || file.Length <= 0)
        {
            return FileUploadValidationResult.Failure("الملف المرفوع فارغ أو غير صالح.");
        }

        if (file.Length > _options.MaxImageBytes)
        {
            return FileUploadValidationResult.Failure($"حجم الصورة يتجاوز الحد المسموح به ({_options.MaxImageBytes / (1024 * 1024)} MB).");
        }

        if (HasPathTraversal(file.FileName))
        {
            return FileUploadValidationResult.Failure("اسم الملف غير صالح.");
        }

        string ext = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
        if (!AllowedImageMimeTypes.TryGetValue(ext, out string[]? validMimes))
        {
            return FileUploadValidationResult.Failure("امتداد الصورة غير مدعوم. المسموح: JPG, JPEG, PNG, WEBP.");
        }

        string mime = (file.ContentType ?? string.Empty).Trim().ToLowerInvariant();
        if (!validMimes.Contains(mime, StringComparer.OrdinalIgnoreCase))
        {
            return FileUploadValidationResult.Failure("نوع محتوى الصورة لا يطابق امتداد الملف.");
        }

        Span<byte> header = stackalloc byte[12];
        int bytesRead = ReadHeader(file, header);

        bool signatureMatches = ext switch
        {
            ".jpg" or ".jpeg" => bytesRead >= JpegSignature.Length && header[..JpegSignature.Length].SequenceEqual(JpegSignature),
            ".png" => bytesRead >= PngSignature.Length && header[..PngSignature.Length].SequenceEqual(PngSignature),
            ".webp" => bytesRead >= 12
                && header[..4].SequenceEqual(RiffSignature)
                && header.Slice(8, 4).SequenceEqual(WebpSignature),
            _ => false
        };

        if (!signatureMatches)
        {
            return FileUploadValidationResult.Failure("محتوى الصورة لا يطابق تنسيق الملف المصرح به.");
        }

        return FileUploadValidationResult.Success($"{Guid.NewGuid():N}{ext}");
    }

    public FileUploadValidationResult ValidatePdf(IFormFile file)
    {
        if (file == null || file.Length <= 0)
        {
            return FileUploadValidationResult.Failure("ملف PDF فارغ أو غير صالح.");
        }

        if (file.Length > _options.MaxPdfBytes)
        {
            return FileUploadValidationResult.Failure($"حجم ملف PDF يتجاوز الحد المسموح به ({_options.MaxPdfBytes / (1024 * 1024)} MB).");
        }

        if (HasPathTraversal(file.FileName))
        {
            return FileUploadValidationResult.Failure("اسم الملف غير صالح.");
        }

        string ext = Path.GetExtension(file.FileName ?? string.Empty).ToLowerInvariant();
        if (ext != ".pdf")
        {
            return FileUploadValidationResult.Failure("يُسمح برفع ملفات PDF فقط.");
        }

        string mime = (file.ContentType ?? string.Empty).Trim().ToLowerInvariant();
        if (!AllowedPdfMimeTypes.Contains(mime, StringComparer.OrdinalIgnoreCase))
        {
            return FileUploadValidationResult.Failure("نوع محتوى الملف يجب أن يكون application/pdf.");
        }

        Span<byte> header = stackalloc byte[5];
        int bytesRead = ReadHeader(file, header);
        if (bytesRead < PdfSignature.Length || !header[..PdfSignature.Length].SequenceEqual(PdfSignature))
        {
            return FileUploadValidationResult.Failure("محتوى الملف ليس ملف PDF صالحاً.");
        }

        return FileUploadValidationResult.Success($"{Guid.NewGuid():N}.pdf");
    }

    private static bool HasPathTraversal(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return true;
        }

        return fileName.Contains("..", StringComparison.Ordinal)
            || fileName.Contains('/')
            || fileName.Contains('\\')
            || fileName.Contains('\0');
    }

    private static int ReadHeader(IFormFile file, Span<byte> buffer)
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            using Stream stream = file.OpenReadStream();
            int read = 0;
            while (read < buffer.Length)
            {
                int n = stream.Read(rented, read, buffer.Length - read);
                if (n == 0)
                {
                    break;
                }
                read += n;
            }

            rented.AsSpan(0, read).CopyTo(buffer);
            return read;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
