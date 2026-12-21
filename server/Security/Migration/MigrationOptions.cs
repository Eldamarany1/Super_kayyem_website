namespace SuperKayyem.Security.Migration;

/// <summary>
/// Configuration options for <see cref="LegacyEncryptionMigrator"/>.
/// Defaults to dry-run mode (<see cref="Execute"/> = <c>false</c>) and targets <c>SuperKayyemDb</c>.
/// </summary>
public sealed class MigrationOptions
{
    public bool Execute { get; init; } = false;

    public string ConfirmDatabaseName { get; init; } = string.Empty;

    public string ExpectedDatabaseName { get; init; } = "SuperKayyemDb";

    public int BatchSize { get; init; } = 25;

    public string? CheckpointFilePath { get; init; }
}
