using System.Net;
using System.Net.Http.Json;
using CafeStock.Api.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Mongo2Go;
using Xunit;

namespace CafeStock.Tests;

public sealed class StockApiIntegrationTests : IAsyncLifetime
{
    private MongoDbRunner _mongo = null!;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _mongo = MongoDbRunner.Start(singleNodeReplSet: false);
        _factory = CreateFactory(_mongo.ConnectionString, $"cafestock_test_{Guid.NewGuid():N}", seedIfEmpty: true);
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

    private static WebApplicationFactory<Program> CreateFactory(string connectionString, string dbName, bool seedIfEmpty) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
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
        var res = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var body = await res.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.Equal("ok", body?["status"]);
        Assert.Equal("connected", body?["database"]);
    }

    [Fact]
    public async Task Health_Returns503WhenMongoUnreachable()
    {
        // Bind nothing on an ephemeral localhost port so connection is immediately refused.
        using var offlineFactory = CreateFactory("mongodb://127.0.0.1:1", "unreachable_db", seedIfEmpty: false);
        using var offlineClient = offlineFactory.CreateClient();

        var res = await offlineClient.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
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
        Assert.True(summary.LowStockCount >= 2);
        Assert.True(summary.OutOfStockCount >= 1);
        Assert.True(summary.TotalValue > 0m);
    }

    [Fact]
    public async Task CrudFilterAdjustAndDelete_PersistsInMongoDb()
    {
        // Create
        var createRes = await _client.PostAsJsonAsync("/api/items", new CreateStockItemRequest(
            "test-chai", "Spiced Chai Concentrate", "tea", "L", 2.1m, 2m, 6.50m, "Chai Craft"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        var created = await createRes.Content.ReadFromJsonAsync<StockItemResponse>();
        Assert.NotNull(created);
        Assert.Equal("TEST-CHAI", created.Sku);
        Assert.Equal("Tea", created.Category);
        Assert.Equal("ok", created.Status);
        Assert.Equal(13.65m, created.TotalValue);

        // Duplicate SKU -> 409 Conflict from MongoDB unique index
        var dupRes = await _client.PostAsJsonAsync("/api/items", new CreateStockItemRequest(
            "TEST-CHAI", "Duplicate", "Tea", "L", 1, 1, 1, null));
        Assert.Equal(HttpStatusCode.Conflict, dupRes.StatusCode);

        // Regex special characters in search must not fail
        var regexRes = await _client.GetAsync("/api/items?search=" + Uri.EscapeDataString("c++(test)["));
        Assert.Equal(HttpStatusCode.OK, regexRes.StatusCode);

        // Filter by category + search
        var filtered = await _client.GetFromJsonAsync<List<StockItemResponse>>("/api/items?category=Tea&search=chai");
        Assert.Single(filtered!);

        // Malformed ID -> 400; missing ID -> 404
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/items/bad-id")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/items/507f1f77bcf86cd799439011")).StatusCode);

        // Update metadata (quantity unchanged)
        var updateRes = await _client.PutAsJsonAsync($"/api/items/{created.Id}", new UpdateStockItemRequest(
            "Masala Chai Concentrate", "Tea", "L", 3m, 7.00m, "Chai Craft Co."));
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var updated = await updateRes.Content.ReadFromJsonAsync<StockItemResponse>();
        Assert.Equal("Masala Chai Concentrate", updated!.Name);
        Assert.Equal(2.1m, updated.Quantity);
        Assert.Equal("low", updated.Status);

        // Adjust in (decimal precision)
        var inRes = await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("in", 0.2m, "Restock", "Top-up bottle"));
        Assert.Equal(HttpStatusCode.OK, inRes.StatusCode);
        Assert.Equal(2.3m, (await inRes.Content.ReadFromJsonAsync<StockItemResponse>())!.Quantity);

        // Adjust out exceeding stock -> 409 Conflict
        var overOutRes = await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("out", 5m, "Used", null));
        Assert.Equal(HttpStatusCode.Conflict, overOutRes.StatusCode);

        // Adjust out valid
        var outRes = await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("out", 0.3m, "Waste", "Spilled"));
        Assert.Equal(HttpStatusCode.OK, outRes.StatusCode);
        Assert.Equal(2.0m, (await outRes.Content.ReadFromJsonAsync<StockItemResponse>())!.Quantity);

        // Set to same value -> no extra movement recorded
        var sameSetRes = await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("set", 2.0m, "Adjustment", "Recount matched"));
        Assert.Equal(HttpStatusCode.OK, sameSetRes.StatusCode);

        // Set to new count -> records movement with exact delta
        var setRes = await _client.PostAsJsonAsync($"/api/items/{created.Id}/adjust",
            new AdjustStockRequest("set", 5.5m, "Adjustment", "Physical audit"));
        Assert.Equal(HttpStatusCode.OK, setRes.StatusCode);
        Assert.Equal(5.5m, (await setRes.Content.ReadFromJsonAsync<StockItemResponse>())!.Quantity);

        // Movements: Initial + In + Out + Set (4 total, newest first)
        var movements = await _client.GetFromJsonAsync<List<StockMovement>>($"/api/movements?itemId={created.Id}&limit=10");
        Assert.NotNull(movements);
        Assert.Equal(4, movements.Count);
        Assert.Equal("Adjustment", movements[0].Reason);
        Assert.Equal(3.5m, movements[0].Delta);
        Assert.Equal("Waste", movements[1].Reason);
        Assert.Equal(-0.3m, movements[1].Delta);
        Assert.Equal("Restock", movements[2].Reason);
        Assert.Equal(0.2m, movements[2].Delta);
        Assert.Equal("Initial", movements[3].Reason);

        // Delete keeps movement history
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/items/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync($"/api/items/{created.Id}")).StatusCode);
        var afterDeleteMovements = await _client.GetFromJsonAsync<List<StockMovement>>($"/api/movements?itemId={created.Id}");
        Assert.Equal(4, afterDeleteMovements!.Count);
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
        var succeeded = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        var conflicts = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict);

        Assert.Equal(3, succeeded);
        Assert.Equal(3, conflicts);

        var latest = await _client.GetFromJsonAsync<StockItemResponse>($"/api/items/{item.Id}");
        Assert.Equal(1m, latest!.Quantity);
    }
}
