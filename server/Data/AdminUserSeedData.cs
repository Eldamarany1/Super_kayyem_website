using Microsoft.EntityFrameworkCore;
using SuperKayyem.Models;
using SuperKayyem.Security;

namespace SuperKayyem.Data
{
    public static class AdminUserSeedData
    {
        // =========================================================================
        // 🚨 [تعديل بيانات الـ SUPER ADMIN (ADMIN LEADER) من هنا مستقبلاً] 🚨
        // CHANGE SUPER ADMIN EMAIL & PASSWORD HERE WHEN UPDATING TO PRODUCTION:
        // =========================================================================
        public const string SuperAdminEmail = "AdminLeader123@gmail.com";
        public const string SuperAdminPassword = "Admin12345";
        public const string SuperAdminDisplayName = "Admin Leader (قائد الفريق)";
        // =========================================================================

        public static async Task EnsureSuperAdminSeededAsync(SuperKayyemDbContext context, CancellationToken ct = default)
        {
            var normalizedEmail = SuperAdminEmail.Trim().ToLowerInvariant();

            var existingLeader = await context.AdminUsers
                .FirstOrDefaultAsync(u => u.Email != null && u.Email.ToLower() == normalizedEmail, ct);

            if (existingLeader == null)
            {
                bool hasAnyUsers = await context.AdminUsers.AnyAsync(ct);
                int nextId = hasAnyUsers ? (await context.AdminUsers.MaxAsync(u => u.Id, ct)) + 1 : 1;

                var leader = new AdminUser
                {
                    Id = nextId,
                    FullName = SuperAdminDisplayName,
                    Email = SuperAdminEmail.Trim(),
                    Password = PasswordHasherHelper.HashPassword(SuperAdminPassword),
                    Role = "SuperAdmin",
                    Status = "Approved",
                    RequestedAt = DateTime.UtcNow,
                    ReviewedAt = DateTime.UtcNow
                };

                await context.AdminUsers.AddAsync(leader, ct);
                await context.SaveChangesAsync(ct);
            }
            else
            {
                bool modified = false;

                if (existingLeader.Role != "SuperAdmin")
                {
                    existingLeader.Role = "SuperAdmin";
                    modified = true;
                }

                if (existingLeader.Status != "Approved")
                {
                    existingLeader.Status = "Approved";
                    modified = true;
                }

                // Automatically migrate plaintext passwords or synchronize changed SuperAdmin password
                if (!PasswordHasherHelper.IsHashed(existingLeader.Password) ||
                    !PasswordHasherHelper.VerifyPassword(SuperAdminPassword, existingLeader.Password))
                {
                    existingLeader.Password = PasswordHasherHelper.HashPassword(SuperAdminPassword);
                    modified = true;
                }

                if (existingLeader.FullName != SuperAdminDisplayName)
                {
                    existingLeader.FullName = SuperAdminDisplayName;
                    modified = true;
                }

                if (modified)
                {
                    await context.SaveChangesAsync(ct);
                }
            }
        }

        /// <summary>
        /// Migrates all existing plaintext passwords in both admin_users and Accounts collections
        /// to PBKDF2-HMAC-SHA256 hashes. Returns the total number of migrated documents.
        /// </summary>
        public static async Task<int> MigratePlaintextPasswordsAsync(SuperKayyemDbContext context, CancellationToken ct = default)
        {
            int migratedCount = 0;

            var adminUsers = await context.AdminUsers.ToListAsync(ct);
            foreach (var admin in adminUsers)
            {
                if (!string.IsNullOrEmpty(admin.Password) && !PasswordHasherHelper.IsHashed(admin.Password))
                {
                    admin.Password = PasswordHasherHelper.HashPassword(admin.Password);
                    migratedCount++;
                }
            }

            var accounts = await context.Accounts.ToListAsync(ct);
            foreach (var account in accounts)
            {
                if (!string.IsNullOrEmpty(account.Password) && !PasswordHasherHelper.IsHashed(account.Password))
                {
                    account.Password = PasswordHasherHelper.HashPassword(account.Password);
                    migratedCount++;
                }
            }

            if (migratedCount > 0)
            {
                await context.SaveChangesAsync(ct);
            }

            return migratedCount;
        }
    }
}
