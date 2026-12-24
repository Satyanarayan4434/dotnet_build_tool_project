using CafeStock.Data.Models;
using CafeStock.Data.Repositories;
using CafeStock.Data.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using MongoDB.Driver;

namespace BeanLedger.Pages;

public sealed class IndexModel(StockService stock, IStockRepository repo) : PageModel
{
    [BindProperty(SupportsGet = true)] public string Tab { get; set; } = "inventory";
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public string? Category { get; set; }
    [BindProperty(SupportsGet = true)] public string? Status { get; set; }
    [BindProperty(SupportsGet = true)] public string? Modal { get; set; }
    [BindProperty(SupportsGet = true)] public string? Id { get; set; }

    [BindProperty] public ItemInput Input { get; set; } = new();
    [BindProperty] public AdjustInput Adjust { get; set; } = new();

    public bool DbHealthy { get; private set; }
    public string? ErrorMessage { get; private set; }
    public string? ModalError { get; private set; }
    public StockSummaryResponse Summary { get; private set; } = new(0, 0, 0, 0, 0m);
    public IReadOnlyList<StockItemResponse> Items { get; private set; } = [];
    public IReadOnlyList<StockMovement> Movements { get; private set; } = [];
    public StockItemResponse? ActiveItem { get; private set; }

    public string? Toast => TempData["Toast"] as string;

    public async Task OnGetAsync(CancellationToken ct)
    {
        NormalizeTab();
        await LoadPageDataAsync(ct);

        if (Modal == "edit" && ActiveItem is not null)
        {
            Input = new ItemInput
            {
                Sku = ActiveItem.Sku,
                Name = ActiveItem.Name,
                Category = ActiveItem.Category,
                Unit = ActiveItem.Unit,
                Quantity = ActiveItem.Quantity,
                ReorderLevel = ActiveItem.ReorderLevel,
                UnitPrice = ActiveItem.UnitPrice,
                Supplier = ActiveItem.Supplier
            };
        }
        else if (Modal == "adjust")
        {
            Adjust = new AdjustInput { Mode = "in", Reason = "Restock" };
        }
    }

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken ct)
    {
        NormalizeTab();
        try
        {
            var created = await stock.CreateItemAsync(new CreateStockItemRequest(
                Input.Sku, Input.Name, Input.Category, Input.Unit,
                Input.Quantity, Input.ReorderLevel, Input.UnitPrice, Input.Supplier), ct);

            TempData["Toast"] = $"Added {created.Name} ({created.Sku})";
            return RedirectToCurrent();
        }
        catch (Exception ex) when (ex is DomainException or MongoException or TimeoutException)
        {
            Modal = "create";
            ModalError = FormatError(ex);
            await LoadPageDataAsync(ct);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostEditAsync(CancellationToken ct)
    {
        NormalizeTab();
        if (string.IsNullOrWhiteSpace(Id)) return RedirectToCurrent();

        try
        {
            var updated = await stock.UpdateItemAsync(Id, new UpdateStockItemRequest(
                Input.Name, Input.Category, Input.Unit,
                Input.ReorderLevel, Input.UnitPrice, Input.Supplier), ct);

            TempData["Toast"] = $"Updated {updated.Name}";
            return RedirectToCurrent();
        }
        catch (Exception ex) when (ex is DomainException or MongoException or TimeoutException)
        {
            Modal = "edit";
            ModalError = FormatError(ex);
            await LoadPageDataAsync(ct);
            if (ActiveItem is not null) Input.Sku = ActiveItem.Sku;
            return Page();
        }
    }

    public async Task<IActionResult> OnPostAdjustAsync(CancellationToken ct)
    {
        NormalizeTab();
        if (string.IsNullOrWhiteSpace(Id)) return RedirectToCurrent();

        try
        {
            var updated = await stock.AdjustStockAsync(Id, new AdjustStockRequest(
                Adjust.Mode, Adjust.Amount, Adjust.Reason, Adjust.Note), ct);

            TempData["Toast"] = $"Updated {updated.Name} to {BeanLedger.Services.UiFormatters.FormatQty(updated.Quantity, updated.Unit)}";
            return RedirectToCurrent();
        }
        catch (Exception ex) when (ex is DomainException or MongoException or TimeoutException)
        {
            Modal = "adjust";
            ModalError = FormatError(ex);
            await LoadPageDataAsync(ct);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostDeleteAsync(CancellationToken ct)
    {
        NormalizeTab();
        if (string.IsNullOrWhiteSpace(Id)) return RedirectToCurrent();

        try
        {
            await stock.DeleteItemAsync(Id, ct);
            TempData["Toast"] = "Deleted stock item";
            return RedirectToCurrent();
        }
        catch (Exception ex) when (ex is DomainException or MongoException or TimeoutException)
        {
            ErrorMessage = FormatError(ex);
            Modal = null;
            await LoadPageDataAsync(ct);
            return Page();
        }
    }

    public string BuildUrl(
        string? tab = null,
        string? search = null,
        string? category = null,
        string? status = null,
        string? modal = null,
        string? id = null,
        bool clearFilters = false,
        bool keepStatus = true)
    {
        var qs = new List<string>();
        var t = tab ?? Tab;
        if (t == "movements") qs.Add("tab=movements");

        if (!clearFilters)
        {
            var s = search ?? Search;
            var c = category ?? Category;
            var st = status ?? (keepStatus ? Status : null);
            if (!string.IsNullOrWhiteSpace(s)) qs.Add($"search={Uri.EscapeDataString(s)}");
            if (!string.IsNullOrWhiteSpace(c)) qs.Add($"category={Uri.EscapeDataString(c)}");
            if (!string.IsNullOrWhiteSpace(st)) qs.Add($"status={Uri.EscapeDataString(st)}");
        }

        if (!string.IsNullOrWhiteSpace(modal)) qs.Add($"modal={Uri.EscapeDataString(modal)}");
        if (!string.IsNullOrWhiteSpace(id)) qs.Add($"id={Uri.EscapeDataString(id)}");

        return qs.Count == 0 ? "/" : $"/?{string.Join('&', qs)}";
    }

    private IActionResult RedirectToCurrent() =>
        LocalRedirect(BuildUrl(modal: null, id: null));

    private void NormalizeTab()
    {
        Tab = string.Equals(Tab, "movements", StringComparison.OrdinalIgnoreCase) ? "movements" : "inventory";
    }

    private async Task LoadPageDataAsync(CancellationToken ct)
    {
        try
        {
            DbHealthy = await repo.PingAsync(ct);
            if (!DbHealthy)
            {
                ErrorMessage ??= "MongoDB is currently unreachable. Start MongoDB or enable MongoDb:UseEmbeddedFallback for local dev.";
                Modal = null;
                return;
            }

            Summary = await stock.GetSummaryAsync(ct);
            Items = await stock.ListItemsAsync(Search, Category, Status, ct);
            Movements = await stock.ListMovementsAsync(null, 50, ct);

            if (Modal is ("edit" or "adjust" or "delete") && !string.IsNullOrWhiteSpace(Id))
            {
                ActiveItem = Items.FirstOrDefault(x => x.Id == Id);
                if (ActiveItem is null)
                {
                    try { ActiveItem = await stock.GetItemByIdAsync(Id, ct); }
                    catch (DomainException ex) when (ex.StatusCode is 400 or 404) { ActiveItem = null; }
                }
                if (ActiveItem is null) Modal = null;
            }
        }
        catch (Exception ex) when (ex is DomainException or MongoException or TimeoutException)
        {
            DbHealthy = ex is DomainException;
            ErrorMessage = FormatError(ex);
            Modal = null;
        }
    }

    private static string FormatError(Exception ex) => ex switch
    {
        DomainException domainEx => domainEx.Message,
        _ => "MongoDB is currently unreachable. Check MongoDb:ConnectionString and retry."
    };

    public sealed class ItemInput
    {
        public string Sku { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Category { get; set; } = "Beans";
        public string Unit { get; set; } = "kg";
        public decimal Quantity { get; set; }
        public decimal ReorderLevel { get; set; } = 5m;
        public decimal UnitPrice { get; set; }
        public string Supplier { get; set; } = string.Empty;
    }

    public sealed class AdjustInput
    {
        public string Mode { get; set; } = "in";
        public decimal Amount { get; set; }
        public string Reason { get; set; } = "Restock";
        public string Note { get; set; } = string.Empty;
    }
}
