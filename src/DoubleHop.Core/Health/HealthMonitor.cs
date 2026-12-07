using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;
using DoubleHop.Core.Ssh;

namespace DoubleHop.Core.Health;

public sealed record NodeHealth(
    Guid NodeId,
    HealthState State,
    string Detail,
    int? LatencyMs,
    DateTimeOffset CheckedAt);

public sealed record ServiceHealth(
    Guid ServiceId,
    HealthState State,
    string Detail,
    int? LatencyMs,
    DateTimeOffset CheckedAt);

public sealed class HealthSnapshot
{
    public DateTimeOffset CheckedAt { get; init; } = DateTimeOffset.Now;
    public List<NodeHealth> Nodes { get; init; } = new();
    public List<ServiceHealth> Services { get; init; } = new();

    public NodeHealth? Node(Guid id) => Nodes.FirstOrDefault(n => n.NodeId == id);
    public ServiceHealth? Service(Guid id) => Services.FirstOrDefault(s => s.ServiceId == id);

    public static HealthSnapshot Empty { get; } = new();
}

/// <summary>
/// Периодический монитор доступности: TCP-пробы публичных портов на узле A
/// и SSH-портов узлов. UDP-сервисы помечаются как «проверка по SSH».
/// </summary>
public sealed class HealthMonitor : IDisposable
{
    private readonly Func<VpnProject> _projectAccessor;
    private readonly TimeSpan _interval;

    /// <summary>UDP-сервисы проверяются по SSH — реже, чем TCP-пробы.</summary>
    private readonly TimeSpan _udpCheckInterval = TimeSpan.FromSeconds(30);
    private readonly Dictionary<Guid, ServiceHealth> _udpCache = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;

    public HealthMonitor(Func<VpnProject> projectAccessor, TimeSpan? interval = null)
    {
        _projectAccessor = projectAccessor;
        _interval = interval ?? TimeSpan.FromSeconds(6);
    }

    public event Action<HealthSnapshot>? Updated;

    public HealthSnapshot Last { get; private set; } = HealthSnapshot.Empty;

    public bool IsRunning => _loop is { IsCompleted: false };

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
        }
        catch
        {
            // ignore
        }

        _cts = null;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var snapshot = await CheckAsync(ct);
                Last = snapshot;
                Updated?.Invoke(snapshot);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // один неудачный цикл не должен убивать монитор
            }

            try
            {
                await Task.Delay(_interval, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public async Task<HealthSnapshot> CheckAsync(CancellationToken ct = default)
    {
        var project = _projectAccessor();
        var snapshot = new HealthSnapshot { CheckedAt = DateTimeOffset.Now };

        foreach (var node in project.Nodes)
        {
            var probe = await TcpProbe.ProbeAsync(node.SshHost, node.Ssh.Port, TimeSpan.FromSeconds(3), ct);

            snapshot.Nodes.Add(new NodeHealth(
                node.Id,
                probe.Ok ? HealthState.Online : HealthState.Offline,
                probe.Ok ? $"SSH {node.SshHost}:{node.Ssh.Port} доступен" : probe.Error ?? "нет связи",
                probe.LatencyMs,
                probe.CheckedAt));
        }

        foreach (var service in project.Services.Where(s => s.Enabled))
        {
            var entry = project.FindNode(service.EntryNodeId) ?? project.Entry;
            var provider = ProtocolRegistry.TryGet(service.ProtocolKey);
            var definition = provider?.Definition;

            if (entry is null || definition is null)
            {
                snapshot.Services.Add(new ServiceHealth(service.Id, HealthState.Unknown,
                    "не настроен узел/протокол", null, DateTimeOffset.Now));
                continue;
            }

            if (definition.Transport == ProtocolTransport.Udp)
            {
                snapshot.Services.Add(await CheckUdpServiceAsync(project, service, provider, ct));
                continue;
            }

            var probe = await TcpProbe.ProbeAsync(entry.PublicAddress, service.PublicPort, TimeSpan.FromSeconds(4), ct);
            snapshot.Services.Add(new ServiceHealth(
                service.Id,
                probe.Ok ? HealthState.Online : HealthState.Offline,
                probe.Ok
                    ? $"{entry.PublicAddress}:{service.PublicPort} · {probe.LatencyMs} мс"
                    : probe.Error ?? "недоступен",
                probe.LatencyMs,
                probe.CheckedAt));
        }

        return snapshot;
    }

    /// <summary>
    /// UDP нельзя проверить TCP-пробой, поэтому смотрим состояние сервиса на узле B по SSH
    /// (интерфейс awg0, контейнер и т.п.). Проверка кэшируется, чтобы не дёргать SSH каждые 6 секунд.
    /// </summary>
    private async Task<ServiceHealth> CheckUdpServiceAsync(
        VpnProject project,
        PublishedService service,
        IProtocolProvider provider,
        CancellationToken ct)
    {
        if (_udpCache.TryGetValue(service.Id, out var cached) &&
            DateTimeOffset.Now - cached.CheckedAt < _udpCheckInterval)
        {
            return cached;
        }

        var exitNode = project.FindNode(service.ExitNodeId) ?? project.Exit;
        if (exitNode is null)
            return new ServiceHealth(service.Id, HealthState.Unknown, "не найден узел B", null, DateTimeOffset.Now);

        ServiceHealth result;
        try
        {
            var context = ProtocolRegistry.CreateContext(project, service);
            var command = provider.BuildVerificationCommand(context);
            var ssh = await SshSession.RunCommandAsync(exitNode, command, TimeSpan.FromSeconds(12), ct);

            var firstLine = ssh.StdOut.Replace("\r\n", "\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .FirstOrDefault();

            result = ssh.Success
                ? new ServiceHealth(service.Id, HealthState.Online,
                    $"SSH {exitNode.Name}: {(firstLine ?? "активен")}", null, DateTimeOffset.Now)
                : new ServiceHealth(service.Id, HealthState.Offline,
                    $"SSH {exitNode.Name}: нет ответа {(firstLine is null ? "" : "· " + firstLine)}",
                    null, DateTimeOffset.Now);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            result = new ServiceHealth(service.Id, HealthState.Degraded,
                "ошибка проверки по SSH: " + ex.Message, null, DateTimeOffset.Now);
        }

        _udpCache[service.Id] = result;
        return result;
    }

    public void Dispose()
    {
        Stop();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // ignore
        }
    }
}
