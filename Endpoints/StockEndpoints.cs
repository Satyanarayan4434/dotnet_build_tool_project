using CafeStock.Data.Models;
using CafeStock.Data.Repositories;
using CafeStock.Data.Services;

namespace BeanLedger.Endpoints;

public static class StockEndpoints
{
    public static IEndpointRouteBuilder MapStockEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health/live", () => Results.Ok(new { status = "ok", probe = "live" }));

        static async Task<IResult> ReadinessAsync(IStockRepository repo, CancellationToken ct)
        {
            var healthy = await repo.PingAsync(ct);
            return healthy
                ? Results.Ok(new { status = "ok", database = "connected" })
                : Results.Json(
                    new { status = "unhealthy", database = "disconnected" },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        app.MapGet("/health/ready", ReadinessAsync);
        app.MapGet("/health", ReadinessAsync);

        var items = app.MapGroup("/api/items");

        items.MapGet("/", async (string? search, string? category, string? status, StockService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListItemsAsync(search, category, status, ct)));

        items.MapGet("/summary", async (StockService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetSummaryAsync(ct)));

        items.MapGet("/{id}", async (string id, StockService svc, CancellationToken ct) =>
            Results.Ok(await svc.GetItemByIdAsync(id, ct)));

        items.MapPost("/", async (CreateStockItemRequest req, StockService svc, CancellationToken ct) =>
        {
            var created = await svc.CreateItemAsync(req, ct);
            return Results.Created($"/api/items/{created.Id}", created);
        });

        items.MapPut("/{id}", async (string id, UpdateStockItemRequest req, StockService svc, CancellationToken ct) =>
            Results.Ok(await svc.UpdateItemAsync(id, req, ct)));

        items.MapPost("/{id}/adjust", async (string id, AdjustStockRequest req, StockService svc, CancellationToken ct) =>
            Results.Ok(await svc.AdjustStockAsync(id, req, ct)));

        items.MapDelete("/{id}", async (string id, StockService svc, CancellationToken ct) =>
        {
            await svc.DeleteItemAsync(id, ct);
            return Results.NoContent();
        });

        app.MapGet("/api/movements", async (string? itemId, int? limit, StockService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListMovementsAsync(itemId, limit ?? 50, ct)));

        return app;
    }
}
