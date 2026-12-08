using System.Text;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;

namespace DoubleHop.Core.Config;

/// <summary>Сборка /etc/haproxy/haproxy.cfg для входного узла A (L4-проброс TCP-протоколов на B).</summary>
public static class HaproxyConfigBuilder
{
    public const string RemotePath = "/etc/haproxy/haproxy.cfg";

    /// <summary>TCP-сервисы, которые реально пойдут через HAProxy на этом узле.</summary>
    public static List<(PublishedService Service, ProtocolContext Context)> TcpServices(VpnProject project, VpsNode entry) =>
        project.ServicesOfEntry(entry.Id)
            .Where(s => s.Enabled)
            .Select(s => (Service: s, Provider: ProtocolRegistry.TryGet(s.ProtocolKey)))
            .Where(x => x.Provider is { Definition.Transport: ProtocolTransport.Tcp })
            .Select(x => (x.Service, ProtocolRegistry.CreateContext(project, x.Service)))
            .ToList();

    public static string Build(VpnProject project, VpsNode entry)
    {
        var services = TcpServices(project, entry);
        var sb = new StringBuilder();

        sb.AppendLine("# ============================================================");
        sb.AppendLine($"# DoubleHop :: haproxy.cfg для узла {entry.Name} ({entry.PublicAddress})");
        sb.AppendLine($"# Сгенерировано: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"# Схема: клиент -> {entry.Name} (L4) -> B (сервисы)");
        sb.AppendLine("# Файл перезаписывается утилитой; ручные правки будут потеряны.");
        sb.AppendLine("# ============================================================");
        sb.AppendLine();
        sb.AppendLine("global");
        sb.AppendLine("    log /dev/log local0");
        sb.AppendLine("    log /dev/log local1 notice");
        sb.AppendLine("    maxconn 20000");
        // сокет администратора кладём в /tmp: он доступен и при нативной установке,
        // и внутри контейнера, где /run/haproxy может отсутствовать
        sb.AppendLine("    stats socket /tmp/haproxy-admin.sock mode 660 level admin");
        sb.AppendLine("    stats timeout 30s");
        sb.AppendLine("    # режим демона не включаем: процессом управляет systemd");
        sb.AppendLine();
        sb.AppendLine("defaults");
        sb.AppendLine("    log     global");
        sb.AppendLine("    mode    tcp");
        sb.AppendLine("    option  tcplog");
        sb.AppendLine("    option  dontlognull");
        sb.AppendLine("    option  tcpka");
        sb.AppendLine("    timeout connect 10s");
        sb.AppendLine("    timeout client  1h");
        sb.AppendLine("    timeout server  1h");
        sb.AppendLine("    timeout tunnel  1h");
        sb.AppendLine("    retries 3");

        foreach (var (service, context) in services)
        {
            AppendForward(sb, context, entry, service.PublicPort, service.TargetPort, "");

            // дополнительные порты протокола (например :80 для ACME у web-proxy)
            foreach (var forward in ExtraForwards(context))
                AppendForward(sb, context, entry, forward.PublicPort, forward.TargetPort, " · доп. порт");
        }

        sb.AppendLine();
        sb.AppendLine("# ---- статистика (только localhost) ----");
        sb.AppendLine("frontend stats");
        sb.AppendLine("    mode http");
        sb.AppendLine("    bind 127.0.0.1:8404");
        sb.AppendLine("    stats enable");
        sb.AppendLine("    stats uri /stats");
        sb.AppendLine("    stats refresh 10s");
        sb.AppendLine();

        return sb.ToString();
    }

    /// <summary>Дополнительные пробросы портов, которые объявил сам протокол.</summary>
    public static IReadOnlyList<PortForward> ExtraForwards(ProtocolContext context) =>
        ProtocolRegistry.TryGet(context.Service.ProtocolKey)?.ExtraPortForwards(context)
        ?? (IReadOnlyList<PortForward>)Array.Empty<PortForward>();

    /// <summary>То же, но без падения на неполном проекте (используется проверкой схемы).</summary>
    public static IReadOnlyList<PortForward> ExtraForwards(VpnProject project, PublishedService service)
    {
        try
        {
            return ExtraForwards(ProtocolRegistry.CreateContext(project, service));
        }
        catch (InvalidOperationException)
        {
            return Array.Empty<PortForward>();
        }
    }

    private static void AppendForward(System.Text.StringBuilder sb, ProtocolContext context, VpsNode entry,
        int publicPort, int targetPort, string note)
    {
        var id = $"{context.Definition.Key}_{publicPort}";

        sb.AppendLine();
        sb.AppendLine($"# ---- {context.Definition.DisplayName}{note} ----");
        sb.AppendLine($"# клиент: {entry.PublicAddress}:{publicPort}  ->  {context.Exit.Name} {context.ExitHost}:{targetPort}");
        sb.AppendLine($"frontend fe_{id}");
        sb.AppendLine($"    mode tcp");
        sb.AppendLine($"    bind *:{publicPort}");
        sb.AppendLine($"    option tcplog");
        sb.AppendLine($"    default_backend be_{id}");
        sb.AppendLine();
        sb.AppendLine($"backend be_{id}");
        sb.AppendLine($"    mode tcp");
        sb.AppendLine($"    option tcpka");
        sb.AppendLine($"    server s_{id} {context.ExitHost}:{targetPort} check inter 5s fastinter 2s downinter 5s fall 3 rise 2");
    }
}
