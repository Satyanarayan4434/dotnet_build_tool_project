using CafeStock.Web.Services;
using Microsoft.AspNetCore.DataProtection;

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
    var dir = Directory.CreateDirectory(keysPath);
    builder.Services.AddDataProtection()
        .SetApplicationName("BeanLedger")
        .PersistKeysToFileSystem(dir);
}

builder.Services.AddHttpClient<CafeStockApiClient>((sp, client) =>
{
    var apiBaseUrl = sp.GetRequiredService<IConfiguration>()["Api:BaseUrl"] ?? "http://localhost:5080";
    client.BaseAddress = new Uri(apiBaseUrl.TrimEnd('/'));
    client.Timeout = TimeSpan.FromSeconds(10);
});

builder.Services.AddRazorPages();

var app = builder.Build();

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers.XFrameOptions = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next(ctx);
});

app.UseStaticFiles();
app.UseRouting();

app.MapGet("/health/live", () => Results.Ok(new { status = "ok", tier = "web", probe = "live" }));

async Task<IResult> ReadinessAsync(CafeStockApiClient api, CancellationToken ct)
{
    var healthy = await api.IsHealthyAsync(ct);
    return healthy
        ? Results.Ok(new { status = "ok", tier = "web", upstream = "connected" })
        : Results.Json(new { status = "unhealthy", tier = "web", upstream = "disconnected" },
            statusCode: StatusCodes.Status503ServiceUnavailable);
}

app.MapGet("/health/ready", ReadinessAsync);
app.MapGet("/health", ReadinessAsync);

app.MapRazorPages();
app.Run();
return 0;

namespace CafeStock.Web
{
    public sealed class WebMarker;
}
