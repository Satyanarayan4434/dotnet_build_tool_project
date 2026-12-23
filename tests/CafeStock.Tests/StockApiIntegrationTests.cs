using System.Net;
using System.Net.Http.Json;
using CafeStock.Api;
using CafeStock.Data.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Mongo2Go;
using Xunit;

namespace CafeStock.Tests;

public sealed class StockApiIntegrationTests : IAsyncLifetime
{
    private MongoDbRunner _mongo = null!;
    private WebApplicationFactory<ApiMarker> _factory = null!;
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _mongo = MongoDbRunner.Start(singleNodeReplSet: false);
        _factory = CreateFactory(_mongo.ConnectionString, $"cafestock_api_{Guid.NewGuid():N}", seedIfEmpty: true);
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        _mongo.Dispose();
        return Task.CompletedTask;
    }

    private static WebApplicationFactory<ApiMarker> CreateFactory(string connectionString, string dbName, bool seedIfEmpty) =>
        new WebApplicationFactory<ApiMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MongoDb:ConnectionString"] = connectionString,
                    ["MongoDb:DatabaseName"] = dbName,
                    ["MongoDb:SeedIfEmpty"] = seedIfEmpty.ToString()
                });
            });
        });

    [Fact]
    public async Task Health_ReturnsOkWhenMongoConnected()
    {
        var liveRes = await _client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, liveRes.StatusCode);

        var res = await _client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var body = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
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
        Assert.NotNull(items);
        Assert.Equal(10, items.Count);

        var summary = await _client.GetFromJsonAsync<StockSummaryResponse>("/api/items/summary");
        Assert.NotNull(summary);
        Assert.Equal(10, summary.TotalItems);
        Assert.Equal(summary.TotalItems, summary.InStockCount + summary.LowStockCount + summary.OutOfStockCount);
        Assert.Equal(3, summary.LowStockCount);
        Assert.Equal(1, summary.OutOfStockCount);
        Assert.Equal(600.40m, summary.TotalValue);
    }

    [Fact]
    public async Task CrudFilterAdjustAndDelete_PersistsInMongoDb()
    {
        var createRes = await _client.PostAsJsonAsync("/api/items", new CreateStockItemRequest(
            "test-chai", "Spiced Chai Concentrate", "tea", "L", 2.1m, 2m, 6.50m, "Chai Craft"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        var created = (await createRes.Content.ReadFromJsonAsync<StockItemResponse>())!;
        Assert.Equal("TEST-CHAI", created.Sku);
        Assert.Equal("Tea", created.Category);
        Assert.Equal("ok", created.Status);
        Assert.Equal(13.65m, created.TotalValue);

        // Unique index enforces duplicate SKU rejection
        var dupRes = await _client.PostAsJsonAsync("/api/items", new CreateStockItemRequest(
            "TEST-CHAI", "Duplicate", "Tea", "L", 1, 1, 1, null));
        Assert.Equal(HttpStatusCode.Conflict, dupRes.StatusCode);

        // Regex metacharacters in search are escaped safely
        var regexRes = await _client.GetAsync("/api/items?search=" + Uri.EscapeDataString("c++(test)["));
        Assert.Equal(HttpStatusCode.OK, regexRes.StatusCode);

        var filtered = await _client.GetFromJsonAsync<List<StockItemResponse>>("/api/items?category=Tea&search=chai");
        Assert.Single(filtered!);

        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/items/bad-id")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/items/507f1f77bcf86cd799439011")).StatusCode);

        var updateRes = await _client.PutAsJsonAsync($"/api/items/{created.Id}", new UpdateStockItemRequest(
            "Masala Chai Concentrate", "Tea", "L", 3m, 7.00m, "Chai Craft Co."));
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var updated = (await updateRes.Content.ReadFromJsonAsync<StockItemResponse>())!;
        Assert.Equal("Masala Chai Concentrate", updated.Name);
        Assert.Equal(2.1m, updated.Quantity);
        Assert.Equal("low", updated.Status);

        var inRes = await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("in", 0.2m, "Restock", "Top-up bottle"));
        Assert.Equal(HttpStatusCode.OK, inRes.StatusCode);
        Assert.Equal(2.3m, (await inRes.Content.ReadFromJsonAsync<StockItemResponse>())!.Quantity);

        var overOutRes = await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("out", 5m, "Used", null));
        Assert.Equal(HttpStatusCode.Conflict, overOutRes.StatusCode);

        var outRes = await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("out", 0.3m, "Waste", "Spilled"));
        Assert.Equal(HttpStatusCode.OK, outRes.StatusCode);
        Assert.Equal(2.0m, (await outRes.Content.ReadFromJsonAsync<StockItemResponse>())!.Quantity);

        // No-op recount should not write a zero-delta movement
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("set", 2.0m, "Adjustment", "Matched"))).StatusCode);

        var setRes = await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("set", 5.5m, "Adjustment", "Physical audit"));
        Assert.Equal(HttpStatusCode.OK, setRes.StatusCode);
        Assert.Equal(5.5m, (await setRes.Content.ReadFromJsonAsync<StockItemResponse>())!.Quantity);

        var movements = await _client.GetFromJsonAsync<List<StockMovement>>($"/api/movements?itemId={created.Id}&limit=10");
        Assert.Equal(4, movements!.Count);
        Assert.Equal("Adjustment", movements[0].Reason);
        Assert.Equal(3.5m, movements[0].Delta);
        Assert.Equal(2.0m, movements[0].PreviousQuantity);
        Assert.Equal(5.5m, movements[0].NewQuantity);
        Assert.Equal("Waste", movements[1].Reason);
        Assert.Equal(-0.3m, movements[1].Delta);
        Assert.Equal("Restock", movements[2].Reason);
        Assert.Equal(0.2m, movements[2].Delta);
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

        var tasks = Enumerable.Range(0, 6).Select(_ =>
            _client.PostAsJsonAsync($"/api/items/{item.Id}/adjust",
                new AdjustStockRequest("out", 3m, "Used", "Rush hour")));

        var responses = await Task.WhenAll(tasks);
        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        var latest = await _client.GetFromJsonAsync<StockItemResponse>($"/api/items/{item.Id}");
        Assert.Equal(1m, latest!.Quantity);
    }
}
