using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace SuperKayyem.Security.Migration;

/// <summary>
/// Standalone, idempotent BSON migration utility that audits and backfills field-level
/// AES-256-GCM encryption and HMAC-SHA256 blind indexes across legacy MongoDB documents.
/// </summary>
public sealed partial class LegacyEncryptionMigrator
{
    private const string AccountsCollection = "Accounts";
    private const string AdminUsersCollection = "admin_users";
    private const string StoriesCollection = "Stories";
    private const string ArticlesCollection = "articles";

    private static readonly string[] OrderedCollections =
    [
        AccountsCollection,
        AdminUsersCollection,
        StoriesCollection,
        ArticlesCollection
    ];

    private readonly IMongoDatabase _database;
    private readonly IFieldEncryptionService _encryptionService;
    private readonly IBlindIndexService _blindIndexService;

    public LegacyEncryptionMigrator(
        IMongoDatabase database,
        IFieldEncryptionService encryptionService,
        IBlindIndexService blindIndexService)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(encryptionService);
        ArgumentNullException.ThrowIfNull(blindIndexService);

        _database = database;
        _encryptionService = encryptionService;
        _blindIndexService = blindIndexService;
    }

    public async Task<MigrationReport> RunAsync(MigrationOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.BatchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "BatchSize must be positive.");
        }

        string actualDbName = _database.DatabaseNamespace.DatabaseName;
        var report = new MigrationReport
        {
            ExecuteRequested = options.Execute,
            DatabaseName = actualDbName
        };

        // Always perform a full dry-run audit pass first (zero writes).
        foreach (string collectionName in OrderedCollections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectionMigrationStats stats = await AuditCollectionAsync(collectionName, options.BatchSize, cancellationToken);
            report.Collections.Add(stats);
        }

        if (!options.Execute)
        {
            return report;
        }

        // Execution safety gates: database name confirmation & zero blockers.
        if (!string.Equals(options.ConfirmDatabaseName, options.ExpectedDatabaseName, StringComparison.Ordinal) ||
            !string.Equals(actualDbName, options.ExpectedDatabaseName, StringComparison.Ordinal))
        {
            report.BlockerReason =
                $"Database confirmation failed: expected '{options.ExpectedDatabaseName}', confirmed '{options.ConfirmDatabaseName}', connected '{actualDbName}'.";
            return report;
        }

        if (report.TotalMalformedFields > 0 || report.TotalDuplicateEmails > 0)
        {
            report.BlockerReason =
                $"Dry-run detected blockers (malformed={report.TotalMalformedFields}, duplicateEmails={report.TotalDuplicateEmails}).";
            return report;
        }

        Dictionary<string, BsonValue> checkpoints = LoadCheckpoints(options.CheckpointFilePath);

        foreach (CollectionMigrationStats stats in report.Collections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ExecuteCollectionMigrationAsync(
                stats,
                options.BatchSize,
                checkpoints,
                options.CheckpointFilePath,
                cancellationToken);
        }

        report.ExecutedWrites = true;
        return report;
    }

    private async Task<CollectionMigrationStats> AuditCollectionAsync(
        string collectionName,
        int batchSize,
        CancellationToken cancellationToken)
    {
        IMongoCollection<BsonDocument> collection = _database.GetCollection<BsonDocument>(collectionName);
        long totalDocs = await collection.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: cancellationToken);

        var stats = new CollectionMigrationStats
        {
            CollectionName = collectionName,
            RootDocuments = totalDocs
        };

        var seenEmailHashes = new HashSet<string>(StringComparer.Ordinal);
        BsonValue? lastId = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<BsonDocument> batch = await FetchNextBatchAsync(collection, lastId, batchSize, cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            foreach (BsonDocument doc in batch)
            {
                stats.DocumentsScanned++;
                DocumentPlan plan = AnalyzeDocument(collectionName, doc, stats, seenEmailHashes);
                if (plan.HasWrites && !plan.HasMalformed)
                {
                    stats.DocumentsEligibleForMigration++;
                }

                lastId = doc["_id"];
            }
        }

        return stats;
    }

    private async Task ExecuteCollectionMigrationAsync(
        CollectionMigrationStats stats,
        int batchSize,
        Dictionary<string, BsonValue> checkpoints,
        string? checkpointFilePath,
        CancellationToken cancellationToken)
    {
        IMongoCollection<BsonDocument> collection = _database.GetCollection<BsonDocument>(stats.CollectionName);
        BsonValue? lastId = checkpoints.TryGetValue(stats.CollectionName, out BsonValue? saved) ? saved : null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<BsonDocument> batch = await FetchNextBatchAsync(collection, lastId, batchSize, cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            foreach (BsonDocument doc in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                BsonValue docId = doc["_id"];
                string docIdText = FormatDocId(docId);

                // Use isolated scratch stats during write pass so audit counters are not double-counted.
                var scratchStats = new CollectionMigrationStats { CollectionName = stats.CollectionName };
                DocumentPlan plan = AnalyzeDocument(stats.CollectionName, doc, scratchStats, seenEmailHashes: null);

                if (plan.HasMalformed)
                {
                    stats.DocumentsFailed++;
                    stats.QuarantinedItems.AddRange(scratchStats.QuarantinedItems);
                    lastId = docId;
                    SaveCheckpoint(checkpoints, stats.CollectionName, lastId, checkpointFilePath);
                    continue;
                }

                if (plan.HasWrites)
                {
                    bool updated = await ApplyWithOptimisticConcurrencyAndVerifyAsync(
                        collection,
                        stats,
                        docId,
                        docIdText,
                        plan,
                        cancellationToken);

                    if (!updated)
                    {
                        lastId = docId;
                        SaveCheckpoint(checkpoints, stats.CollectionName, lastId, checkpointFilePath);
                        continue;
                    }
                }

                lastId = docId;
                SaveCheckpoint(checkpoints, stats.CollectionName, lastId, checkpointFilePath);
            }
        }
    }

    private async Task<bool> ApplyWithOptimisticConcurrencyAndVerifyAsync(
        IMongoCollection<BsonDocument> collection,
        CollectionMigrationStats stats,
        BsonValue docId,
        string docIdText,
        DocumentPlan plan,
        CancellationToken cancellationToken)
    {
        var filters = new List<FilterDefinition<BsonDocument>>
        {
            Builders<BsonDocument>.Filter.Eq("_id", docId)
        };

        var updateDefs = new List<UpdateDefinition<BsonDocument>>();
        foreach (FieldMutation mutation in plan.Mutations)
        {
            updateDefs.Add(Builders<BsonDocument>.Update.Set(mutation.FieldPath, mutation.NewValue));
            filters.Add(mutation.OriginalExisted
                ? Builders<BsonDocument>.Filter.Eq(mutation.FieldPath, mutation.OriginalValue)
                : Builders<BsonDocument>.Filter.Exists(mutation.FieldPath, false));
        }

        UpdateResult result = await collection.UpdateOneAsync(
            Builders<BsonDocument>.Filter.And(filters),
            Builders<BsonDocument>.Update.Combine(updateDefs),
            cancellationToken: cancellationToken);

        if (result.ModifiedCount == 0)
        {
            stats.ConcurrencyConflicts++;
            return false;
        }

        // Post-update verification: re-read document and confirm all targeted fields decrypt and EmailHash matches.
        BsonDocument? updatedDoc = await collection
            .Find(Builders<BsonDocument>.Filter.Eq("_id", docId))
            .FirstOrDefaultAsync(cancellationToken);

        if (updatedDoc is null || !VerifyUpdatedDocument(stats.CollectionName, updatedDoc))
        {
            stats.DocumentsFailed++;
            stats.QuarantinedItems.Add(new QuarantinedItem(
                stats.CollectionName,
                docIdText,
                "*",
                "PostUpdateVerificationFailed"));
            return false;
        }

        stats.DocumentsModified++;
        return true;
    }

    private static async Task<List<BsonDocument>> FetchNextBatchAsync(
        IMongoCollection<BsonDocument> collection,
        BsonValue? lastId,
        int batchSize,
        CancellationToken cancellationToken)
    {
        FilterDefinition<BsonDocument> filter = lastId is null
            ? FilterDefinition<BsonDocument>.Empty
            : Builders<BsonDocument>.Filter.Gt("_id", lastId);

        return await collection
            .Find(filter)
            .Sort(Builders<BsonDocument>.Sort.Ascending("_id"))
            .Limit(batchSize)
            .ToListAsync(cancellationToken);
    }

    private DocumentPlan AnalyzeDocument(
        string collectionName,
        BsonDocument doc,
        CollectionMigrationStats stats,
        HashSet<string>? seenEmailHashes)
    {
        var plan = new DocumentPlan();
        string docId = doc.Contains("_id") ? FormatDocId(doc["_id"]) : "<missing>";

        switch (collectionName)
        {
            case AccountsCollection:
                AnalyzeAccountsDocument(doc, docId, stats, plan, seenEmailHashes);
                break;
            case AdminUsersCollection:
                AnalyzeAdminUsersDocument(doc, docId, stats, plan, seenEmailHashes);
                break;
            case StoriesCollection:
                AnalyzeStoriesDocument(doc, docId, stats, plan);
                break;
            case ArticlesCollection:
                AnalyzeArticlesDocument(doc, docId, stats, plan);
                break;
        }

        return plan;
    }

    private void AnalyzeAccountsDocument(
        BsonDocument doc,
        string docId,
        CollectionMigrationStats stats,
        DocumentPlan plan,
        HashSet<string>? seenEmailHashes)
    {
        string? plaintextEmail = InspectStringField(
            AccountsCollection, doc, docId, "Email", "Email", "Accounts:Account:Email", stats, plan);

        InspectEmailHash(AccountsCollection, doc, plaintextEmail, stats, plan, seenEmailHashes);

        InspectStringField(AccountsCollection, doc, docId, "FirstName", "FirstName", "Accounts:Account:FirstName", stats, plan);
        InspectStringField(AccountsCollection, doc, docId, "LastName", "LastName", "Accounts:Account:LastName", stats, plan);
        InspectStringField(AccountsCollection, doc, docId, "Gender", "Gender", "Accounts:Account:Gender", stats, plan);
        InspectStringField(AccountsCollection, doc, docId, "ProfilePictureUrl", "ProfilePictureUrl", "Accounts:Account:ProfilePictureUrl", stats, plan);

        if (doc.TryGetValue("Children", out BsonValue childrenVal) && childrenVal is BsonArray children)
        {
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] is not BsonDocument childDoc)
                {
                    continue;
                }

                string prefix = $"Children.{i}";
                InspectStringField(AccountsCollection, childDoc, docId, "Name", $"{prefix}.Name", "Accounts:Child:Name", stats, plan);
                InspectStringField(AccountsCollection, childDoc, docId, "Gender", $"{prefix}.Gender", "Accounts:Child:Gender", stats, plan);
                InspectStringListField(AccountsCollection, childDoc, docId, "Interests", $"{prefix}.Interests", "Accounts:Child:Interests", stats, plan);
            }
        }

        if (doc.TryGetValue("PurchasedStories", out BsonValue purchasesVal) && purchasesVal is BsonArray purchases)
        {
            for (int i = 0; i < purchases.Count; i++)
            {
                if (purchases[i] is not BsonDocument purchaseDoc)
                {
                    continue;
                }

                InspectStringField(
                    AccountsCollection,
                    purchaseDoc,
                    docId,
                    "StoryTitle",
                    $"PurchasedStories.{i}.StoryTitle",
                    "Accounts:StoryPurchaseRecord:StoryTitle",
                    stats,
                    plan);
            }
        }
    }

    private void AnalyzeAdminUsersDocument(
        BsonDocument doc,
        string docId,
        CollectionMigrationStats stats,
        DocumentPlan plan,
        HashSet<string>? seenEmailHashes)
    {
        string? plaintextEmail = InspectStringField(
            AdminUsersCollection, doc, docId, "Email", "Email", "admin_users:AdminUser:Email", stats, plan);

        InspectEmailHash(AdminUsersCollection, doc, plaintextEmail, stats, plan, seenEmailHashes);

        InspectStringField(AdminUsersCollection, doc, docId, "FullName", "FullName", "admin_users:AdminUser:FullName", stats, plan);
    }

    private void AnalyzeStoriesDocument(
        BsonDocument doc,
        string docId,
        CollectionMigrationStats stats,
        DocumentPlan plan)
    {
        InspectStringField(StoriesCollection, doc, docId, "PdfUrl", "PdfUrl", "Stories:Story:PdfUrl", stats, plan);

        if (doc.TryGetValue("Pages", out BsonValue pagesVal) && pagesVal is BsonArray pages)
        {
            for (int i = 0; i < pages.Count; i++)
            {
                if (pages[i] is not BsonDocument pageDoc)
                {
                    continue;
                }

                string prefix = $"Pages.{i}";
                InspectStringField(StoriesCollection, pageDoc, docId, "Headline", $"{prefix}.Headline", "Stories:StoryPageItem:Headline", stats, plan);
                InspectStringField(StoriesCollection, pageDoc, docId, "Content", $"{prefix}.Content", "Stories:StoryPageItem:Content", stats, plan);
                InspectStringField(StoriesCollection, pageDoc, docId, "IllustrationUrl", $"{prefix}.IllustrationUrl", "Stories:StoryPageItem:IllustrationUrl", stats, plan);
            }
        }

        if (doc.TryGetValue("Ratings", out BsonValue ratingsVal) && ratingsVal is BsonArray ratings)
        {
            for (int i = 0; i < ratings.Count; i++)
            {
                if (ratings[i] is not BsonDocument ratingDoc)
                {
                    continue;
                }

                InspectStringField(
                    StoriesCollection,
                    ratingDoc,
                    docId,
                    "AccountName",
                    $"Ratings.{i}.AccountName",
                    "Stories:StoryRating:AccountName",
                    stats,
                    plan);
            }
        }
    }

    private void AnalyzeArticlesDocument(
        BsonDocument doc,
        string docId,
        CollectionMigrationStats stats,
        DocumentPlan plan)
    {
        InspectStringField(ArticlesCollection, doc, docId, "AuthorEmail", "AuthorEmail", "articles:Article:AuthorEmail", stats, plan);
        InspectStringField(ArticlesCollection, doc, docId, "AuthorName", "AuthorName", "articles:Article:AuthorName", stats, plan);
    }

    private string? InspectStringField(
        string collectionName,
        BsonDocument container,
        string docId,
        string propertyName,
        string fieldPath,
        string aad,
        CollectionMigrationStats stats,
        DocumentPlan plan)
    {
        stats.TargetedFields++;

        if (!container.TryGetValue(propertyName, out BsonValue rawValue) || rawValue.IsBsonNull)
        {
            stats.NullFields++;
            return null;
        }

        if (!rawValue.IsString)
        {
            stats.EncryptedMalformedFields++;
            plan.HasMalformed = true;
            stats.QuarantinedItems.Add(new QuarantinedItem(collectionName, docId, fieldPath, $"UnexpectedBsonType:{rawValue.BsonType}"));
            return null;
        }

        string text = rawValue.AsString;
        if (HasVersionPrefix(text))
        {
            try
            {
                EncryptedPayload.Parse(text);
                string decrypted = _encryptionService.Decrypt(text, aad);
                stats.EncryptedValidFields++;
                return decrypted;
            }
            catch (CryptographicException)
            {
                stats.EncryptedMalformedFields++;
                plan.HasMalformed = true;
                stats.QuarantinedItems.Add(new QuarantinedItem(collectionName, docId, fieldPath, "MalformedOrUndecryptablePayload"));
                return null;
            }
        }

        stats.PlaintextFields++;
        string encrypted = _encryptionService.Encrypt(text, aad);
        plan.Mutations.Add(new FieldMutation(fieldPath, OriginalExisted: true, rawValue, new BsonString(encrypted)));
        return text;
    }

    private void InspectStringListField(
        string collectionName,
        BsonDocument container,
        string docId,
        string propertyName,
        string fieldPath,
        string aad,
        CollectionMigrationStats stats,
        DocumentPlan plan)
    {
        stats.TargetedFields++;

        if (!container.TryGetValue(propertyName, out BsonValue rawValue) || rawValue.IsBsonNull)
        {
            stats.NullFields++;
            return;
        }

        if (rawValue.IsString)
        {
            string text = rawValue.AsString;
            if (HasVersionPrefix(text))
            {
                try
                {
                    EncryptedPayload.Parse(text);
                    string decryptedJson = _encryptionService.Decrypt(text, aad);
                    _ = JsonSerializer.Deserialize<List<string>>(decryptedJson);
                    stats.EncryptedValidFields++;
                    return;
                }
                catch (Exception ex) when (ex is CryptographicException or JsonException)
                {
                    stats.EncryptedMalformedFields++;
                    plan.HasMalformed = true;
                    stats.QuarantinedItems.Add(new QuarantinedItem(collectionName, docId, fieldPath, "MalformedEncryptedListPayload"));
                    return;
                }
            }

            stats.EncryptedMalformedFields++;
            plan.HasMalformed = true;
            stats.QuarantinedItems.Add(new QuarantinedItem(collectionName, docId, fieldPath, "UnexpectedPlaintextStringForList"));
            return;
        }

        if (rawValue is BsonArray bsonArray)
        {
            var items = new List<string>(bsonArray.Count);
            foreach (BsonValue item in bsonArray)
            {
                if (!item.IsString)
                {
                    stats.EncryptedMalformedFields++;
                    plan.HasMalformed = true;
                    stats.QuarantinedItems.Add(new QuarantinedItem(collectionName, docId, fieldPath, $"NonStringListItem:{item.BsonType}"));
                    return;
                }

                items.Add(item.AsString);
            }

            stats.PlaintextFields++;
            string json = JsonSerializer.Serialize(items);
            string encrypted = _encryptionService.Encrypt(json, aad);
            plan.Mutations.Add(new FieldMutation(fieldPath, OriginalExisted: true, rawValue, new BsonString(encrypted)));
            return;
        }

        stats.EncryptedMalformedFields++;
        plan.HasMalformed = true;
        stats.QuarantinedItems.Add(new QuarantinedItem(collectionName, docId, fieldPath, $"UnexpectedBsonType:{rawValue.BsonType}"));
    }

    private void InspectEmailHash(
        string collectionName,
        BsonDocument doc,
        string? plaintextEmail,
        CollectionMigrationStats stats,
        DocumentPlan plan,
        HashSet<string>? seenEmailHashes)
    {
        if (string.IsNullOrWhiteSpace(plaintextEmail))
        {
            return;
        }

        string expectedHash = _blindIndexService.ComputeIndex(plaintextEmail);
        if (seenEmailHashes is not null && !seenEmailHashes.Add(expectedHash))
        {
            stats.DuplicateNormalizedEmails++;
        }

        bool existed = doc.TryGetValue("EmailHash", out BsonValue existingVal);
        bool matches = existed && existingVal.IsString && string.Equals(existingVal.AsString, expectedHash, StringComparison.Ordinal);

        if (!matches)
        {
            stats.MissingEmailHashCount++;
            plan.Mutations.Add(new FieldMutation("EmailHash", existed, existed ? existingVal : BsonNull.Value, new BsonString(expectedHash)));
        }
    }

    private bool VerifyUpdatedDocument(string collectionName, BsonDocument doc)
    {
        var verifyStats = new CollectionMigrationStats { CollectionName = collectionName };
        var verifyPlan = new DocumentPlan();
        AnalyzeDocument(collectionName, doc, verifyStats, seenEmailHashes: null);

        return !verifyPlan.HasMalformed &&
               verifyStats.PlaintextFields == 0 &&
               verifyStats.EncryptedMalformedFields == 0 &&
               verifyStats.MissingEmailHashCount == 0;
    }

    private static bool HasVersionPrefix(string value) => VersionPrefixRegex().IsMatch(value);

    [GeneratedRegex("^v\\d+:", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPrefixRegex();

    private static string FormatDocId(BsonValue id) => id.ToString() ?? "<null>";

    private static Dictionary<string, BsonValue> LoadCheckpoints(string? checkpointFilePath)
    {
        var result = new Dictionary<string, BsonValue>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(checkpointFilePath) || !File.Exists(checkpointFilePath))
        {
            return result;
        }

        string json = File.ReadAllText(checkpointFilePath);
        Dictionary<string, string>? raw = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        if (raw is null)
        {
            return result;
        }

        foreach ((string key, string bsonJson) in raw)
        {
            result[key] = BsonSerializer.Deserialize<BsonValue>(bsonJson);
        }

        return result;
    }

    private static void SaveCheckpoint(
        Dictionary<string, BsonValue> checkpoints,
        string collectionName,
        BsonValue lastId,
        string? checkpointFilePath)
    {
        if (string.IsNullOrWhiteSpace(checkpointFilePath))
        {
            return;
        }

        checkpoints[collectionName] = lastId;
        var serializable = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, BsonValue val) in checkpoints)
        {
            serializable[key] = val.ToJson();
        }

        string? directory = Path.GetDirectoryName(checkpointFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(checkpointFilePath, JsonSerializer.Serialize(serializable));
    }

    private sealed record FieldMutation(
        string FieldPath,
        bool OriginalExisted,
        BsonValue OriginalValue,
        BsonValue NewValue);

    private sealed class DocumentPlan
    {
        public List<FieldMutation> Mutations { get; } = [];

        public bool HasMalformed { get; set; }

        public bool HasWrites => Mutations.Count > 0;
    }
}
