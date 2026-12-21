using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SuperKayyem.Models;
using SuperKayyem.Security;

namespace SuperKayyem.Data
{
    public static class AdminUserSeedData
    {
        public const string SuperAdminEmail = "AdminLeader123@gmail.com";
        public const string SuperAdminDisplayName = "Admin Leader (قائد الفريق)";

        public static async Task EnsureSuperAdminSeededAsync(
            SuperKayyemDbContext context,
            CancellationToken ct = default,
            IBlindIndexService? blindIndexService = null,
            IConfiguration? configuration = null,
            IPasswordHasher<AdminUser>? passwordHasher = null)
        {
            string? configuredEmail = configuration?["SeedAdmin:Email"];
            string? configuredPassword = configuration?["SeedAdmin:Password"];

            if (string.IsNullOrWhiteSpace(configuredEmail) || string.IsNullOrWhiteSpace(configuredPassword))
            {
                return;
            }

            var normalizedEmail = configuredEmail.Trim().ToLowerInvariant();
            string? emailHash = blindIndexService?.ComputeIndex(normalizedEmail);

            // Use EmailHash blind index when IBlindIndexService is available; fall back to plaintext Email only for legacy unit tests without DI.
            var existingLeader = emailHash != null
                ? await context.AdminUsers.FirstOrDefaultAsync(u => u.EmailHash == emailHash, ct)
                : await context.AdminUsers.FirstOrDefaultAsync(u => u.Email != null && u.Email.ToLower() == normalizedEmail, ct);

            if (existingLeader == null)
            {
                bool hasAnyUsers = await context.AdminUsers.AnyAsync(ct);
                int nextId = hasAnyUsers ? (await context.AdminUsers.MaxAsync(u => u.Id, ct)) + 1 : 1;

                var hasher = passwordHasher ?? new PasswordHasher<AdminUser>();
                var leader = new AdminUser
                {
                    Id = nextId,
                    FullName = SuperAdminDisplayName,
                    Email = normalizedEmail,
                    EmailHash = emailHash ?? string.Empty,
                    Role = "SuperAdmin",
                    Status = "Approved",
                    RequestedAt = DateTime.UtcNow,
                    ReviewedAt = DateTime.UtcNow
                };
                leader.Password = hasher.HashPassword(leader, configuredPassword);

                await context.AdminUsers.AddAsync(leader, ct);
                await context.SaveChangesAsync(ct);
            }
            else
            {
                bool modified = false;

                if (emailHash != null && existingLeader.EmailHash != emailHash)
                {
                    existingLeader.EmailHash = emailHash;
                    modified = true;
                }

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

                if (modified)
                {
                    await context.SaveChangesAsync(ct);
                }
            }
        }
    }
}
