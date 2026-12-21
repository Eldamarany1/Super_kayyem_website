namespace SuperKayyem.Security.Migration;

/// <summary>
/// Non-PII quarantine record identifying a malformed or failed field during migration.
/// </summary>
public sealed record QuarantinedItem(
    string Collection,
    string DocId,
    string Field,
    string Reason);

/// <summary>
/// Per-collection audit and execution metrics. Contains zero PII or secret values.
/// </summary>
public sealed class CollectionMigrationStats
{
    public required string CollectionName { get; init; }

    public long RootDocuments { get; set; }

    public long DocumentsScanned { get; set; }

    public long TargetedFields { get; set; }

    public long PlaintextFields { get; set; }

    public long EncryptedValidFields { get; set; }

    public long NullFields { get; set; }

    public long EncryptedMalformedFields { get; set; }

    public long MissingEmailHashCount { get; set; }

    public long DuplicateNormalizedEmails { get; set; }

    public long DocumentsEligibleForMigration { get; set; }

    public long DocumentsModified { get; set; }

    public long ConcurrencyConflicts { get; set; }

    public long DocumentsFailed { get; set; }

    public List<QuarantinedItem> QuarantinedItems { get; } = [];
}

/// <summary>
/// Aggregate migration report across all targeted MongoDB collections.
/// </summary>
public sealed class MigrationReport
{
    public bool ExecuteRequested { get; init; }

    public string DatabaseName { get; init; } = string.Empty;

    public bool ExecutedWrites { get; set; }

    public string? BlockerReason { get; set; }

    public List<CollectionMigrationStats> Collections { get; } = [];

    public long TotalMalformedFields => Collections.Sum(c => c.EncryptedMalformedFields);

    public long TotalDuplicateEmails => Collections.Sum(c => c.DuplicateNormalizedEmails);

    public long TotalDocumentsFailed => Collections.Sum(c => c.DocumentsFailed);

    public bool HasBlockers =>
        TotalMalformedFields > 0 ||
        TotalDuplicateEmails > 0 ||
        TotalDocumentsFailed > 0 ||
        !string.IsNullOrEmpty(BlockerReason);
}
