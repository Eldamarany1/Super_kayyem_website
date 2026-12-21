namespace SuperKayyem.Security.Mongo;

/// <summary>
/// Validates MongoDB connection strings fail-closed at startup.
/// Never includes credentials or raw connection strings in exception messages.
/// </summary>
public static class MongoConnectionValidator
{
    public static void ValidateOrThrow(string? connectionString, bool isDevelopment)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("MongoDBSettings:AtlasURI is required and cannot be empty.");
        }

        string trimmed = connectionString.Trim();
        bool isSrv = trimmed.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase);
        bool isStandard = trimmed.StartsWith("mongodb://", StringComparison.OrdinalIgnoreCase);

        if (!isSrv && !isStandard)
        {
            throw new InvalidOperationException("MongoDBSettings:AtlasURI must use the mongodb+srv:// or mongodb:// scheme.");
        }

        if (trimmed.Contains("tls=false", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("ssl=false", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("MongoDBSettings:AtlasURI must not disable TLS/SSL.");
        }

        if (!isDevelopment && !isSrv)
        {
            bool explicitTls = trimmed.Contains("tls=true", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("ssl=true", StringComparison.OrdinalIgnoreCase);
            if (!explicitTls)
            {
                throw new InvalidOperationException(
                    "In non-development environments, MongoDBSettings:AtlasURI must use mongodb+srv:// or explicitly enable tls=true.");
            }
        }
    }
}
