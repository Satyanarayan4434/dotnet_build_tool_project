using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using BeanLedger;
using CafeStock.Data.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Mongo2Go;
using Xunit;

namespace CafeStock.Tests;

public sealed partial class AppIntegrationTests : IAsyncLifetime
{
    private MongoDbRunner _mongo = null!;
    private WebApplicationFactory<AppMarker> _factory = null!;
    private HttpClient _client = null!;

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryRegex();

    [GeneratedRegex(@"modal=adjust&amp;id=([a-f0-9]{24})")]
    private static partial Regex AdjustLinkRegex();

    public Task InitializeAsync()
    {
        _mongo = MongoDbRunner.Start(singleNodeReplSet: false);
        _factory = CreateFactory(_mongo.ConnectionString, $"beanledger_test_{Guid.NewGuid():N}", seedIfEmpty: true);
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        _mongo.Dispose();
        return Task.CompletedTask;
    }

    private static WebApplicationFactory<AppMarker> CreateFactory(
        string connectionString, string dbName, bool seedIfEmpty, string? keysPath = null) =>
        new WebApplicationFactory<AppMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("MongoDb:ConnectionString", connectionString);
            builder.UseSetting("MongoDb:DatabaseName", dbName);
            builder.UseSetting("MongoDb:SeedIfEmpty", seedIfEmpty.ToString());
            builder.UseSetting("MongoDb:UseEmbeddedFallback", "false");
            if (!string.IsNullOrWhiteSpace(keysPath))
                builder.UseSetting("DataProtection:KeysPath", keysPath);
        });

    [Fact]
    public async Task HealthAndHeaders_ReportConnectedAndSetSecurityHeaders()
    {
        var live = await _client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        var ready = await _client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("nosniff", ready.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", ready.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("strict-origin-when-cross-origin", ready.Headers.GetValues("Referrer-Policy").Single());

        var body = await ready.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.Equal("ok", body?["status"]);
        Assert.Equal("connected", body?["database"]);

        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task Health_LiveIs200AndReadyIs503WhenMongoUnreachable()
    {
        using var offlineFactory = CreateFactory("mongodb://127.0.0.1:1", "unreachable_db", seedIfEmpty: false);
        using var offlineClient = offlineFactory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await offlineClient.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await offlineClient.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await offlineClient.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task StartupSeed_PopulatesSampleItemsAndSummary()
    {
        var items = await _client.GetFromJsonAsync<List<StockItemResponse>>("/api/items");
        Assert.Equal(10, items!.Count);

        var summary = await _client.GetFromJsonAsync<StockSummaryResponse>("/api/items/summary");
        Assert.Equal(10, summary!.TotalItems);
        Assert.Equal(3, summary.LowStockCount);
        Assert.Equal(1, summary.OutOfStockCount);
        Assert.Equal(600.40m, summary.TotalValue);
    }

    [Fact]
    public async Task ApiCrudAdjustAndDelete_PersistsWithAuditTrail()
    {
        var createRes = await _client.PostAsJsonAsync("/api/items", new CreateStockItemRequest(
            "test-chai", "Spiced Chai Concentrate", "tea", "L", 2.1m, 2m, 6.50m, "Chai Craft"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        var created = (await createRes.Content.ReadFromJsonAsync<StockItemResponse>())!;
        Assert.Equal("TEST-CHAI", created.Sku);
        Assert.Equal(13.65m, created.TotalValue);

        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsJsonAsync("/api/items",
            new CreateStockItemRequest("TEST-CHAI", "Dup", "Tea", "L", 1, 1, 1, null))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/items?search=" + Uri.EscapeDataString("c++(test)["))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/items/bad-id")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/items/507f1f77bcf86cd799439011")).StatusCode);

        var updated = await (await _client.PutAsJsonAsync($"/api/items/{created.Id}", new UpdateStockItemRequest(
            "Masala Chai Concentrate", "Tea", "L", 3m, 7.00m, "Chai Craft Co."))).Content.ReadFromJsonAsync<StockItemResponse>();
        Assert.Equal("low", updated!.Status);
        Assert.Equal(2.1m, updated.Quantity);

        var inRes = await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("in", 0.2m, "Restock", "Top-up bottle"));
        Assert.Equal(2.3m, (await inRes.Content.ReadFromJsonAsync<StockItemResponse>())!.Quantity);

        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("out", 5m, "Used", null))).StatusCode);

        Assert.Equal(2.0m, (await (await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("out", 0.3m, "Waste", "Spilled"))).Content.ReadFromJsonAsync<StockItemResponse>())!.Quantity);

        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("set", 2.0m, "Adjustment", "No change"))).StatusCode);

        Assert.Equal(5.5m, (await (await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("set", 5.5m, "Adjustment", "Physical audit"))).Content.ReadFromJsonAsync<StockItemResponse>())!.Quantity);

        var movements = await _client.GetFromJsonAsync<List<StockMovement>>($"/api/movements?itemId={created.Id}&limit=10");
        Assert.Equal(4, movements!.Count);
        Assert.Equal(3.5m, movements[0].Delta);
        Assert.Equal("Initial", movements[3].Reason);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/items/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync($"/api/items/{created.Id}")).StatusCode);
        Assert.Equal(4, (await _client.GetFromJsonAsync<List<StockMovement>>($"/api/movements?itemId={created.Id}"))!.Count);
    }

    [Fact]
    public async Task ConcurrentStockOut_NeverGoesNegative()
    {
        var createRes = await _client.PostAsJsonAsync("/api/items", new CreateStockItemRequest(
            "RACE-01", "Cold Brew Keg", "Beans", "L", 10m, 2m, 8m, "RoastCraft"));
        createRes.EnsureSuccessStatusCode();
        var item = (await createRes.Content.ReadFromJsonAsync<StockItemResponse>())!;

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            _client.PostAsJsonAsync($"/api/items/{item.Id}/adjust",
                new AdjustStockRequest("out", 3m, "Used", "Rush hour"))));

        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1m, (await _client.GetFromJsonAsync<StockItemResponse>($"/api/items/{item.Id}"))!.Quantity);
    }

    [Fact]
    public async Task RazorPagesFlow_RendersValidatesAdjustsAndDeletes()
    {
        var homeHtml = WebUtility.HtmlDecode(await _client.GetStringAsync("/"));
        Assert.Contains("MongoDB Connected", homeHtml);
        Assert.Contains("House Espresso Beans", homeHtml);
        Assert.Contains("$600.40", homeHtml);

        var matchaHtml = await _client.GetStringAsync("/?search=matcha");
        Assert.Contains("Ceremonial Matcha Powder", matchaHtml);
        Assert.DoesNotContain("House Espresso Beans", matchaHtml);

        var createRes = await _client.PostAsync("/?handler=Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractToken(await _client.GetStringAsync("/?modal=create")),
            ["Tab"] = "inventory",
            ["Input.Sku"] = "UI-SYR",
            ["Input.Name"] = "Rose Cardamom Syrup",
            ["Input.Category"] = "Syrups",
            ["Input.Unit"] = "L",
            ["Input.Quantity"] = "4",
            ["Input.ReorderLevel"] = "2",
            ["Input.UnitPrice"] = "9.50",
            ["Input.Supplier"] = "Flora Syrups"
        }));
        Assert.Equal(HttpStatusCode.Redirect, createRes.StatusCode);
        Assert.Contains("Added Rose Cardamom Syrup (UI-SYR)", await _client.GetStringAsync(createRes.Headers.Location!.ToString()));

        var dupRes = await _client.PostAsync("/?handler=Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractToken(await _client.GetStringAsync("/?modal=create")),
            ["Tab"] = "inventory",
            ["Input.Sku"] = "UI-SYR",
            ["Input.Name"] = "Dup",
            ["Input.Category"] = "Syrups",
            ["Input.Unit"] = "L",
            ["Input.Quantity"] = "1",
            ["Input.ReorderLevel"] = "1",
            ["Input.UnitPrice"] = "1"
        }));
        Assert.Equal(HttpStatusCode.OK, dupRes.StatusCode);
        Assert.Contains("already exists", WebUtility.HtmlDecode(await dupRes.Content.ReadAsStringAsync()));

        var itemId = AdjustLinkRegex().Match(await _client.GetStringAsync("/?search=UI-SYR")).Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(itemId));

        var overRes = await _client.PostAsync("/?handler=Adjust", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractToken(await _client.GetStringAsync($"/?modal=adjust&id={itemId}")),
            ["Id"] = itemId,
            ["Tab"] = "inventory",
            ["Adjust.Mode"] = "out",
            ["Adjust.Amount"] = "10",
            ["Adjust.Reason"] = "Used"
        }));
        Assert.Equal(HttpStatusCode.OK, overRes.StatusCode);
        Assert.Contains("Insufficient stock", WebUtility.HtmlDecode(await overRes.Content.ReadAsStringAsync()));

        var restockRes = await _client.PostAsync("/?handler=Adjust", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractToken(await _client.GetStringAsync($"/?modal=adjust&id={itemId}")),
            ["Id"] = itemId,
            ["Tab"] = "inventory",
            ["Adjust.Mode"] = "in",
            ["Adjust.Amount"] = "2.5",
            ["Adjust.Reason"] = "Restock",
            ["Adjust.Note"] = "Unified app delivery"
        }));
        Assert.Equal(HttpStatusCode.Redirect, restockRes.StatusCode);
        Assert.Contains("6.5 L", await _client.GetStringAsync("/?search=UI-SYR"));

        var editRes = await _client.PostAsync("/?handler=Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractToken(await _client.GetStringAsync($"/?modal=edit&id={itemId}")),
            ["Id"] = itemId,
            ["Tab"] = "inventory",
            ["Input.Name"] = "Rose Cardamom Syrup",
            ["Input.Category"] = "Syrups",
            ["Input.Unit"] = "L",
            ["Input.ReorderLevel"] = "10",
            ["Input.UnitPrice"] = "9.50",
            ["Input.Supplier"] = "Flora Syrups"
        }));
        Assert.Equal(HttpStatusCode.Redirect, editRes.StatusCode);
        Assert.Contains("Low Stock", await _client.GetStringAsync("/?search=UI-SYR"));

        var deleteRes = await _client.PostAsync("/?handler=Delete", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractToken(await _client.GetStringAsync($"/?modal=delete&id={itemId}")),
            ["Id"] = itemId,
            ["Tab"] = "inventory"
        }));
        Assert.Equal(HttpStatusCode.Redirect, deleteRes.StatusCode);

        var movementsHtml = WebUtility.HtmlDecode(await _client.GetStringAsync("/?tab=movements"));
        Assert.Contains("Unified app delivery", movementsHtml);
        Assert.Contains("+2.5 L", movementsHtml);
        Assert.Contains("Inventory (10)", movementsHtml);
    }

    [Fact]
    public async Task HealthcheckCliAndDataProtectionKeysPath_WorkAsExpected()
    {
        var appDll = typeof(AppMarker).Assembly.Location;
        var port = GetFreeLoopbackPort();
        var baseUrl = $"http://127.0.0.1:{port}";

        var psi = new ProcessStartInfo("dotnet", $"\"{appDll}\"")
        {
            WorkingDirectory = Path.GetDirectoryName(appDll)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        psi.Environment["ASPNETCORE_URLS"] = baseUrl;
        psi.Environment["MongoDb__ConnectionString"] = _mongo.ConnectionString;
        psi.Environment["MongoDb__DatabaseName"] = $"beanledger_cli_{Guid.NewGuid():N}";
        psi.Environment["MongoDb__UseEmbeddedFallback"] = "false";

        using var server = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start BeanLedger.");
        try
        {
            await WaitForHealthAsync($"{baseUrl}/health/ready");
            Assert.Equal(0, await RunHealthcheckAsync(appDll, $"{baseUrl}/health/ready"));
            Assert.Equal(1, await RunHealthcheckAsync(appDll, "http://127.0.0.1:1/health/ready"));
        }
        finally
        {
            if (!server.HasExited)
            {
                server.Kill(entireProcessTree: true);
                server.WaitForExit(5000);
            }
        }

        var tempKeysDir = Path.Combine(Path.GetTempPath(), $"beanledger-keys-{Guid.NewGuid():N}");
        try
        {
            using var keyedFactory = CreateFactory(_mongo.ConnectionString, $"beanledger_keys_{Guid.NewGuid():N}", false, tempKeysDir);
            using var keyedClient = keyedFactory.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await keyedClient.GetAsync("/?modal=create")).StatusCode);
            Assert.NotEmpty(Directory.GetFiles(tempKeysDir, "key-*.xml"));
        }
        finally
        {
            if (Directory.Exists(tempKeysDir)) Directory.Delete(tempKeysDir, recursive: true);
        }
    }

    private static string ExtractToken(string html)
    {
        var match = AntiforgeryRegex().Match(html);
        Assert.True(match.Success, "Expected antiforgery token in form HTML.");
        return match.Groups[1].Value;
    }

    private static int GetFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<int> RunHealthcheckAsync(string dllPath, string url)
    {
        var psi = new ProcessStartInfo("dotnet", $"\"{dllPath}\" --healthcheck \"{url}\"")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start healthcheck.");
        await proc.WaitForExitAsync();
        return proc.ExitCode;
    }

    private static async Task WaitForHealthAsync(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using var res = await http.GetAsync(url);
                if (res.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            await Task.Delay(250);
        }
        throw new TimeoutException($"App did not become healthy at {url} within 20s.");
    }
}
