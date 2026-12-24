using System.Net.Sockets;
using CafeStock.Data.Models;
using Mongo2Go;

namespace BeanLedger.Services;

public static class EmbeddedMongoBootstrap
{
    public static async Task EnsureConnectionStringAsync(MongoDbOptions options, ILogger logger)
    {
        if (!options.UseEmbeddedFallback) return;

        if (!TryGetLoopbackEndpoint(options.ConnectionString, out var host, out var port))
        {
            return;
        }

        if (await IsPortOpenAsync(host, port))
        {
            return;
        }

        var dataDir = Path.GetFullPath(options.EmbeddedDataDirectory);
        Directory.CreateDirectory(dataDir);

        // StartForDebugging keeps local dev data across `dotnet run` restarts and avoids cold starts.
        var runner = MongoDbRunner.StartForDebugging(
            dataDirectory: dataDir,
            singleNodeReplSet: false);

        options.ConnectionString = runner.ConnectionString;
        logger.LogInformation(
            "No local MongoDB on {Host}:{Port}; using embedded MongoDB 8.0 at {Uri} (data: {DataDir}).",
            host, port, runner.ConnectionString, dataDir);
    }

    private static bool TryGetLoopbackEndpoint(string connectionString, out string host, out int port)
    {
        host = "127.0.0.1";
        port = 27017;

        if (!connectionString.StartsWith("mongodb://", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!Uri.TryCreate(connectionString, UriKind.Absolute, out var uri))
            return false;

        if (!string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) && uri.Host != "127.0.0.1")
            return false;

        host = uri.Host;
        port = uri.Port > 0 ? uri.Port : 27017;
        return true;
    }

    private static async Task<bool> IsPortOpenAsync(string host, int port)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
            await client.ConnectAsync(host, port, cts.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }
}
