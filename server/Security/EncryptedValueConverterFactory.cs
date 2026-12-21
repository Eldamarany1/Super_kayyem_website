using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace SuperKayyem.Security;

/// <summary>
/// Factory methods for EF Core <see cref="ValueConverter{TModel,TProvider}"/> and
/// <see cref="ValueComparer{T}"/> instances backed by <see cref="IFieldEncryptionService"/>.
/// </summary>
public static class EncryptedValueConverterFactory
{
    /// <summary>
    /// Creates a fail-closed converter for non-nullable <see cref="string"/> properties.
    /// </summary>
    public static ValueConverter<string, string> CreateStringConverter(
        IFieldEncryptionService encryptionService,
        string aad)
    {
        ArgumentNullException.ThrowIfNull(encryptionService);
        ArgumentException.ThrowIfNullOrWhiteSpace(aad);

        return new ValueConverter<string, string>(
            v => encryptionService.Encrypt(v, aad),
            v => encryptionService.Decrypt(v, aad));
    }

    /// <summary>
    /// Creates a fail-closed converter for nullable <see cref="string"/> properties.
    /// </summary>
    public static ValueConverter<string?, string?> CreateNullableStringConverter(
        IFieldEncryptionService encryptionService,
        string aad)
    {
        ArgumentNullException.ThrowIfNull(encryptionService);
        ArgumentException.ThrowIfNullOrWhiteSpace(aad);

        return new ValueConverter<string?, string?>(
            v => encryptionService.EncryptNullable(v, aad),
            v => encryptionService.DecryptNullable(v, aad));
    }

    /// <summary>
    /// Creates a fail-closed converter that JSON-serializes <see cref="List{T}"/> of <see cref="string"/>
    /// and encrypts/decrypts the resulting JSON payload.
    /// </summary>
    public static ValueConverter<List<string>?, string?> CreateStringListConverter(
        IFieldEncryptionService encryptionService,
        string aad)
    {
        ArgumentNullException.ThrowIfNull(encryptionService);
        ArgumentException.ThrowIfNullOrWhiteSpace(aad);

        return new ValueConverter<List<string>?, string?>(
            v => v == null ? null : encryptionService.EncryptNullable(JsonSerializer.Serialize(v), aad),
            v => DeserializeEncryptedList(encryptionService, v, aad));
    }

    /// <summary>
    /// Creates a <see cref="ValueComparer{T}"/> for EF Core change tracking on <see cref="List{T}"/> of <see cref="string"/>.
    /// </summary>
    public static ValueComparer<List<string>?> CreateStringListComparer()
    {
        return new ValueComparer<List<string>?>(
            (left, right) => ReferenceEquals(left, right) || (left != null && right != null && left.SequenceEqual(right, StringComparer.Ordinal)),
            list => ComputeListHashCode(list),
            list => list == null ? null : new List<string>(list));
    }

    private static List<string>? DeserializeEncryptedList(
        IFieldEncryptionService encryptionService,
        string? encryptedPayload,
        string aad)
    {
        string? json = encryptionService.DecryptNullable(encryptedPayload, aad);
        if (json is null)
        {
            return null;
        }

        return JsonSerializer.Deserialize<List<string>>(json) ?? [];
    }

    private static int ComputeListHashCode(List<string>? list)
    {
        if (list is null)
        {
            return 0;
        }

        var hash = new HashCode();
        foreach (string item in list)
        {
            hash.Add(item, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }
}
