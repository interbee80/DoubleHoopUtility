using System.Text;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;

namespace DoubleHop.Core.Config;

/// <summary>
/// UDP-хоп для узла A. HAProxy не умеет проксировать UDP, поэтому AmneziaWG и другие
/// UDP-протоколы публикуются через nftables DNAT (dstnat) + masquerade на обратный трафик.
/// </summary>
public static class UdpRelayBuilder
{
    public const string RemotePath = "/etc/nftables.d/doublehop-udp.nft";
    public const string ServiceUnitPath = "/etc/systemd/system/doublehop-udp.service";

    /// <summary>
    /// UDP-протоколы, которые требуют DNAT на узле A. Клиентский AmneziaWG сюда не входит:
    /// он поднимается на самом A, а его трафик уходит в туннель A↔B.
    /// </summary>
    public static List<(PublishedService Service, ProtocolContext Context)> UdpServices(VpnProject project, VpsNode entry) =>
        project.ServicesOfEntry(entry.Id)
            .Where(s => s.Enabled && s.ProtocolKey != ProtocolType.amneziawg)
            .Select(s => (Service: s, Provider: ProtocolRegistry.TryGet(s.ProtocolKey)))
            .Where(x => x.Provider is { Definition.Transport: ProtocolTransport.Udp })
            .Select(x => (x.Service, ProtocolRegistry.CreateContext(project, x.Service)))
            .ToList();

    /// <summary>Возвращает null, если UDP-сервисов нет.</summary>
    public static string? Build(VpnProject project, VpsNode entry)
    {
        var services = UdpServices(project, entry);
        if (services.Count == 0) return null;

        var sb = new StringBuilder();
        sb.AppendLine("# ============================================================");
        sb.AppendLine($"# DoubleHop :: UDP DNAT для узла {entry.Name} ({entry.PublicAddress})");
        sb.AppendLine($"# Сгенерировано: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine("# HAProxy не проксирует UDP — используется nftables DNAT на узел B.");
        sb.AppendLine("# Таблица пересоздаётся скриптом развёртывания (nft delete перед применением).");
        sb.AppendLine("# ============================================================");
        sb.AppendLine();
        sb.AppendLine("table ip doublehop {");
        sb.AppendLine("    chain prerouting {");
        sb.AppendLine("        type nat hook prerouting priority -100; policy accept;");

        foreach (var (service, context) in services)
        {
            sb.AppendLine($"        udp dport {service.PublicPort} counter dnat to {context.ExitHost}:{service.TargetPort} comment \"{context.Definition.Key} -> {context.Exit.Name}\"");
        }

        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    chain postrouting {");
        sb.AppendLine("        type nat hook postrouting priority 100; policy accept;");

        foreach (var (service, context) in services)
        {
            sb.AppendLine($"        ip daddr {context.ExitHost} udp dport {service.TargetPort} counter masquerade comment \"{context.Definition.Key} return\"");
        }

        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("# Проверка: nft list table ip doublehop");
        return sb.ToString();
    }
}
