using CafeStock.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace CafeStock.Web.Pages;

public sealed class IndexModel(CafeStockApiClient api) : PageModel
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
    public StockSummaryDto Summary { get; private set; } = new(0, 0, 0, 0, 0m);
    public IReadOnlyList<StockItemDto> Items { get; private set; } = [];
    public IReadOnlyList<StockMovementDto> Movements { get; private set; } = [];
    public StockItemDto? ActiveItem { get; private set; }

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
            var created = await api.CreateItemAsync(new
            {
                sku = Input.Sku,
                name = Input.Name,
                category = Input.Category,
                unit = Input.Unit,
                quantity = Input.Quantity,
                reorderLevel = Input.ReorderLevel,
                unitPrice = Input.UnitPrice,
                supplier = Input.Supplier
            }, ct);

            TempData["Toast"] = $"Added {created.Name} ({created.Sku})";
            return RedirectToCurrent();
        }
        catch (Exception ex) when (ex is ApiClientException or HttpRequestException or TaskCanceledException)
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
            var updated = await api.UpdateItemAsync(Id, new
            {
                name = Input.Name,
                category = Input.Category,
                unit = Input.Unit,
                reorderLevel = Input.ReorderLevel,
                unitPrice = Input.UnitPrice,
                supplier = Input.Supplier
            }, ct);

            TempData["Toast"] = $"Updated {updated.Name}";
            return RedirectToCurrent();
        }
        catch (Exception ex) when (ex is ApiClientException or HttpRequestException or TaskCanceledException)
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
            var updated = await api.AdjustStockAsync(Id, new
            {
                mode = Adjust.Mode,
                amount = Adjust.Amount,
                reason = Adjust.Reason,
                note = Adjust.Note
            }, ct);

            TempData["Toast"] = $"Updated {updated.Name} to {WebCatalog.FormatQty(updated.Quantity, updated.Unit)}";
            return RedirectToCurrent();
        }
        catch (Exception ex) when (ex is ApiClientException or HttpRequestException or TaskCanceledException)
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
            await api.DeleteItemAsync(Id, ct);
            TempData["Toast"] = "Deleted stock item";
            return RedirectToCurrent();
        }
        catch (Exception ex) when (ex is ApiClientException or HttpRequestException or TaskCanceledException)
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
            var healthTask = api.IsHealthyAsync(ct);
            var summaryTask = api.GetSummaryAsync(ct);
            var itemsTask = api.ListItemsAsync(Search, Category, Status, ct);
            var movementsTask = api.ListMovementsAsync(50, ct);

            await Task.WhenAll(healthTask, summaryTask, itemsTask, movementsTask);

            DbHealthy = healthTask.Result;
            Summary = summaryTask.Result;
            Items = itemsTask.Result;
            Movements = movementsTask.Result;

            if (Modal is ("edit" or "adjust" or "delete") && !string.IsNullOrWhiteSpace(Id))
            {
                ActiveItem = Items.FirstOrDefault(x => x.Id == Id) ?? await api.GetItemAsync(Id, ct);
                if (ActiveItem is null) Modal = null;
            }
        }
        catch (Exception ex) when (ex is ApiClientException or HttpRequestException or TaskCanceledException)
        {
            DbHealthy = false;
            ErrorMessage = FormatError(ex);
            Modal = null;
        }
    }

    private static string FormatError(Exception ex) => ex switch
    {
        ApiClientException apiEx => apiEx.Message,
        _ => "Unable to reach the CafeStock API tier. Check that CafeStock.Api and MongoDB are running."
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
