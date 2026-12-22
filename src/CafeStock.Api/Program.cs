using CafeStock.Api.Data;
using CafeStock.Api.Models;
using CafeStock.Api.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<MongoDbOptions>(builder.Configuration.GetSection(MongoDbOptions.SectionName));
builder.Services.AddSingleton<IStockRepository, MongoStockRepository>();
builder.Services.AddSingleton<StockService>();

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
if (allowedOrigins.Length > 0)
{
    builder.Services.AddCors(options =>
    {
        options.AddDefaultPolicy(policy => policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod());
    });
}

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
        var logger = ctx.RequestServices.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Unhandled error processing {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
        ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await ctx.Response.WriteAsJsonAsync(new { error = "An unexpected server error occurred." });
    }
});

if (allowedOrigins.Length > 0)
{
    app.UseCors();
}

try
{
    using var initCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await app.Services.GetRequiredService<StockService>().InitializeAsync(initCts.Token);
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "MongoDB not reachable during startup; will retry lazily on first request.");
}

app.MapGet("/health", async (IStockRepository repo, CancellationToken ct) =>
{
    var healthy = await repo.PingAsync(ct);
    return healthy
        ? Results.Ok(new { status = "ok", database = "connected" })
        : Results.Json(new { status = "unhealthy", database = "disconnected" }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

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

public partial class Program;
