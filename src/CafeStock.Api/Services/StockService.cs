using System.Text.RegularExpressions;
using CafeStock.Api.Data;
using CafeStock.Api.Models;
using Microsoft.Extensions.Options;
using MongoDB.Bson;

namespace CafeStock.Api.Services;

public sealed partial class StockService(
    IStockRepository repo,
    IOptions<MongoDbOptions> mongoOptions,
    ILogger<StockService> logger)
{
    private const decimal MaxNumericValue = 1_000_000m;
    private readonly SemaphoreSlim _seedLock = new(1, 1);
    private volatile bool _seedChecked;

    [GeneratedRegex("^[A-Z0-9][A-Z0-9_-]{1,31}$")]
    private static partial Regex SkuRegex();

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await repo.EnsureInitializedAsync(ct);
        if (!mongoOptions.Value.SeedIfEmpty || _seedChecked) return;

        await _seedLock.WaitAsync(ct);
        try
        {
            if (_seedChecked) return;

            if (await repo.CountItemsAsync(ct) == 0)
            {
                await SeedSampleItemsAsync(ct);
                logger.LogInformation("Seeded initial cafe stock items.");
            }

            _seedChecked = true;
        }
        finally
        {
            _seedLock.Release();
        }
    }

    public async Task<IReadOnlyList<StockItemResponse>> ListItemsAsync(
        string? search, string? category, string? status, CancellationToken ct = default)
    {
        string? normalizedCategory = null;
        if (!string.IsNullOrWhiteSpace(category))
        {
            normalizedCategory = MatchAllowed(category, StockCatalog.Categories, "category");
        }

        string? normalizedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            normalizedStatus = MatchAllowed(status, StockCatalog.Statuses, "status");
        }

        var items = await repo.ListItemsAsync(search, normalizedCategory, ct);
        var mapped = items.Select(StockItemResponse.FromEntity);
        if (normalizedStatus is not null)
        {
            mapped = mapped.Where(x => x.Status == normalizedStatus);
        }

        return mapped.ToList();
    }

    public async Task<StockSummaryResponse> GetSummaryAsync(CancellationToken ct = default)
    {
        var items = await repo.ListItemsAsync(null, null, ct);
        var inStock = 0;
        var low = 0;
        var outOfStock = 0;
        var value = 0m;

        foreach (var item in items)
        {
            value += item.Quantity * item.UnitPrice;
            switch (StockItemResponse.ComputeStatus(item.Quantity, item.ReorderLevel))
            {
                case "out": outOfStock++; break;
                case "low": low++; break;
                default: inStock++; break;
            }
        }

        return new StockSummaryResponse(items.Count, inStock, low, outOfStock, decimal.Round(value, 2));
    }

    public async Task<StockItemResponse> GetItemByIdAsync(string id, CancellationToken ct = default)
    {
        ValidateObjectId(id);
        var item = await repo.GetItemByIdAsync(id, ct)
            ?? throw new DomainException(StatusCodes.Status404NotFound, "Stock item not found.");
        return StockItemResponse.FromEntity(item);
    }

    public async Task<StockItemResponse> CreateItemAsync(CreateStockItemRequest req, CancellationToken ct = default)
    {
        var sku = (req.Sku ?? string.Empty).Trim().ToUpperInvariant();
        if (!SkuRegex().IsMatch(sku))
            throw new DomainException(StatusCodes.Status400BadRequest, "SKU must be 2-32 characters (letters, numbers, '-' or '_').");

        var name = ValidateRequiredText(req.Name, "Name", 2, 100);
        var category = MatchAllowed(req.Category, StockCatalog.Categories, "category");
        var unit = MatchAllowed(req.Unit, StockCatalog.Units, "unit");
        var quantity = ValidateNonNegative(req.Quantity, "Quantity", 3);
        var reorderLevel = ValidateNonNegative(req.ReorderLevel, "Reorder level", 3);
        var unitPrice = ValidateNonNegative(req.UnitPrice, "Unit price", 2);
        var supplier = ValidateOptionalText(req.Supplier, "Supplier", 100);

        var now = DateTime.UtcNow;
        var item = await repo.CreateItemAsync(new StockItem
        {
            Sku = sku,
            Name = name,
            Category = category,
            Unit = unit,
            Quantity = quantity,
            ReorderLevel = reorderLevel,
            UnitPrice = unitPrice,
            Supplier = supplier,
            UpdatedAt = now
        }, ct);

        if (quantity > 0m)
        {
            await RecordMovementBestEffortAsync(new StockMovement
            {
                ItemId = item.Id,
                ItemSku = item.Sku,
                ItemName = item.Name,
                Unit = item.Unit,
                Delta = quantity,
                PreviousQuantity = 0m,
                NewQuantity = quantity,
                Reason = "Initial",
                Note = "Opening stock balance",
                CreatedAt = now
            }, ct);
        }

        return StockItemResponse.FromEntity(item);
    }

    public async Task<StockItemResponse> UpdateItemAsync(string id, UpdateStockItemRequest req, CancellationToken ct = default)
    {
        ValidateObjectId(id);

        var normalized = new UpdateStockItemRequest(
            ValidateRequiredText(req.Name, "Name", 2, 100),
            MatchAllowed(req.Category, StockCatalog.Categories, "category"),
            MatchAllowed(req.Unit, StockCatalog.Units, "unit"),
            ValidateNonNegative(req.ReorderLevel, "Reorder level", 3),
            ValidateNonNegative(req.UnitPrice, "Unit price", 2),
            ValidateOptionalText(req.Supplier, "Supplier", 100));

        var updated = await repo.UpdateItemAsync(id, normalized, DateTime.UtcNow, ct)
            ?? throw new DomainException(StatusCodes.Status404NotFound, "Stock item not found.");

        return StockItemResponse.FromEntity(updated);
    }

    public async Task DeleteItemAsync(string id, CancellationToken ct = default)
    {
        ValidateObjectId(id);
        if (!await repo.DeleteItemAsync(id, ct))
            throw new DomainException(StatusCodes.Status404NotFound, "Stock item not found.");
    }

    public async Task<StockItemResponse> AdjustStockAsync(string id, AdjustStockRequest req, CancellationToken ct = default)
    {
        ValidateObjectId(id);

        var mode = (req.Mode ?? string.Empty).Trim().ToLowerInvariant();
        if (mode is not ("in" or "out" or "set"))
            throw new DomainException(StatusCodes.Status400BadRequest, "Mode must be 'in', 'out', or 'set'.");

        var reason = MatchAllowed(req.Reason, StockCatalog.AdjustReasons, "reason");
        var note = ValidateOptionalText(req.Note, "Note", 240);
        var amount = ValidateNonNegative(req.Amount, "Amount", 3);
        if (mode is "in" or "out" && amount <= 0m)
            throw new DomainException(StatusCodes.Status400BadRequest, "Amount must be greater than zero.");

        var now = DateTime.UtcNow;
        var (updated, previousQty, delta) = await repo.AdjustQuantityAsync(id, mode, amount, now, ct);

        if (updated is null)
        {
            var existing = await repo.GetItemByIdAsync(id, ct)
                ?? throw new DomainException(StatusCodes.Status404NotFound, "Stock item not found.");
            throw new DomainException(
                StatusCodes.Status409Conflict,
                $"Insufficient stock for {existing.Name}. Available: {existing.Quantity} {existing.Unit}.");
        }

        if (delta != 0m)
        {
            await RecordMovementBestEffortAsync(new StockMovement
            {
                ItemId = updated.Id,
                ItemSku = updated.Sku,
                ItemName = updated.Name,
                Unit = updated.Unit,
                Delta = delta,
                PreviousQuantity = previousQty,
                NewQuantity = updated.Quantity,
                Reason = reason,
                Note = note,
                CreatedAt = now
            }, ct);
        }

        return StockItemResponse.FromEntity(updated);
    }

    public async Task<IReadOnlyList<StockMovement>> ListMovementsAsync(string? itemId, int limit, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(itemId))
        {
            ValidateObjectId(itemId);
        }

        var clampedLimit = Math.Clamp(limit, 1, 200);
        return await repo.ListMovementsAsync(itemId, clampedLimit, ct);
    }

    // shortcut: standalone MongoDB does not support multi-doc transactions; upgrade to a replica-set session when deploying HA.
    private async Task RecordMovementBestEffortAsync(StockMovement movement, CancellationToken ct)
    {
        try
        {
            await repo.AddMovementAsync(movement, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to record movement for SKU {Sku}", movement.ItemSku);
        }
    }

    private async Task SeedSampleItemsAsync(CancellationToken ct)
    {
        CreateStockItemRequest[] samples =
        [
            new("BEAN-ESP", "House Espresso Beans", "Beans", "kg", 18.5m, 8m, 16.50m, "RoastCraft Co."),
            new("BEAN-DEC", "Decaf Colombia Beans", "Beans", "kg", 3.0m, 4m, 18.00m, "RoastCraft Co."),
            new("DAIRY-WM", "Whole Milk", "Dairy", "L", 24m, 12m, 1.45m, "Valley Dairy"),
            new("DAIRY-OAT", "Barista Oat Milk", "Dairy", "L", 5m, 10m, 2.85m, "OatLine Foods"),
            new("SYR-VAN", "Vanilla Bean Syrup", "Syrups", "L", 4.5m, 2m, 9.20m, "SweetPour"),
            new("SYR-CAR", "Salted Caramel Syrup", "Syrups", "L", 0m, 2m, 9.50m, "SweetPour"),
            new("TEA-MAT", "Ceremonial Matcha Powder", "Tea", "g", 450m, 250m, 0.08m, "Uji Leaf Imports"),
            new("PAS-CRO", "Butter Croissants", "Pastries", "pcs", 22m, 15m, 1.25m, "Morning Bakehouse"),
            new("PKG-C12", "Paper Cups 12oz", "Packaging", "pcs", 620m, 300m, 0.11m, "EcoCup Supply"),
            new("PKG-LID", "Sip Lids 12oz", "Packaging", "box", 1m, 2m, 19.00m, "EcoCup Supply")
        ];

        foreach (var sample in samples)
        {
            try
            {
                await CreateItemAsync(sample, ct);
            }
            catch (DomainException ex) when (ex.StatusCode == StatusCodes.Status409Conflict)
            {
                // Ignore duplicates when multiple replicas boot concurrently.
            }
        }
    }

    private static void ValidateObjectId(string id)
    {
        if (!ObjectId.TryParse(id, out _))
            throw new DomainException(StatusCodes.Status400BadRequest, "Invalid item ID format.");
    }

    private static string ValidateRequiredText(string? value, string field, int minLen, int maxLen)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length < minLen || trimmed.Length > maxLen)
            throw new DomainException(StatusCodes.Status400BadRequest, $"{field} must be between {minLen} and {maxLen} characters.");
        return trimmed;
    }

    private static string ValidateOptionalText(string? value, string field, int maxLen)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length > maxLen)
            throw new DomainException(StatusCodes.Status400BadRequest, $"{field} must be {maxLen} characters or fewer.");
        return trimmed;
    }

    private static decimal ValidateNonNegative(decimal value, string field, int decimals)
    {
        if (value < 0m || value > MaxNumericValue)
            throw new DomainException(StatusCodes.Status400BadRequest, $"{field} must be between 0 and {MaxNumericValue:N0}.");
        return decimal.Round(value, decimals);
    }

    private static string MatchAllowed(string? value, string[] allowed, string field)
    {
        var trimmed = (value ?? string.Empty).Trim();
        var match = allowed.FirstOrDefault(x => string.Equals(x, trimmed, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            throw new DomainException(StatusCodes.Status400BadRequest, $"Invalid {field}. Allowed: {string.Join(", ", allowed)}.");
        return match;
    }
}
