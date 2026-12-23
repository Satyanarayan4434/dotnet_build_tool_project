using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CafeStock.Web.Services;

public static class WebCatalog
{
    public static readonly string[] Categories =
        ["Beans", "Dairy", "Syrups", "Pastries", "Tea", "Packaging", "Other"];

    public static readonly string[] Units =
        ["kg", "g", "L", "mL", "pcs", "box", "bag"];

    public static readonly string[] AdjustReasons =
        ["Restock", "Used", "Waste", "Adjustment"];

    public static string StatusLabel(string status) => status switch
    {
        "out" => "Out of Stock",
        "low" => "Low Stock",
        _ => "In Stock"
    };

    public static string FormatQty(decimal value, string unit) => $"{value:0.###} {unit}";

    public static string FormatSignedQty(decimal delta, string unit) =>
        delta > 0m ? $"+{delta:0.###} {unit}" : $"{delta:0.###} {unit}";

    public static string FormatMoney(decimal value) => $"${value:N2}";
}

public sealed class ApiClientException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record StockItemDto(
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
    DateTime UpdatedAt);

public sealed record StockSummaryDto(
    int TotalItems,
    int InStockCount,
    int LowStockCount,
    int OutOfStockCount,
    decimal TotalValue);

public sealed record StockMovementDto(
    string Id,
    string ItemId,
    string ItemSku,
    string ItemName,
    string Unit,
    decimal Delta,
    decimal PreviousQuantity,
    decimal NewQuantity,
    string Reason,
    string Note,
    DateTime CreatedAt);

public sealed class CafeStockApiClient(HttpClient http)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<bool> IsHealthyAsync(CancellationToken ct = default)
    {
        try
        {
            using var res = await http.GetAsync("/health/ready", ct);
            return res.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public async Task<StockSummaryDto> GetSummaryAsync(CancellationToken ct = default) =>
        await SendAsync<StockSummaryDto>(HttpMethod.Get, "/api/items/summary", null, ct)
        ?? new StockSummaryDto(0, 0, 0, 0, 0m);

    public async Task<IReadOnlyList<StockItemDto>> ListItemsAsync(
        string? search, string? category, string? status, CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search.Trim())}");
        if (!string.IsNullOrWhiteSpace(category)) query.Add($"category={Uri.EscapeDataString(category)}");
        if (!string.IsNullOrWhiteSpace(status)) query.Add($"status={Uri.EscapeDataString(status)}");
        var path = query.Count == 0 ? "/api/items" : $"/api/items?{string.Join('&', query)}";

        return await SendAsync<List<StockItemDto>>(HttpMethod.Get, path, null, ct) ?? [];
    }

    public async Task<StockItemDto?> GetItemAsync(string id, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<StockItemDto>(HttpMethod.Get, $"/api/items/{Uri.EscapeDataString(id)}", null, ct);
        }
        catch (ApiClientException ex) when (ex.StatusCode is (int)HttpStatusCode.NotFound or (int)HttpStatusCode.BadRequest)
        {
            return null;
        }
    }

    public async Task<StockItemDto> CreateItemAsync(object payload, CancellationToken ct = default) =>
        (await SendAsync<StockItemDto>(HttpMethod.Post, "/api/items", payload, ct))!;

    public async Task<StockItemDto> UpdateItemAsync(string id, object payload, CancellationToken ct = default) =>
        (await SendAsync<StockItemDto>(HttpMethod.Put, $"/api/items/{Uri.EscapeDataString(id)}", payload, ct))!;

    public async Task<StockItemDto> AdjustStockAsync(string id, object payload, CancellationToken ct = default) =>
        (await SendAsync<StockItemDto>(HttpMethod.Post, $"/api/items/{Uri.EscapeDataString(id)}/adjust", payload, ct))!;

    public async Task DeleteItemAsync(string id, CancellationToken ct = default) =>
        await SendAsync<object>(HttpMethod.Delete, $"/api/items/{Uri.EscapeDataString(id)}", null, ct);

    public async Task<IReadOnlyList<StockMovementDto>> ListMovementsAsync(int limit = 50, CancellationToken ct = default) =>
        await SendAsync<List<StockMovementDto>>(HttpMethod.Get, $"/api/movements?limit={limit}", null, ct) ?? [];

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body is not null)
            req.Content = JsonContent.Create(body, options: JsonOptions);

        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.NoContent) return default;

        var raw = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            var message = ExtractError(raw) ?? $"API request failed ({(int)res.StatusCode}).";
            throw new ApiClientException((int)res.StatusCode, message);
        }

        return string.IsNullOrWhiteSpace(raw) ? default : JsonSerializer.Deserialize<T>(raw, JsonOptions);
    }

    private static string? ExtractError(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return err.GetString();
        }
        catch (JsonException)
        {
            // Non-JSON error body from upstream; fall back to status code message.
        }
        return null;
    }
}
