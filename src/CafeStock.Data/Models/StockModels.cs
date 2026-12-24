using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace CafeStock.Data.Models;

public static class StockCatalog
{
    public static readonly string[] Categories =
        ["Beans", "Dairy", "Syrups", "Pastries", "Tea", "Packaging", "Other"];

    public static readonly string[] Units =
        ["kg", "g", "L", "mL", "pcs", "box", "bag"];

    public static readonly string[] AdjustReasons =
        ["Restock", "Used", "Waste", "Adjustment"];

    public static readonly string[] Statuses = ["ok", "low", "out"];
}

public sealed class DomainException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class MongoDbOptions
{
    public const string SectionName = "MongoDb";
    public string ConnectionString { get; set; } = "mongodb://localhost:27017";
    public string DatabaseName { get; set; } = "cafestock";
    public bool SeedIfEmpty { get; set; }
    public bool UseEmbeddedFallback { get; set; }
    public string EmbeddedDataDirectory { get; set; } = ".data/mongo";
}

public sealed class StockItem
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    [BsonElement("sku")]
    public string Sku { get; set; } = string.Empty;

    [BsonElement("name")]
    public string Name { get; set; } = string.Empty;

    [BsonElement("category")]
    public string Category { get; set; } = string.Empty;

    [BsonElement("unit")]
    public string Unit { get; set; } = string.Empty;

    [BsonElement("quantity")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal Quantity { get; set; }

    [BsonElement("reorderLevel")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal ReorderLevel { get; set; }

    [BsonElement("unitPrice")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal UnitPrice { get; set; }

    [BsonElement("supplier")]
    public string Supplier { get; set; } = string.Empty;

    [BsonElement("updatedAt")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class StockMovement
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = string.Empty;

    [BsonElement("itemId")]
    public string ItemId { get; set; } = string.Empty;

    [BsonElement("itemSku")]
    public string ItemSku { get; set; } = string.Empty;

    [BsonElement("itemName")]
    public string ItemName { get; set; } = string.Empty;

    [BsonElement("unit")]
    public string Unit { get; set; } = string.Empty;

    [BsonElement("delta")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal Delta { get; set; }

    [BsonElement("previousQuantity")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal PreviousQuantity { get; set; }

    [BsonElement("newQuantity")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal NewQuantity { get; set; }

    [BsonElement("reason")]
    public string Reason { get; set; } = string.Empty;

    [BsonElement("note")]
    public string Note { get; set; } = string.Empty;

    [BsonElement("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed record StockItemResponse(
    string Id,
    string Sku,
    string Name,
    string Category,
    string Unit,
    decimal Quantity,
    decimal ReorderLevel,
    decimal UnitPrice,
    decimal TotalValue,
    string Status,
    string Supplier,
    DateTime UpdatedAt)
{
    public static string ComputeStatus(decimal quantity, decimal reorderLevel) =>
        quantity <= 0m ? "out" : quantity <= reorderLevel ? "low" : "ok";

    public static StockItemResponse FromEntity(StockItem item) => new(
        item.Id,
        item.Sku,
        item.Name,
        item.Category,
        item.Unit,
        item.Quantity,
        item.ReorderLevel,
        item.UnitPrice,
        decimal.Round(item.Quantity * item.UnitPrice, 2),
        ComputeStatus(item.Quantity, item.ReorderLevel),
        item.Supplier,
        item.UpdatedAt);
}

public sealed record StockSummaryResponse(
    int TotalItems,
    int InStockCount,
    int LowStockCount,
    int OutOfStockCount,
    decimal TotalValue);

public sealed record CreateStockItemRequest(
    string? Sku,
    string? Name,
    string? Category,
    string? Unit,
    decimal Quantity,
    decimal ReorderLevel,
    decimal UnitPrice,
    string? Supplier);

public sealed record UpdateStockItemRequest(
    string? Name,
    string? Category,
    string? Unit,
    decimal ReorderLevel,
    decimal UnitPrice,
    string? Supplier);

public sealed record AdjustStockRequest(
    string? Mode,
    decimal Amount,
    string? Reason,
    string? Note);
