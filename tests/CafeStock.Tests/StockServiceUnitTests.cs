using CafeStock.Api.Data;
using CafeStock.Api.Models;
using CafeStock.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CafeStock.Tests;

public sealed class StockServiceUnitTests
{
    private static StockService CreateService() =>
        new(
            new NoOpRepository(),
            Options.Create(new MongoDbOptions { SeedIfEmpty = false }),
            NullLogger<StockService>.Instance);

    [Theory]
    [InlineData(0, 5, "out")]
    [InlineData(0, 0, "out")]
    [InlineData(5, 5, "low")]
    [InlineData(2.5, 5, "low")]
    [InlineData(5.001, 5, "ok")]
    public void ComputeStatus_ReturnsExpectedTier(decimal qty, decimal reorder, string expected)
    {
        Assert.Equal(expected, StockItemResponse.ComputeStatus(qty, reorder));
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("BAD SKU!")]
    public async Task CreateItem_InvalidSku_ThrowsBadRequest(string sku)
    {
        var svc = CreateService();
        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            svc.CreateItemAsync(new CreateStockItemRequest(sku, "Espresso", "Beans", "kg", 1, 1, 1, null)));
        Assert.Equal(StatusCodes.Status400BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task CreateItem_NegativeValuesOrInvalidCatalog_ThrowsBadRequest()
    {
        var svc = CreateService();

        var negQty = await Assert.ThrowsAsync<DomainException>(() =>
            svc.CreateItemAsync(new CreateStockItemRequest("OK-1", "Milk", "Dairy", "L", -1, 2, 1.5m, null)));
        Assert.Equal(StatusCodes.Status400BadRequest, negQty.StatusCode);

        var badCat = await Assert.ThrowsAsync<DomainException>(() =>
            svc.CreateItemAsync(new CreateStockItemRequest("OK-1", "Milk", "Furniture", "L", 1, 2, 1.5m, null)));
        Assert.Equal(StatusCodes.Status400BadRequest, badCat.StatusCode);

        var badUnit = await Assert.ThrowsAsync<DomainException>(() =>
            svc.CreateItemAsync(new CreateStockItemRequest("OK-1", "Milk", "Dairy", "gallons", 1, 2, 1.5m, null)));
        Assert.Equal(StatusCodes.Status400BadRequest, badUnit.StatusCode);
    }

    [Fact]
    public async Task AdjustStock_RejectsInvalidModeInitialReasonZeroAmountAndBadId()
    {
        var svc = CreateService();
        const string validId = "507f1f77bcf86cd799439011";

        var badId = await Assert.ThrowsAsync<DomainException>(() =>
            svc.AdjustStockAsync("not-an-id", new AdjustStockRequest("in", 1, "Restock", null)));
        Assert.Equal(StatusCodes.Status400BadRequest, badId.StatusCode);

        var badMode = await Assert.ThrowsAsync<DomainException>(() =>
            svc.AdjustStockAsync(validId, new AdjustStockRequest("multiply", 2, "Restock", null)));
        Assert.Equal(StatusCodes.Status400BadRequest, badMode.StatusCode);

        var initialReason = await Assert.ThrowsAsync<DomainException>(() =>
            svc.AdjustStockAsync(validId, new AdjustStockRequest("in", 2, "Initial", null)));
        Assert.Equal(StatusCodes.Status400BadRequest, initialReason.StatusCode);

        var zeroOut = await Assert.ThrowsAsync<DomainException>(() =>
            svc.AdjustStockAsync(validId, new AdjustStockRequest("out", 0, "Used", null)));
        Assert.Equal(StatusCodes.Status400BadRequest, zeroOut.StatusCode);
    }

    private sealed class NoOpRepository : IStockRepository
    {
        public Task EnsureInitializedAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<IReadOnlyList<StockItem>> ListItemsAsync(string? search, string? category, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<StockItem?> GetItemByIdAsync(string id, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<StockItem> CreateItemAsync(StockItem item, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<StockItem?> UpdateItemAsync(string id, UpdateStockItemRequest req, DateTime updatedAt, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<bool> DeleteItemAsync(string id, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<(StockItem? Item, decimal PreviousQuantity, decimal Delta)> AdjustQuantityAsync(
            string id, string mode, decimal amount, DateTime updatedAt, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task AddMovementAsync(StockMovement movement, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<StockMovement>> ListMovementsAsync(string? itemId, int limit, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<long> CountItemsAsync(CancellationToken ct = default) => Task.FromResult(0L);
    }
}
