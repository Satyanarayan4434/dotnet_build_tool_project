using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using CafeStock.Api;
using CafeStock.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Mongo2Go;
using Xunit;

namespace CafeStock.Tests;

public sealed partial class WebPagesIntegrationTests : IAsyncLifetime
{
    private MongoDbRunner _mongo = null!;
    private Process _apiProcess = null!;
    private string _apiBaseUrl = null!;
    private WebApplicationFactory<WebMarker> _webFactory = null!;
    private HttpClient _client = null!;

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryRegex();

    [GeneratedRegex(@"modal=adjust&amp;id=([a-f0-9]{24})")]
    private static partial Regex AdjustLinkRegex();

    public async Task InitializeAsync()
    {
        _mongo = MongoDbRunner.Start(singleNodeReplSet: false);

        var port = GetFreeLoopbackPort();
        _apiBaseUrl = $"http://127.0.0.1:{port}";

        var apiDll = typeof(ApiMarker).Assembly.Location;
        var psi = new ProcessStartInfo("dotnet", $"\"{apiDll}\"")
        {
            WorkingDirectory = Path.GetDirectoryName(apiDll)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        psi.Environment["ASPNETCORE_URLS"] = _apiBaseUrl;
        psi.Environment["MongoDb__ConnectionString"] = _mongo.ConnectionString;
        psi.Environment["MongoDb__DatabaseName"] = $"cafestock_e2e_{Guid.NewGuid():N}";
        psi.Environment["MongoDb__SeedIfEmpty"] = "true";

        _apiProcess = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start CafeStock.Api.");

        await WaitForHealthAsync($"{_apiBaseUrl}/health");

        _webFactory = new WebApplicationFactory<WebMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Api:BaseUrl"] = _apiBaseUrl
                });
            });
        });

        _client = _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _webFactory.Dispose();
        if (!_apiProcess.HasExited)
        {
            _apiProcess.Kill(entireProcessTree: true);
            _apiProcess.WaitForExit(5000);
        }
        _apiProcess.Dispose();
        _mongo.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task FullThreeTierFlow_RendersValidatesAdjustsAndDeletes()
    {
        // Health proxy + security headers
        var healthRes = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
        Assert.Equal("nosniff", healthRes.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", healthRes.Headers.GetValues("X-Frame-Options").Single());

        // Initial SSR page with seeded items
        var homeHtml = WebUtility.HtmlDecode(await _client.GetStringAsync("/"));
        Assert.Contains("API + MongoDB Connected", homeHtml);
        Assert.Contains("House Espresso Beans", homeHtml);
        Assert.Contains("$600.40", homeHtml);

        // Search filter
        var matchaHtml = await _client.GetStringAsync("/?search=matcha");
        Assert.Contains("Ceremonial Matcha Powder", matchaHtml);
        Assert.DoesNotContain("House Espresso Beans", matchaHtml);

        // Create via Razor Pages antiforgery POST
        var createModalHtml = await _client.GetStringAsync("/?modal=create");
        var createToken = ExtractToken(createModalHtml);

        var createRes = await _client.PostAsync("/?handler=Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = createToken,
            ["Tab"] = "inventory",
            ["Input.Sku"] = "WEB-SYR",
            ["Input.Name"] = "Rose Cardamom Syrup",
            ["Input.Category"] = "Syrups",
            ["Input.Unit"] = "L",
            ["Input.Quantity"] = "4",
            ["Input.ReorderLevel"] = "2",
            ["Input.UnitPrice"] = "9.50",
            ["Input.Supplier"] = "Flora Syrups"
        }));
        Assert.Equal(HttpStatusCode.Redirect, createRes.StatusCode);

        var afterCreateHtml = await _client.GetStringAsync(createRes.Headers.Location!.ToString());
        Assert.Contains("Added Rose Cardamom Syrup (WEB-SYR)", afterCreateHtml);
        Assert.Contains("Inventory (11)", afterCreateHtml);

        // Duplicate SKU returns inline error inside modal (no redirect)
        var dupRes = await _client.PostAsync("/?handler=Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractToken(await _client.GetStringAsync("/?modal=create")),
            ["Tab"] = "inventory",
            ["Input.Sku"] = "WEB-SYR",
            ["Input.Name"] = "Duplicate",
            ["Input.Category"] = "Syrups",
            ["Input.Unit"] = "L",
            ["Input.Quantity"] = "1",
            ["Input.ReorderLevel"] = "1",
            ["Input.UnitPrice"] = "1"
        }));
        Assert.Equal(HttpStatusCode.OK, dupRes.StatusCode);
        Assert.Contains("already exists", WebUtility.HtmlDecode(await dupRes.Content.ReadAsStringAsync()));

        // Locate created item ID from filtered search row
        var filteredHtml = await _client.GetStringAsync("/?search=WEB-SYR");
        var itemId = AdjustLinkRegex().Match(filteredHtml).Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(itemId));

        // Over-withdraw shows inline insufficient stock error
        var adjustModalHtml = await _client.GetStringAsync($"/?modal=adjust&id={itemId}");
        var overRes = await _client.PostAsync("/?handler=Adjust", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractToken(adjustModalHtml),
            ["Id"] = itemId,
            ["Tab"] = "inventory",
            ["Adjust.Mode"] = "out",
            ["Adjust.Amount"] = "10",
            ["Adjust.Reason"] = "Used"
        }));
        Assert.Equal(HttpStatusCode.OK, overRes.StatusCode);
        Assert.Contains("Insufficient stock", WebUtility.HtmlDecode(await overRes.Content.ReadAsStringAsync()));

        // Valid restock updates quantity & logs movement
        var restockRes = await _client.PostAsync("/?handler=Adjust", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractToken(await _client.GetStringAsync($"/?modal=adjust&id={itemId}")),
            ["Id"] = itemId,
            ["Tab"] = "inventory",
            ["Adjust.Mode"] = "in",
            ["Adjust.Amount"] = "2.5",
            ["Adjust.Reason"] = "Restock",
            ["Adjust.Note"] = "3-tier integration delivery"
        }));
        Assert.Equal(HttpStatusCode.Redirect, restockRes.StatusCode);
        Assert.Contains("6.5 L", await _client.GetStringAsync("/?search=WEB-SYR"));

        // Edit reorder level -> Low Stock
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
        Assert.Contains("Low Stock", await _client.GetStringAsync("/?search=WEB-SYR"));

        // Delete item and verify movement audit trail remains
        var deleteRes = await _client.PostAsync("/?handler=Delete", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = ExtractToken(await _client.GetStringAsync($"/?modal=delete&id={itemId}")),
            ["Id"] = itemId,
            ["Tab"] = "inventory"
        }));
        Assert.Equal(HttpStatusCode.Redirect, deleteRes.StatusCode);

        var movementsHtml = WebUtility.HtmlDecode(await _client.GetStringAsync("/?tab=movements"));
        Assert.Contains("3-tier integration delivery", movementsHtml);
        Assert.Contains("+2.5 L", movementsHtml);
        Assert.Contains("Inventory (10)", movementsHtml);
    }

    [Fact]
    public async Task WebHealth_LiveIs200AndReadyIs503WhenApiTierUnreachable()
    {
        using var brokenWeb = new WebApplicationFactory<WebMarker>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Api:BaseUrl"] = "http://127.0.0.1:1"
                });
            });
        });
        using var client = brokenWeb.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task HealthcheckCliAndDataProtectionKeysPath_WorkAsExpected()
    {
        // API --healthcheck returns 0 against live API, 1 against closed port
        var apiDll = typeof(ApiMarker).Assembly.Location;
        Assert.Equal(0, await RunHealthcheckAsync(apiDll, $"{_apiBaseUrl}/health/ready"));
        Assert.Equal(1, await RunHealthcheckAsync(apiDll, "http://127.0.0.1:1/health/ready"));

        var webDll = typeof(WebMarker).Assembly.Location;
        Assert.Equal(1, await RunHealthcheckAsync(webDll, "http://127.0.0.1:1/health/ready"));

        // DataProtection:KeysPath writes key XML into configured directory (for K8s readOnlyRootFilesystem)
        var tempKeysDir = Path.Combine(Path.GetTempPath(), $"beanledger-keys-{Guid.NewGuid():N}");
        try
        {
            using var keyedWeb = new WebApplicationFactory<WebMarker>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("DataProtection:KeysPath", tempKeysDir);
                builder.UseSetting("Api:BaseUrl", _apiBaseUrl);
            });
            using var client = keyedWeb.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/?modal=create")).StatusCode);
            Assert.NotEmpty(Directory.GetFiles(tempKeysDir, "key-*.xml"));
        }
        finally
        {
            if (Directory.Exists(tempKeysDir)) Directory.Delete(tempKeysDir, recursive: true);
        }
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
            catch (HttpRequestException)
            {
                // API still booting.
            }
            catch (TaskCanceledException)
            {
                // Retry until deadline.
            }
            await Task.Delay(250);
        }
        throw new TimeoutException($"API did not become healthy at {url} within 20s.");
    }
}
