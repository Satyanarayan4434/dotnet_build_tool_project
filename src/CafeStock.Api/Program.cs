using CafeStock.Data.Models;
using CafeStock.Data.Repositories;
using CafeStock.Data.Services;

if (args.Length > 0 && args[0] == "--healthcheck")
{
    var url = args.Length > 1 ? args[1] : "http://127.0.0.1:8080/health/ready";
    using var hc = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try
    {
        using var res = await hc.GetAsync(url);
        return res.IsSuccessStatusCode ? 0 : 1;
    }
    catch
    {
        return 1;
    }
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<MongoDbOptions>(builder.Configuration.GetSection(MongoDbOptions.SectionName));
builder.Services.AddSingleton<IStockRepository, MongoStockRepository>();
builder.Services.AddSingleton<StockService>();

var app = builder.Build();

app.Use(async (ctx, next) =>
{
    try
    {
        await next(ctx);
    }
    catch (DomainException ex)
    {
        ctx.Response.StatusCode = ex.StatusCode;
        await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
    catch (BadHttpRequestException)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        await ctx.Response.WriteAsJsonAsync(new { error = "Invalid request payload." });
    }
    catch (Exception ex)
    {
        var logger = ctx.RequestServices.GetRequiredService<ILogger<CafeStock.Api.ApiMarker>>();
        logger.LogError(ex, "Unhandled error processing {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
        ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await ctx.Response.WriteAsJsonAsync(new { error = "An unexpected server error occurred." });
    }
});

try
{
    using var initCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await app.Services.GetRequiredService<StockService>().InitializeAsync(initCts.Token);
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "MongoDB not reachable during startup; indexes will initialize lazily.");
}

app.MapGet("/health/live", () => Results.Ok(new { status = "ok", probe = "live" }));

async Task<IResult> ReadinessAsync(IStockRepository repo, CancellationToken ct)
{
    var healthy = await repo.PingAsync(ct);
    return healthy
        ? Results.Ok(new { status = "ok", database = "connected" })
        : Results.Json(new { status = "unhealthy", database = "disconnected" }, statusCode: StatusCodes.Status503ServiceUnavailable);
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

app.Run();
return 0;

namespace CafeStock.Api
{
    public sealed class ApiMarker;
}
