namespace SuperKayyem.Models;

using Microsoft.EntityFrameworkCore;
using MongoDB.EntityFrameworkCore.Extensions;
using SuperKayyem.Security;

public class SuperKayyemDbContext : DbContext
{
    private readonly IFieldEncryptionService? _encryptionService;
    private readonly IBlindIndexService? _blindIndexService;

    public SuperKayyemDbContext(
        DbContextOptions options,
        IFieldEncryptionService? encryptionService = null,
        IBlindIndexService? blindIndexService = null) : base(options)
    {
        _encryptionService = encryptionService;
        _blindIndexService = blindIndexService;
    }

    public DbSet<Story> Stories { get; set; }
    public DbSet<Account> Accounts { get; set; }
    public DbSet<AdminUser> AdminUsers { get; set; }
    public DbSet<Article> Articles { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Configure Story and its owned Pages and Ratings subdocuments
        modelBuilder.Entity<Story>(entity =>
        {
            entity.ToCollection("Stories");
            if (_encryptionService != null)
            {
                entity.Property(s => s.PdfUrl)
                    .HasConversion(EncryptedValueConverterFactory.CreateNullableStringConverter(_encryptionService, "Stories:Story:PdfUrl"));
            }

            entity.OwnsMany(s => s.Pages, page =>
            {
                if (_encryptionService != null)
                {
                    page.Property(p => p.Headline)
                        .HasConversion(EncryptedValueConverterFactory.CreateNullableStringConverter(_encryptionService, "Stories:StoryPageItem:Headline"));
                    page.Property(p => p.Content)
                        .HasConversion(EncryptedValueConverterFactory.CreateStringConverter(_encryptionService, "Stories:StoryPageItem:Content"));
                    page.Property(p => p.IllustrationUrl)
                        .HasConversion(EncryptedValueConverterFactory.CreateNullableStringConverter(_encryptionService, "Stories:StoryPageItem:IllustrationUrl"));
                }
            });

            entity.OwnsMany(s => s.Ratings, rating =>
            {
                if (_encryptionService != null)
                {
                    rating.Property(r => r.AccountName)
                        .HasConversion(EncryptedValueConverterFactory.CreateNullableStringConverter(_encryptionService, "Stories:StoryRating:AccountName"));
                }
            });
        });

        modelBuilder.Entity<Account>(entity =>
        {
            entity.ToCollection("Accounts");
            entity.Property(a => a.SubscriptionTier).IsRequired(false);
            entity.HasIndex(a => a.EmailHash);

            if (_encryptionService != null)
            {
                entity.Property(a => a.Email)
                    .HasConversion(EncryptedValueConverterFactory.CreateStringConverter(_encryptionService, "Accounts:Account:Email"));
                entity.Property(a => a.FirstName)
                    .HasConversion(EncryptedValueConverterFactory.CreateStringConverter(_encryptionService, "Accounts:Account:FirstName"));
                entity.Property(a => a.LastName)
                    .HasConversion(EncryptedValueConverterFactory.CreateStringConverter(_encryptionService, "Accounts:Account:LastName"));
                entity.Property(a => a.Gender)
                    .HasConversion(EncryptedValueConverterFactory.CreateStringConverter(_encryptionService, "Accounts:Account:Gender"));
                entity.Property(a => a.ProfilePictureUrl)
                    .HasConversion(EncryptedValueConverterFactory.CreateNullableStringConverter(_encryptionService, "Accounts:Account:ProfilePictureUrl"));
            }

            entity.OwnsMany(a => a.Children, child =>
            {
                var interestsProperty = child.Property(c => c.Interests).IsRequired(false);
                if (_encryptionService != null)
                {
                    child.Property(c => c.Name)
                        .HasConversion(EncryptedValueConverterFactory.CreateStringConverter(_encryptionService, "Accounts:Child:Name"));
                    child.Property(c => c.Gender)
                        .HasConversion(EncryptedValueConverterFactory.CreateNullableStringConverter(_encryptionService, "Accounts:Child:Gender"));
                    interestsProperty
                        .HasConversion(EncryptedValueConverterFactory.CreateStringListConverter(_encryptionService, "Accounts:Child:Interests"))
                        .Metadata.SetValueComparer(EncryptedValueConverterFactory.CreateStringListComparer());
                }
            });

            entity.OwnsMany(a => a.PurchasedStories, purchase =>
            {
                if (_encryptionService != null)
                {
                    purchase.Property(p => p.StoryTitle)
                        .HasConversion(EncryptedValueConverterFactory.CreateNullableStringConverter(_encryptionService, "Accounts:StoryPurchaseRecord:StoryTitle"));
                }
            });
        });

        modelBuilder.Entity<AdminUser>(entity =>
        {
            entity.ToCollection("admin_users");
            entity.HasIndex(u => u.EmailHash);

            if (_encryptionService != null)
            {
                entity.Property(u => u.Email)
                    .HasConversion(EncryptedValueConverterFactory.CreateStringConverter(_encryptionService, "admin_users:AdminUser:Email"));
                entity.Property(u => u.FullName)
                    .HasConversion(EncryptedValueConverterFactory.CreateStringConverter(_encryptionService, "admin_users:AdminUser:FullName"));
            }
        });

        modelBuilder.Entity<Article>(entity =>
        {
            entity.ToCollection("articles");

            if (_encryptionService != null)
            {
                entity.Property(a => a.AuthorEmail)
                    .HasConversion(EncryptedValueConverterFactory.CreateStringConverter(_encryptionService, "articles:Article:AuthorEmail"));
                entity.Property(a => a.AuthorName)
                    .HasConversion(EncryptedValueConverterFactory.CreateStringConverter(_encryptionService, "articles:Article:AuthorName"));
            }
        });
    }

    public override int SaveChanges()
    {
        SynchronizeEmailHashes();
        return base.SaveChanges();
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SynchronizeEmailHashes();
        return base.SaveChangesAsync(cancellationToken);
    }

    private void SynchronizeEmailHashes()
    {
        if (_blindIndexService == null)
        {
            return;
        }

        foreach (var entry in ChangeTracker.Entries<Account>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified &&
                !string.IsNullOrWhiteSpace(entry.Entity.Email))
            {
                entry.Entity.EmailHash = _blindIndexService.ComputeIndex(entry.Entity.Email);
            }
        }

        foreach (var entry in ChangeTracker.Entries<AdminUser>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified &&
                !string.IsNullOrWhiteSpace(entry.Entity.Email))
            {
                entry.Entity.EmailHash = _blindIndexService.ComputeIndex(entry.Entity.Email);
            }
        }
    }
}
