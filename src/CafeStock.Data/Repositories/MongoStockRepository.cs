using System.Text.RegularExpressions;
using CafeStock.Data.Models;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace CafeStock.Data.Repositories;

public interface IStockRepository
{
    Task EnsureInitializedAsync(CancellationToken ct = default);
    Task<bool> PingAsync(CancellationToken ct = default);
    Task<IReadOnlyList<StockItem>> ListItemsAsync(string? search, string? category, CancellationToken ct = default);
    Task<StockItem?> GetItemByIdAsync(string id, CancellationToken ct = default);
    Task<StockItem> CreateItemAsync(StockItem item, CancellationToken ct = default);
    Task<StockItem?> UpdateItemAsync(string id, UpdateStockItemRequest req, DateTime updatedAt, CancellationToken ct = default);
    Task<bool> DeleteItemAsync(string id, CancellationToken ct = default);
    Task<(StockItem? Item, decimal PreviousQuantity, decimal Delta)> AdjustQuantityAsync(
        string id, string mode, decimal amount, DateTime updatedAt, CancellationToken ct = default);
    Task AddMovementAsync(StockMovement movement, CancellationToken ct = default);
    Task<IReadOnlyList<StockMovement>> ListMovementsAsync(string? itemId, int limit, CancellationToken ct = default);
    Task<long> CountItemsAsync(CancellationToken ct = default);
}

public sealed class MongoStockRepository : IStockRepository
{
    private readonly IMongoDatabase _database;
    private readonly IMongoCollection<StockItem> _items;
    private readonly IMongoCollection<StockMovement> _movements;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _initialized;

    public MongoStockRepository(IOptions<MongoDbOptions> options)
    {
        var cfg = options.Value;
        var settings = MongoClientSettings.FromConnectionString(cfg.ConnectionString);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(5);
        settings.ConnectTimeout = TimeSpan.FromSeconds(5);

        var client = new MongoClient(settings);
        _database = client.GetDatabase(cfg.DatabaseName);
        _items = _database.GetCollection<StockItem>("stock_items");
        _movements = _database.GetCollection<StockMovement>("stock_movements");
    }

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        if (_initialized) return;

        await _initLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;

            await _items.Indexes.CreateOneAsync(
                new CreateIndexModel<StockItem>(
                    Builders<StockItem>.IndexKeys.Ascending(x => x.Sku),
                    new CreateIndexOptions { Unique = true, Name = "ux_stock_items_sku" }),
                cancellationToken: ct);

            await _movements.Indexes.CreateManyAsync(
                [
                    new CreateIndexModel<StockMovement>(
                        Builders<StockMovement>.IndexKeys.Descending(x => x.CreatedAt),
                        new CreateIndexOptions { Name = "ix_movements_created_at" }),
                    new CreateIndexModel<StockMovement>(
                        Builders<StockMovement>.IndexKeys.Ascending(x => x.ItemId),
                        new CreateIndexOptions { Name = "ix_movements_item_id" })
                ],
                cancellationToken: ct);

            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
            await _database.RunCommandAsync<BsonDocument>(
                new BsonDocument("ping", 1),
                cancellationToken: timeoutCts.Token);
            return true;
        }
        catch (Exception ex) when (ex is MongoException or OperationCanceledException or TimeoutException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<StockItem>> ListItemsAsync(string? search, string? category, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);

        var fb = Builders<StockItem>.Filter;
        var filters = new List<FilterDefinition<StockItem>>();

        if (!string.IsNullOrWhiteSpace(category))
            filters.Add(fb.Eq(x => x.Category, category));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var regex = new BsonRegularExpression(Regex.Escape(search.Trim()), "i");
            filters.Add(fb.Or(
                fb.Regex(x => x.Name, regex),
                fb.Regex(x => x.Sku, regex),
                fb.Regex(x => x.Supplier, regex)));
        }

        var filter = filters.Count == 0 ? fb.Empty : fb.And(filters);
        return await _items.Find(filter).SortBy(x => x.Name).ToListAsync(ct);
    }

    public async Task<StockItem?> GetItemByIdAsync(string id, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        return await _items.Find(x => x.Id == id).FirstOrDefaultAsync(ct);
    }

    public async Task<StockItem> CreateItemAsync(StockItem item, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        try
        {
            await _items.InsertOneAsync(item, cancellationToken: ct);
            return item;
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            throw new DomainException(409, $"SKU '{item.Sku}' already exists.");
        }
    }

    public async Task<StockItem?> UpdateItemAsync(
        string id, UpdateStockItemRequest req, DateTime updatedAt, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        var update = Builders<StockItem>.Update
            .Set(x => x.Name, req.Name!)
            .Set(x => x.Category, req.Category!)
            .Set(x => x.Unit, req.Unit!)
            .Set(x => x.ReorderLevel, req.ReorderLevel)
            .Set(x => x.UnitPrice, req.UnitPrice)
            .Set(x => x.Supplier, req.Supplier ?? string.Empty)
            .Set(x => x.UpdatedAt, updatedAt);

        return await _items.FindOneAndUpdateAsync(
            x => x.Id == id,
            update,
            new FindOneAndUpdateOptions<StockItem> { ReturnDocument = ReturnDocument.After },
            ct);
    }

    public async Task<bool> DeleteItemAsync(string id, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        var result = await _items.DeleteOneAsync(x => x.Id == id, ct);
        return result.DeletedCount > 0;
    }

    public async Task<(StockItem? Item, decimal PreviousQuantity, decimal Delta)> AdjustQuantityAsync(
        string id, string mode, decimal amount, DateTime updatedAt, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);

        if (mode == "set")
        {
            var before = await _items.FindOneAndUpdateAsync(
                x => x.Id == id,
                Builders<StockItem>.Update
                    .Set(x => x.Quantity, amount)
                    .Set(x => x.UpdatedAt, updatedAt),
                new FindOneAndUpdateOptions<StockItem> { ReturnDocument = ReturnDocument.Before },
                ct);

            if (before is null) return (null, 0m, 0m);

            var setDelta = amount - before.Quantity;
            var previousQty = before.Quantity;
            before.Quantity = amount;
            before.UpdatedAt = updatedAt;
            return (before, previousQty, setDelta);
        }

        var delta = mode == "in" ? amount : -amount;
        var fb = Builders<StockItem>.Filter;
        var filter = delta < 0
            ? fb.And(fb.Eq(x => x.Id, id), fb.Gte(x => x.Quantity, amount))
            : fb.Eq(x => x.Id, id);

        var after = await _items.FindOneAndUpdateAsync(
            filter,
            Builders<StockItem>.Update
                .Inc(x => x.Quantity, delta)
                .Set(x => x.UpdatedAt, updatedAt),
            new FindOneAndUpdateOptions<StockItem> { ReturnDocument = ReturnDocument.After },
            ct);

        return after is null ? (null, 0m, delta) : (after, after.Quantity - delta, delta);
    }

    public async Task AddMovementAsync(StockMovement movement, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        await _movements.InsertOneAsync(movement, cancellationToken: ct);
    }

    public async Task<IReadOnlyList<StockMovement>> ListMovementsAsync(string? itemId, int limit, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        var filter = string.IsNullOrWhiteSpace(itemId)
            ? Builders<StockMovement>.Filter.Empty
            : Builders<StockMovement>.Filter.Eq(x => x.ItemId, itemId);

        return await _movements.Find(filter)
            .SortByDescending(x => x.CreatedAt)
            .Limit(limit)
            .ToListAsync(ct);
    }

    public async Task<long> CountItemsAsync(CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct);
        return await _items.CountDocumentsAsync(Builders<StockItem>.Filter.Empty, cancellationToken: ct);
    }
}
