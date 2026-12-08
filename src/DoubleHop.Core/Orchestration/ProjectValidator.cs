using System.Net;
using System.Net.Sockets;
using DoubleHop.Core.Config;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;
using DoubleHop.Core.Protocols.Providers;
using ProtocolType = DoubleHop.Core.Models.ProtocolType;

namespace DoubleHop.Core.Orchestration;

public enum IssueSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2
}

public sealed record ValidationIssue(IssueSeverity Severity, string Title, string Detail, Guid? ServiceId = null)
{
    public override string ToString() => $"{Severity}: {Title} — {Detail}";
}

/// <summary>
/// Проверка схемы до развёртывания: конфликты портов и адресов, из-за которых
/// протоколы мешают друг другу или туннель «подключается, но не работает».
/// </summary>
public static class ProjectValidator
{
    public static IReadOnlyList<ValidationIssue> Validate(VpnProject project)
    {
        var issues = new List<ValidationIssue>();
        var services = project.Services.Where(s => s.Enabled).ToList();

        CheckTunnelOverlap(project, services, issues);
        CheckEntryPorts(project, services, issues);
        CheckExitPorts(services, issues);
        CheckTunnelAddresses(project, services, issues);
        CheckWebProxyDomain(services, issues);

        return issues;
    }

    /// <summary>
    /// Подсеть туннеля A ↔ B не должна совпадать с сетью устройств AmneziaWG:
    /// иначе маршрут к пирам уходит в туннель и VPN не работает.
    /// </summary>
    private static void CheckTunnelOverlap(VpnProject project, List<PublishedService> services, List<ValidationIssue> issues)
    {
        foreach (var service in services.Where(s => s.ProtocolKey == ProtocolType.amneziawg))
        {
            var interfaceSubnet = TunnelMath.Subnet(service.Setting("server_address"));

            foreach (var tunnel in project.Tunnels.Where(t => t.Enabled))
            {
                var tunnelSubnet = TunnelMath.Subnet(tunnel.PeerB.Address);

                if (!string.Equals(interfaceSubnet, tunnelSubnet, StringComparison.OrdinalIgnoreCase))
                    continue;

                issues.Add(new ValidationIssue(IssueSeverity.Error,
                    "Подсеть туннеля совпадает с сетью устройств",
                    $"«{Describe(service)}» и туннель «{tunnel.Name}» используют одну сеть {interfaceSubnet}. " +
                    "Устройства и туннель должны быть в разных сетях, иначе маршрут к устройствам уйдёт в туннель. " +
                    "Поменяйте адреса туннеля, например на 10.100.0.1/24 и 10.100.0.2/24.", service.Id));
            }
        }
    }
    /// <summary>Публичные порты на узле A должны быть уникальными: иначе DNAT/HAProxy спорят.</summary>
    private static void CheckEntryPorts(VpnProject project, List<PublishedService> services, List<ValidationIssue> issues)
    {
        // UDP и TCP с одинаковым номером не конфликтуют — сравниваем пару порт+транспорт.
        // В список попадают и дополнительные порты протокола (:80 у web-proxy для ACME).
        var ports = new List<(int Port, string Transport, PublishedService Service)>();

        foreach (var service in services)
        {
            var transport = TransportOf(service);
            ports.Add((service.PublicPort, transport, service));

            foreach (var forward in HaproxyConfigBuilder.ExtraForwards(project, service))
                ports.Add((forward.PublicPort, transport, service));
        }

        foreach (var group in ports
                     .GroupBy(p => (p.Port, p.Transport))
                     .Where(g => g.Select(p => p.Service.Id).Distinct().Count() > 1))
        {
            var names = string.Join(", ", group.Select(p => Describe(p.Service)).Distinct());

            foreach (var service in group.Select(p => p.Service).Distinct())
            {
                issues.Add(new ValidationIssue(IssueSeverity.Error, "Порт на узле A занят дважды",
                    $"порт {group.Key.Port}/{group.Key.Transport} используют: {names}", service.Id));
            }
        }
    }

    /// <summary>
    /// Web Proxy подключается по домену: без него клиент не войдёт, а Let's Encrypt
    /// не выпустит сертификат — ловим это до развёртывания.
    /// </summary>
    private static void CheckWebProxyDomain(List<PublishedService> services, List<ValidationIssue> issues)
    {
        foreach (var service in services.Where(s => s.ProtocolKey == ProtocolType.tgwebproxy))
        {
            if (!string.IsNullOrWhiteSpace(service.Setting("domain"))) continue;

            issues.Add(new ValidationIssue(IssueSeverity.Error, "Не задан домен Web Proxy",
                $"«{Describe(service)}» подключается по домену, а поле «Домен прокси» пустое. " +
                "Впишите домен, A-запись которого указывает на узел A (например proxy.example.com), " +
                "иначе сертификат не выпустится и клиент не подключится.", service.Id));
        }
    }

    /// <summary>Порты сервисов на узле B тоже должны различаться (один и тот же UDP/TCP порт).</summary>
    private static void CheckExitPorts(List<PublishedService> services, List<ValidationIssue> issues)
    {
        foreach (var group in services.Where(s => s.Enabled)
                     .GroupBy(s => (s.TargetPort, Transport: TransportOf(s)))
                     .Where(g => g.Count() > 1))
        {
            var names = string.Join(", ", group.Select(Describe));

            foreach (var service in group)
            {
                issues.Add(new ValidationIssue(IssueSeverity.Error, "Порт на узле B занят дважды",
                    $"порт {group.Key.Item1}/{group.Key.Transport} используют: {names}", service.Id));
            }
        }
    }

    /// <summary>Проверки туннелей AmneziaWG: одинаковые адреса интерфейсов и маска /32.</summary>
    private static void CheckTunnelAddresses(VpnProject project, List<PublishedService> services, List<ValidationIssue> issues)
    {
        var tunnels = services.Where(s => s.ProtocolKey == ProtocolType.amneziawg).ToList();

        foreach (var group in tunnels.GroupBy(s => s.Setting("server_address"), StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Count() > 1))
        {
            var names = string.Join(", ", group.Select(Describe));

            foreach (var service in group)
            {
                issues.Add(new ValidationIssue(IssueSeverity.Error, "Адрес туннеля занят дважды",
                    $"адрес {group.Key} у протоколов: {names}", service.Id));
            }
        }

        foreach (var service in tunnels)
        {
            var address = service.Setting("server_address");

            if (address.EndsWith("/32", StringComparison.Ordinal))
            {
                var octets = address.Split('/')[0].Split('.');

                // интерфейсу нужен адрес хоста в сети, а не адрес самой сети
                string suggestion = octets.Length == 4
                    ? $"{octets[0]}.{octets[1]}.{octets[2]}.1/24"
                    : "10.20.20.1/24";

                issues.Add(new ValidationIssue(IssueSeverity.Info,
                    "У адреса интерфейса маска /32",
                    $"{Describe(service)}: адрес интерфейса {address}. Подсеть с такой маской не создаётся — " +
                    $"утилита применит /24 автоматически, а маршрут к устройствам добавит при развёртывании. " +
                    $"Можно поправить в настройках: {suggestion}.", service.Id));
            }

            // адрес интерфейса и адрес устройства не должны совпадать
            foreach (var peer in service.Peers.Where(p => p.Enabled))
            {
                if (!string.Equals(peer.Address, address, StringComparison.OrdinalIgnoreCase)) continue;

                issues.Add(new ValidationIssue(IssueSeverity.Error,
                    "Адрес интерфейса занят устройством",
                    $"{Describe(service)}: адрес {address} указан и как адрес интерфейса, и у устройства " +
                    $"«{peer.Name}» — устройству нужен свободный адрес в этой же сети.", service.Id));
            }
            // пиры могут быть в другой подсети, чем интерфейс — это допустимо,
            // но NAT и маршрут тогда настраиваются для обеих сетей
            foreach (var peer in service.Peers.Where(p => p.Enabled))
            {
                if (string.IsNullOrWhiteSpace(peer.Address)) continue;
                if (SameSubnet(address, peer.Address)) continue;

                issues.Add(new ValidationIssue(IssueSeverity.Info, "Пир в другой подсети",
                    $"{Describe(service)}: интерфейс {address}, устройство «{peer.Name}» {peer.Address} — " +
                    "NAT и маршрут настраиваются для обеих сетей", service.Id));
            }
        }
    }

    private static string TransportOf(PublishedService service) =>
        ProtocolRegistry.TryGet(service.ProtocolKey)?.Definition.Transport == ProtocolTransport.Udp
            ? "udp"
            : "tcp";
    private static string Describe(PublishedService service) =>
        string.IsNullOrWhiteSpace(service.Label)
            ? service.ProtocolKey.ToString()
            : $"{service.ProtocolKey} «{service.Label}»";

    private static bool SameSubnet(string left, string right)
    {
        var a = NetworkOf(left);
        var b = NetworkOf(right);

        return a is not null && b is not null && a.Equals(b);
    }

    /// <summary>Сеть адреса в виде a.b.c.0 (для /24) — null, если разобрать не удалось.</summary>
    private static string? NetworkOf(string address)
    {
        var parts = address.Split('/');
        if (parts.Length != 2) return null;

        if (!IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            return null;

        if (!int.TryParse(parts[1], out var prefix)) return null;

        var bytes = ip.GetAddressBytes();

        return prefix switch
        {
            >= 24 => $"{bytes[0]}.{bytes[1]}.{bytes[2]}.0/24",
            >= 16 => $"{bytes[0]}.{bytes[1]}.0.0/16",
            >= 8 => $"{bytes[0]}.0.0.0/8",
            _ => null
        };
    }
}
