using System.Diagnostics;
using System.Net.Sockets;

namespace DoubleHop.Core.Health;

public sealed record TcpProbeResult(bool Ok, int? LatencyMs, string? Error, DateTimeOffset CheckedAt)
{
    public static TcpProbeResult Skipped(string reason) => new(false, null, reason, DateTimeOffset.Now);
}

/// <summary>Проверка доступности TCP-порта со стороны клиента (этой машины).</summary>
public static class TcpProbe
{
    public static async Task<TcpProbeResult> ProbeAsync(
        string host,
        int port,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host))
            return TcpProbeResult.Skipped("адрес не задан");

        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(4);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var client = new TcpClient();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(effectiveTimeout);

            await client.ConnectAsync(host.Trim(), port, linked.Token);
            stopwatch.Stop();

            return new TcpProbeResult(true, (int)stopwatch.ElapsedMilliseconds, null, DateTimeOffset.Now);
        }
        catch (OperationCanceledException)
        {
            return new TcpProbeResult(false, null, $"таймаут {effectiveTimeout.TotalSeconds:0} c", DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            return new TcpProbeResult(false, null, ex.Message, DateTimeOffset.Now);
        }
    }
}
