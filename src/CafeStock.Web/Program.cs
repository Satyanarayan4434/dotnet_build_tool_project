using CafeStock.Web.Services;

var builder = WebApplication.CreateBuilder(args);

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

app.MapGet("/health", async (CafeStockApiClient api, CancellationToken ct) =>
{
    var healthy = await api.IsHealthyAsync(ct);
    return healthy
        ? Results.Ok(new { status = "ok", tier = "web", upstream = "connected" })
        : Results.Json(new { status = "unhealthy", tier = "web", upstream = "disconnected" },
            statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.MapRazorPages();
app.Run();

namespace CafeStock.Web
{
    public sealed class WebMarker;
}
