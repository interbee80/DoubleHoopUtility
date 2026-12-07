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
            var id = $"{context.Definition.Key}_{service.PublicPort}";
            sb.AppendLine();
            sb.AppendLine($"# ---- {context.Definition.DisplayName} ----");
            sb.AppendLine($"# клиент: {entry.PublicAddress}:{service.PublicPort}  ->  {context.Exit.Name} {context.ExitHost}:{service.TargetPort}");
            sb.AppendLine($"frontend fe_{id}");
            sb.AppendLine($"    mode tcp");
            sb.AppendLine($"    bind *:{service.PublicPort}");
            sb.AppendLine($"    option tcplog");
            sb.AppendLine($"    default_backend be_{id}");
            sb.AppendLine();
            sb.AppendLine($"backend be_{id}");
            sb.AppendLine($"    mode tcp");
            sb.AppendLine($"    option tcpka");
            sb.AppendLine($"    server s_{id} {context.ExitHost}:{service.TargetPort} check inter 5s fastinter 2s downinter 5s fall 3 rise 2");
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
}
