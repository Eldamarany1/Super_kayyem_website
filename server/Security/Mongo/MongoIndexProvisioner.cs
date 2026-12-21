using MongoDB.Bson;
using MongoDB.Driver;

namespace SuperKayyem.Security.Mongo;

/// <summary>
/// Provisions unique partial indexes on <c>EmailHash</c> for <c>Accounts</c> and <c>admin_users</c>.
/// Note: Must only be executed against isolated test databases or after explicit operator approval on production-like databases.
/// </summary>
public static class MongoIndexProvisioner
{
    public const string AccountsEmailHashIndexName = "ux_Accounts_EmailHash";
    public const string AdminUsersEmailHashIndexName = "ux_admin_users_EmailHash";

    public static async Task EnsureEmailHashIndexesAsync(IMongoDatabase database, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);

        await EnsureUniquePartialEmailHashIndexAsync(
            database.GetCollection<BsonDocument>("Accounts"),
            AccountsEmailHashIndexName,
            cancellationToken);

        await EnsureUniquePartialEmailHashIndexAsync(
            database.GetCollection<BsonDocument>("admin_users"),
            AdminUsersEmailHashIndexName,
            cancellationToken);
    }

    private static async Task EnsureUniquePartialEmailHashIndexAsync(
        IMongoCollection<BsonDocument> collection,
        string indexName,
        CancellationToken cancellationToken)
    {
        var keys = Builders<BsonDocument>.IndexKeys.Ascending("EmailHash");
        var partialFilter = new BsonDocument("EmailHash", new BsonDocument
        {
            { "$type", "string" },
            { "$gt", "" }
        });

        var options = new CreateIndexOptions<BsonDocument>
        {
            Name = indexName,
            Unique = true,
            PartialFilterExpression = partialFilter
        };

        await collection.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(keys, options), cancellationToken: cancellationToken);
    }
}
