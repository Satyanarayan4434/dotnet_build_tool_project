using BeanLedger.Endpoints;
using BeanLedger.Services;
using CafeStock.Data.Models;
using CafeStock.Data.Repositories;
using CafeStock.Data.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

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

var keysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(keysPath))
{
    builder.Services.AddDataProtection()
        .SetApplicationName("BeanLedger")
        .PersistKeysToFileSystem(Directory.CreateDirectory(keysPath));
}

builder.Services.Configure<MongoDbOptions>(builder.Configuration.GetSection(MongoDbOptions.SectionName));
builder.Services.AddSingleton<IStockRepository, MongoStockRepository>();
builder.Services.AddSingleton<StockService>();
builder.Services.AddRazorPages();

var app = builder.Build();

// Resolve embedded MongoDB fallback before MongoStockRepository reads MongoDbOptions.
var mongoOptions = app.Services.GetRequiredService<IOptions<MongoDbOptions>>().Value;
try
{
    await EmbeddedMongoBootstrap.EnsureConnectionStringAsync(mongoOptions, app.Logger);
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "Could not start embedded MongoDB fallback; continuing with configured URI.");
}

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers.XFrameOptions = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next(ctx);
});

app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/api"), apiApp =>
{
    apiApp.Use(async (ctx, next) =>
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
            var logger = ctx.RequestServices.GetRequiredService<ILogger<BeanLedger.AppMarker>>();
            logger.LogError(ex, "Unhandled API error on {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
            ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await ctx.Response.WriteAsJsonAsync(new { error = "An unexpected server error occurred." });
        }
    });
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

app.UseStaticFiles();
app.UseRouting();

app.MapStockEndpoints();
app.MapRazorPages();

app.Run();
return 0;

namespace BeanLedger
{
    public sealed class AppMarker;
}
