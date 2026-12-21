using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SuperKayyem.Models;

namespace SuperKayyem.Security.Migration;

/// <summary>
/// Options controlling <see cref="LegacyPasswordMigrator"/> execution.
/// Defaults to dry-run mode (<see cref="Execute"/> = <c>false</c>).
/// </summary>
public sealed class PasswordMigrationOptions
{
    /// <summary>
    /// When <c>false</c> (default), performs a read-only audit without modifying any records.
    /// </summary>
    public bool Execute { get; init; } = false;
}

/// <summary>
/// Summary report produced by <see cref="LegacyPasswordMigrator"/>.
/// Contains only aggregate counts and never includes passwords or password hashes.
/// </summary>
public sealed class PasswordMigrationReport
{
    public bool ExecuteRequested { get; init; }
    public int AccountsScanned { get; set; }
    public int AccountsPlaintext { get; set; }
    public int AccountsAlreadyHashed { get; set; }
    public int AccountsMigrated { get; set; }
    public int AdminUsersScanned { get; set; }
    public int AdminUsersPlaintext { get; set; }
    public int AdminUsersAlreadyHashed { get; set; }
    public int AdminUsersMigrated { get; set; }
    public int EmptyOrMissingPasswords { get; set; }
}

/// <summary>
/// Idempotent password migration utility that upgrades legacy plaintext passwords in
/// <see cref="Account"/> and <see cref="AdminUser"/> records to ASP.NET Core Identity PBKDF2 hashes.
/// </summary>
public sealed class LegacyPasswordMigrator
{
    private const string IdentityHashPrefix = "AQAAAA";

    private readonly IPasswordHasher<Account> _accountPasswordHasher;
    private readonly IPasswordHasher<AdminUser> _adminPasswordHasher;

    public LegacyPasswordMigrator(
        IPasswordHasher<Account> accountPasswordHasher,
        IPasswordHasher<AdminUser> adminPasswordHasher)
    {
        ArgumentNullException.ThrowIfNull(accountPasswordHasher);
        ArgumentNullException.ThrowIfNull(adminPasswordHasher);

        _accountPasswordHasher = accountPasswordHasher;
        _adminPasswordHasher = adminPasswordHasher;
    }

    /// <summary>
    /// Returns <c>true</c> if <paramref name="storedValue"/> already appears to be an
    /// ASP.NET Core Identity password hash (preventing double-hashing).
    /// </summary>
    public static bool IsIdentityHash(string? storedValue) =>
        !string.IsNullOrWhiteSpace(storedValue) &&
        storedValue.StartsWith(IdentityHashPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Scans (and when <see cref="PasswordMigrationOptions.Execute"/> is <c>true</c>, hashes)
    /// plaintext passwords across <see cref="SuperKayyemDbContext.Accounts"/> and
    /// <see cref="SuperKayyemDbContext.AdminUsers"/> without logging any secrets.
    /// </summary>
    public async Task<PasswordMigrationReport> RunAsync(
        SuperKayyemDbContext context,
        PasswordMigrationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        options ??= new PasswordMigrationOptions();

        var report = new PasswordMigrationReport
        {
            ExecuteRequested = options.Execute
        };

        List<Account> accounts = await context.Accounts.ToListAsync(cancellationToken);
        foreach (Account account in accounts)
        {
            report.AccountsScanned++;
            if (string.IsNullOrWhiteSpace(account.Password))
            {
                report.EmptyOrMissingPasswords++;
                continue;
            }

            if (IsIdentityHash(account.Password))
            {
                report.AccountsAlreadyHashed++;
                continue;
            }

            report.AccountsPlaintext++;
            if (options.Execute)
            {
                account.Password = _accountPasswordHasher.HashPassword(account, account.Password);
                report.AccountsMigrated++;
            }
        }

        List<AdminUser> adminUsers = await context.AdminUsers.ToListAsync(cancellationToken);
        foreach (AdminUser adminUser in adminUsers)
        {
            report.AdminUsersScanned++;
            if (string.IsNullOrWhiteSpace(adminUser.Password))
            {
                report.EmptyOrMissingPasswords++;
                continue;
            }

            if (IsIdentityHash(adminUser.Password))
            {
                report.AdminUsersAlreadyHashed++;
                continue;
            }

            report.AdminUsersPlaintext++;
            if (options.Execute)
            {
                adminUser.Password = _adminPasswordHasher.HashPassword(adminUser, adminUser.Password);
                report.AdminUsersMigrated++;
            }
        }

        if (options.Execute && (report.AccountsMigrated > 0 || report.AdminUsersMigrated > 0))
        {
            await context.SaveChangesAsync(cancellationToken);
        }

        return report;
    }
}
