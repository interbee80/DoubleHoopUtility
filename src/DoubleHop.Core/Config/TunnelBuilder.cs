using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;
using DoubleHop.Core.Protocols.Providers;
using DoubleHop.Core.Shell;

namespace DoubleHop.Core.Config;

/// <summary>
/// Туннели A ↔ B на AmneziaWG. Туннелей может быть несколько: у каждого своё имя
/// интерфейса, подсеть, порт и ключи, поэтому генерация идёт «по туннелю».
///
/// Схема: пиры → протоколы на A → туннель → B → интернет.
/// </summary>
public static class TunnelBuilder
{
    public const string DefaultInterface = "dhtun";
    public const string DefaultContainer = "doublehop-tunnel";
    public const string DefaultImage = "amneziavpn/amneziawg-go:latest";

    public static string InterfaceOf(TunnelConfig tunnel) =>
        string.IsNullOrWhiteSpace(tunnel.Interface) ? DefaultInterface : tunnel.Interface;

    public static string ContainerOf(TunnelConfig tunnel) => $"{DefaultContainer}-{InterfaceOf(tunnel)}";

    public static string DirectoryOf(TunnelConfig tunnel) => $"/opt/doublehop/tunnel-{InterfaceOf(tunnel)}";

    /// <summary>Узел B — сервер туннеля: слушает порт и ждёт узел A.</summary>
    public static string ExitConfig(VpnProject project, TunnelConfig tunnel)
    {
        var allowed = TunnelMath.Host(tunnel.PeerA.Address);

        return $"""
            [Interface]
            PrivateKey = {tunnel.PeerB.PrivateKey}
            Address = {tunnel.PeerB.Address}
            ListenPort = {tunnel.ListenPort}
            MTU = {tunnel.Mtu}
            Jc = {tunnel.Jc}
            Jmin = {tunnel.Jmin}
            Jmax = {tunnel.Jmax}
            S1 = {tunnel.S1}
            S2 = {tunnel.S2}
            {Padding(tunnel)}

            [Peer]
            PublicKey = {tunnel.PeerA.PublicKey}
            AllowedIPs = {allowed}/32
            """;
    }

    /// <summary>Узел A — клиент туннеля: уводит в него трафик своих протоколов.</summary>
    public static string EntryConfig(VpnProject project, TunnelConfig tunnel)
    {
        var allowed = TunnelMath.Host(tunnel.PeerB.Address);
        var exit = project.Exit!;

        return $"""
            [Interface]
            PrivateKey = {tunnel.PeerA.PrivateKey}
            Address = {tunnel.PeerA.Address}
            MTU = {tunnel.Mtu}
            Jc = {tunnel.Jc}
            Jmin = {tunnel.Jmin}
            Jmax = {tunnel.Jmax}
            S1 = {tunnel.S1}
            S2 = {tunnel.S2}
            {Padding(tunnel)}

            [Peer]
            PublicKey = {tunnel.PeerB.PublicKey}
            Endpoint = {exit.PublicAddress}:{tunnel.ListenPort}
            # В WireGuard AllowedIPs — это ещё и таблица маршрутизации: с одним лишь
            # адресом B всё, что идёт в интернет, интерфейс молча дропает.
            # Направляет трафик в туннель policy routing, поэтому здесь 0.0.0.0/0.
            AllowedIPs = 0.0.0.0/0, ::/0
            PersistentKeepalive = 25
            """;
    }

    private static string Padding(TunnelConfig tunnel)
    {
        var lines = new List<string>();
        if (tunnel.S3 > 0) lines.Add($"S3 = {tunnel.S3}");
        if (tunnel.S4 > 0) lines.Add($"S4 = {tunnel.S4}");

        return lines.Count == 0 ? "" : string.Join("\n", lines);
    }

    /// <summary>Конфиг для `awg setconf`: без директив awg-quick.</summary>
    public static string SetConf(string config) =>
        string.Join("\n", config.Replace("\r\n", "\n").Split('\n')
            .Where(line => !line.TrimStart().StartsWith("Address", StringComparison.OrdinalIgnoreCase) &&
                           !line.TrimStart().StartsWith("MTU", StringComparison.OrdinalIgnoreCase) &&
                           !line.TrimStart().StartsWith("DNS", StringComparison.OrdinalIgnoreCase) &&
                           !line.TrimStart().StartsWith("PostUp", StringComparison.OrdinalIgnoreCase) &&
                           !line.TrimStart().StartsWith("PostDown", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Фрагмент docker-compose с контейнером конкретного туннеля.</summary>
    public static string ComposeFragment(TunnelConfig tunnel)
    {
        var iface = InterfaceOf(tunnel);
        var container = ContainerOf(tunnel);
        var relative = $"./tunnel-{iface}";

        return $"""
              # ---- Туннель «{tunnel.Name}» (AmneziaWG), интерфейс {iface} ----
              tunnel-{iface}:
                image: {DefaultImage}
                container_name: {container}
                restart: unless-stopped
                network_mode: host
                cap_add:
                  - NET_ADMIN
                  - SYS_MODULE
                devices:
                  - /dev/net/tun
                volumes:
                  - /lib/modules:/lib/modules:ro
                  - {relative}:/etc/dhtunnel:ro
                  - {relative}/entry.sh:/opt/dh-tunnel.sh:ro
                environment:
                  DHCP_IFACE: {iface}
                entrypoint: ["/bin/sh", "/opt/dh-tunnel.sh"]
            """;
    }

    /// <summary>Скрипт контейнера: поднимает интерфейс туннеля и маршруты.</summary>
    public static string EntryScript(VpnProject project, TunnelConfig tunnel, bool isEntrySide)
    {
        var iface = InterfaceOf(tunnel);
        var address = isEntrySide ? tunnel.PeerA.Address : tunnel.PeerB.Address;
        var subnet = TunnelMath.Subnet(tunnel.PeerB.Address);

        var routes = isEntrySide
            ? $"# трафик протоколов идёт в туннель\nip route replace {subnet} dev \"$IFACE\"\n"
            : "# обратный маршрут до стороны A внутри туннеля\n" +
              $"ip route replace {TunnelMath.Subnet(tunnel.PeerA.Address)} dev \"$IFACE\"\n";

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("#!/bin/sh");
        sb.AppendLine("set -e");
        sb.AppendLine($"IFACE=\"${{DHCP_IFACE:-{iface}}}\"");
        sb.AppendLine("CONF=\"/etc/dhtunnel/${IFACE}.wgconf\"");
        sb.AppendLine();
        sb.AppendLine($"echo \">> туннель «{tunnel.Name}»: создаём ${{IFACE}}\"");
        sb.AppendLine("ip link del \"$IFACE\" 2>/dev/null || true");
        sb.AppendLine("ip link add \"$IFACE\" type amneziawg");
        sb.AppendLine("awg setconf \"$IFACE\" \"$CONF\"");
        sb.AppendLine($"ip addr add \"{address}\" dev \"$IFACE\"");
        sb.AppendLine($"ip link set mtu {tunnel.Mtu} dev \"$IFACE\"");
        sb.AppendLine("ip link set \"$IFACE\" up");
        sb.AppendLine();
        sb.Append(routes);
        sb.AppendLine();
        sb.AppendLine($"echo \">> туннель поднят: ${{IFACE}} {address}\"");
        sb.AppendLine("exec tail -f /dev/null");

        return sb.ToString();
    }

    /// <summary>Подготовка каталога и конфигов одного туннеля на узле.</summary>
    public static string PrepareScript(VpnProject project, TunnelConfig tunnel, bool isEntrySide)
    {
        var iface = InterfaceOf(tunnel);
        var directory = DirectoryOf(tunnel);

        var config = isEntrySide ? EntryConfig(project, tunnel) : ExitConfig(project, tunnel);
        var wgConf = SetConf(config);
        var script = EntryScript(project, tunnel, isEntrySide);

        return $"""
            set -euo pipefail

            echo "== DoubleHop: туннель «{tunnel.Name}» ({iface}) =="
            install -d -m 700 {directory}
            umask 077

            {ShellText.WriteFile($"{directory}/{iface}.conf", config)}
            {ShellText.WriteFile($"{directory}/{iface}.wgconf", wgConf)}
            {ShellText.WriteFile($"{directory}/entry.sh", script)}
            chmod 600 {directory}/{iface}.conf {directory}/{iface}.wgconf
            chmod 700 {directory}/entry.sh

            echo 'net.ipv4.ip_forward = 1' > /etc/sysctl.d/99-doublehop-tunnel.conf
            sysctl -q -w net.ipv4.ip_forward=1

            echo "OK: туннель «{tunnel.Name}» готов ({iface}, порт {tunnel.ListenPort})"
            """;
    }

    /// <summary>
    /// Туннели, в которые уходит протокол: свой, а если он не выбран — все
    /// (так ведут себя проекты, созданные до появления нескольких туннелей).
    /// </summary>
    public static IReadOnlyList<TunnelConfig> TunnelsOf(VpnProject project, PublishedService service)
    {
        if (service.TunnelId is { } id && project.Tunnels.FirstOrDefault(t => t.Id == id) is { } own)
            return new[] { own };

        return project.Tunnels.Where(t => t.Enabled).ToList();
    }
    /// <summary>Правила узла A: трафик протоколов и клиентского VPN уходит в свой туннель.</summary>
    public static string EntryHostRules(VpnProject project, VpsNode entry)
    {
        var rules = new List<string>();

        foreach (var tunnel in project.Tunnels.Where(t => t.Enabled))
        {
            var iface = InterfaceOf(tunnel);
            var subnet = TunnelMath.Subnet(tunnel.PeerB.Address);

            rules.Add($"iptables -t nat -C POSTROUTING -d {subnet} -o {iface} -j MASQUERADE 2>/dev/null || " +
                      $"iptables -t nat -A POSTROUTING -d {subnet} -o {iface} -j MASQUERADE");

            // протокол уходит только в СВОЙ туннель: иначе при нескольких туннелях
            // трафик растекался бы по всем сразу
            var table = 100 + project.Tunnels.Where(x => x.Enabled).ToList().IndexOf(tunnel);

            foreach (var service in project.Services.Where(s => s.Enabled && s.ProtocolKey == ProtocolType.amneziawg
                                                                && TunnelsOf(project, s).Contains(tunnel)))
            {
                var context = ProtocolRegistry.CreateContext(project, service);
                var clientIface = AmneziaWgProvider.InterfaceName(context);

                // ufw по умолчанию запрещает routed: без route allow трафик пиров не пройдёт
                rules.Add($"ufw route allow in on {clientIface} out on {iface} comment 'doublehop vpn to tunnel' >/dev/null 2>&1 || true");
                rules.Add($"ufw route allow in on {iface} out on {clientIface} comment 'doublehop tunnel to vpn' >/dev/null 2>&1 || true");

                foreach (var net in AmneziaWgProvider.TunnelSubnets(context))
                {
                    rules.Add($"iptables -t nat -C POSTROUTING -s {net} -o {iface} -j MASQUERADE 2>/dev/null || " +
                              $"iptables -t nat -A POSTROUTING -s {net} -o {iface} -j MASQUERADE");
                    rules.Add($"ip route replace {net} dev {clientIface} 2>/dev/null || true");

                    // Без policy routing трафик устройств уходил бы в интернет напрямую через eth0:
                    // адрес назначения — публичный, значит работает обычная таблица маршрутов.
                    rules.Add($"ip rule list | grep -q \"from {net.Split('/')[0]}\" || " +
                              $"ip rule add from {net} lookup {table} priority {table} 2>/dev/null || true");
                    rules.Add($"ip route replace default dev {iface} table {table} 2>/dev/null || true");

                    // старый костыль от DNAT-схемы: уводил трафик клиентов напрямую в eth0
                    rules.Add($"while iptables -t nat -D POSTROUTING -s {net} -o eth0 -j MASQUERADE 2>/dev/null; do :; done || true");
                }
            }
        }

        // Битые правила прошлых версий: интерфейс подставлялся литералом "%EGRESS%",
        // такое правило висит, но не совпадает ни с одним пакетом.
        rules.Insert(0,
            "while iptables -t nat -S POSTROUTING 2>/dev/null | grep -q '%EGRESS%'; do " +
            "SPEC=$(iptables -t nat -S POSTROUTING | grep '%EGRESS%' | head -n1 | sed 's/^-A POSTROUTING //; s/ -j .*//'); " +
            "iptables -t nat -D POSTROUTING $SPEC 2>/dev/null || break; done || true");

        rules.Add("iptables -t mangle -C FORWARD -p tcp --tcp-flags SYN,RST SYN -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || " +
                  "iptables -t mangle -A FORWARD -p tcp --tcp-flags SYN,RST SYN -j TCPMSS --clamp-mss-to-pmtu");

        _ = entry;
        return string.Join("\n", rules.Distinct(StringComparer.Ordinal));
    }

    /// <summary>Правила узла B: NAT каждой туннельной сети в интернет.</summary>
    public static string ExitHostRules(VpnProject project, VpsNode exit)
    {
        var egress = exit.PublicInterface;
        var rules = new List<string>();

        foreach (var tunnel in project.Tunnels.Where(t => t.Enabled))
        {
            var subnet = TunnelMath.Subnet(tunnel.PeerB.Address);

            rules.Add($"iptables -t nat -C POSTROUTING -s {subnet} -o {egress} -j MASQUERADE 2>/dev/null || " +
                      $"iptables -t nat -A POSTROUTING -s {subnet} -o {egress} -j MASQUERADE");
        }

        // Битые правила прошлых версий: интерфейс подставлялся литералом "%EGRESS%",
        // такое правило висит, но не совпадает ни с одним пакетом.
        rules.Insert(0,
            "while iptables -t nat -S POSTROUTING 2>/dev/null | grep -q '%EGRESS%'; do " +
            "SPEC=$(iptables -t nat -S POSTROUTING | grep '%EGRESS%' | head -n1 | sed 's/^-A POSTROUTING //; s/ -j .*//'); " +
            "iptables -t nat -D POSTROUTING $SPEC 2>/dev/null || break; done || true");

        rules.Add("iptables -t mangle -C FORWARD -p tcp --tcp-flags SYN,RST SYN -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || " +
                  "iptables -t mangle -A FORWARD -p tcp --tcp-flags SYN,RST SYN -j TCPMSS --clamp-mss-to-pmtu");

        return string.Join("\n", rules.Distinct(StringComparer.Ordinal));
    }
}
