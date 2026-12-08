using DoubleHop.Core.Config;
using DoubleHop.Core.Models;
using DoubleHop.Core.Security;
using DoubleHop.Core.Shell;

namespace DoubleHop.Core.Protocols.Providers;

/// <summary>
/// AmneziaWG (VPN, UDP): сервер на узле B, вход через узел A.
/// UDP нельзя проксировать через HAProxy, поэтому на A используется nftables DNAT — см. <c>UdpRelayBuilder</c>.
/// </summary>
public sealed class AmneziaWgProvider : IProtocolProvider
{
    public ProtocolDefinition Definition { get; } = new()
    {
        Key = ProtocolType.amneziawg,
        DisplayName = "AmneziaWG (VPN)",
        ShortName = "AmneziaWG",
        Transport = ProtocolTransport.Udp,
        DefaultTargetPort = 51820,
        DefaultPublicPort = 51820,
        Accent = "#4ADE80",
        HopKind = "nftables DNAT (UDP)",
        DockerByDefault = true,
        Summary = "AmneziaWG с обфускацией (Jc/Jmin/Jmax/S1/S2/H1-H4). UDP-хоп выполняется DNAT на узле A.",
        Fields = new[]
        {
            new SettingField("server_private_key", "Приватный ключ сервера", SettingFieldKind.PrivateKey, IsGenerated: true,
                Hint: "Публичный ключ вычисляется из приватного автоматически"),
            new SettingField("server_public_key", "Публичный ключ сервера", SettingFieldKind.PublicKey, IsGenerated: true,
                DerivedFrom: "server_private_key"),

            new SettingField("iface", "Интерфейс", SettingFieldKind.Text, "awg0",
                Hint: "Имя VPN-интерфейса на узле B. Копии протокола должны иметь своё имя (awg1, awg2…)"),
            new SettingField("server_address", "Адрес интерфейса на узле A", SettingFieldKind.Text, "10.66.66.1/24",
                Hint: "Адрес самого узла A в сети устройств: обычно .1/24 (например 10.20.20.1/24). " +
                      "Устройства получают адреса из этой же сети автоматически"),
            // адреса устройств задаются у пиров, отдельного «адреса клиента» больше нет
            new SettingField("mtu", "MTU", SettingFieldKind.Number, "1420"),
            new SettingField("dns", "DNS клиента", SettingFieldKind.Text, "1.1.1.1"),
            new SettingField("jc", "Jc (junk packets)", SettingFieldKind.Number, "5"),
            new SettingField("jmin", "Jmin", SettingFieldKind.Number, "50"),
            new SettingField("jmax", "Jmax", SettingFieldKind.Number, "1000"),
            new SettingField("s1", "S1 (padding handshake init)", SettingFieldKind.Number, "30"),
            new SettingField("s2", "S2 (padding handshake response)", SettingFieldKind.Number, "50"),
            new SettingField("s3", "S3 (padding cookie)", SettingFieldKind.Number, "0",
                Hint: "0 — не задавать. По документации AmneziaWG значения S1–S4 лучше держать одинаковыми, " +
                      "а для header protection каждое должно быть не меньше 12"),
            new SettingField("s4", "S4 (padding transport)", SettingFieldKind.Number, "0",
                Hint: "0 — не задавать"),
            new SettingField("h1", "H1", SettingFieldKind.Number, IsGenerated: true),
            new SettingField("h2", "H2", SettingFieldKind.Number, IsGenerated: true),
            new SettingField("h3", "H3", SettingFieldKind.Number, IsGenerated: true),
            new SettingField("h4", "H4", SettingFieldKind.Number, IsGenerated: true),
            new SettingField("docker", "Развёртывание в Docker", SettingFieldKind.Boolean, "true",
                Hint: "интерфейс поднимает контейнер через модуль ядра хоста; снимите галочку для awg-quick"),
            new SettingField("image", "Docker-образ", SettingFieldKind.Text, DefaultImage),
            new SettingField("container", "Имя контейнера", SettingFieldKind.Text, DefaultContainer)
        }
    };

    public const string DefaultImage = "amneziavpn/amneziawg-go:latest";
    public const string DefaultContainer = "doublehop-amneziawg";

    public void EnsureSecrets(PublishedService service)
    {
        // --- интерфейс на узле A ---
        if (string.IsNullOrWhiteSpace(service.Setting("server_private_key")))
            service.Set("server_private_key", WireGuardKeyPair.Generate().PrivateKey);

        // --- пиры: у каждого свои ключи и адрес в подсети интерфейса ---
        MigrateLegacyClientToPeer(service);

        // У нового сервиса заводим одно устройство, чтобы интерфейс был рабочим.
        // Метка не даёт создать его повторно: иначе удалённый пользователем пир
        // тут же возвращался бы на своё место.
        const string seeded = "peers_seeded";

        if (service.Peers.Count > 0)
        {
            service.Set(seeded, "1");
        }
        else if (service.Setting(seeded) != "1")
        {
            service.Peers.Add(new AwgPeer { Name = "устройство 1" });
            service.Set(seeded, "1");
        }

        NormalizePeers(service);

        // Публичные ключи всегда вычисляются из приватных: руками они не вводятся
        // и не могут разойтись с приватным.
        DerivedSettings.Apply(service, Definition);

        foreach (var key in new[] { "h1", "h2", "h3", "h4" })
        {
            if (string.IsNullOrWhiteSpace(service.Setting(key)))
                service.Set(key, SecretGen.Range(5, 2_147_483_647).ToString());
        }
    }

    /// <summary>Активные пиры сервиса (для конфигов и профилей).</summary>
    /// <summary>То же, что ActivePeers, но для вызовов из UI/CLI.</summary>
    public IReadOnlyList<AwgPeer> ActivePeersList(PublishedService service) => ActivePeers(service);

    public static IReadOnlyList<AwgPeer> ActivePeers(PublishedService service) =>
        service.Peers.Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.PublicKey)).ToList();

    /// <summary>
    /// Старый формат хранил одного клиента в настройках (client_private_key/client_address).
    /// Переносим его в первый пир, чтобы старые проекты продолжили работать.
    /// </summary>
    private static void MigrateLegacyClientToPeer(PublishedService service)
    {
        var legacyKey = service.Setting("client_private_key");
        if (string.IsNullOrWhiteSpace(legacyKey)) return;

        if (service.Peers.Any(p => p.PrivateKey == legacyKey)) return;

        var peer = new AwgPeer
        {
            Name = service.Peers.Count == 0 ? "клиент" : $"клиент {service.Peers.Count + 1}",
            Address = service.Setting("client_address"),
            PrivateKey = legacyKey
        };

        peer.SyncPublicKey();
        service.Peers.Add(peer);
    }

    /// <summary>Выдаёт пирам ключи и свободные адреса в подсети интерфейса.</summary>
    /// <summary>
    /// Приводит адреса пиров в порядок: адрес устройства — это всегда один хост /32
    /// в сети интерфейса. Маска /24 у пира означала бы «вся подсеть за этим
    /// устройством» и ломала маршрутизацию между устройствами; занятый адрес
    /// (в том числе адрес самого интерфейса) тоже перевыдаётся.
    /// </summary>
    private static void NormalizePeers(PublishedService service)
    {
        var serverSubnet = TunnelMath.Subnet(service.Setting("server_address"));
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var hostBase = serverSubnet.EndsWith("/24", StringComparison.Ordinal)
            ? serverSubnet[..^4]          // 10.20.20.0/24 → 10.20.20.
            : "10.20.20.";

        // адрес интерфейса занят им самим
        var interfaceHost = TunnelMath.Host(service.Setting("server_address"));
        if (interfaceHost.StartsWith(hostBase, StringComparison.Ordinal))
            used.Add($"{interfaceHost}/32");

        var nextHost = 2;

        foreach (var peer in service.Peers)
        {
            peer.EnsureSecrets();

            var host = TunnelMath.Host(peer.Address);
            var candidate = string.IsNullOrWhiteSpace(host) ? "" : $"{host}/32";

            // адрес должен быть свободным хостом в сети интерфейса
            var valid = candidate.Length > 0 &&
                        !used.Contains(candidate) &&
                        candidate.StartsWith(hostBase, StringComparison.Ordinal);

            if (!valid)
            {
                while (used.Contains($"{hostBase}{nextHost}/32")) nextHost++;
                candidate = $"{hostBase}{nextHost}/32";
                nextHost++;
            }

            peer.Address = candidate;
            used.Add(candidate);
        }
    }

    /// <summary>
    /// Адрес интерфейса для конфига. Маска /32 не создаёт подсеть, и ядро не знает,
    /// как доставить пакеты устройствам — поэтому приводим её к /24.
    /// </summary>
    public static string InterfaceAddress(ProtocolContext context)
    {
        var address = context.S("server_address");
        if (string.IsNullOrWhiteSpace(address)) return address;

        if (!address.EndsWith("/32", StringComparison.Ordinal)) return address;

        return address[..^3] + "/24";
    }
    /// <summary>Имя VPN-интерфейса (настраивается, чтобы копии жили раздельно).</summary>
    public static string InterfaceName(ProtocolContext context)
    {
        var value = context.S("iface");
        return string.IsNullOrWhiteSpace(value) ? "awg0" : Socks5Provider.SanitizeName(value, "awg0");
    }
    /// <summary>Секция [Interface] сервера AmneziaWG.</summary>
    public static string BuildServerInterface(ProtocolContext context) => $"""
        [Interface]
        PrivateKey = {context.S("server_private_key")}
        Address = {InterfaceAddress(context)}
        ListenPort = {context.PublicPort}
        MTU = {context.I("mtu", 1420)}
        Jc = {context.I("jc", 5)}
        Jmin = {context.I("jmin", 50)}
        Jmax = {context.I("jmax", 1000)}
        S1 = {context.I("s1", 30)}
        S2 = {context.I("s2", 50)}{PaddingLines(context)}
        H1 = {context.S("h1")}
        H2 = {context.S("h2")}
        H3 = {context.S("h3")}
        H4 = {context.S("h4")}
        PostUp = {NatUp(context, "A")}
        PostDown = {NatUp(context, "D")}
        {PeerSections(context)}
        """;

    /// <summary>
    /// Секции [Peer]: по одной на каждое устройство. Интерфейс один, пиров — сколько нужно.
    /// </summary>
    public static string PeerSections(ProtocolContext context)
    {
        var peers = ActivePeers(context.Service);

        if (peers.Count == 0)
            return "\n# пиры не заданы: добавьте устройство в настройках протокола";

        return string.Concat(peers.Select(peer =>
            $"\n[Peer]\n# {peer.Name}\nPublicKey = {peer.PublicKey}\nAllowedIPs = {peer.Address}"));
    }

    /// <summary>
    /// Правила NAT для awg-quick: серверная подсеть и (если отличается) подсеть клиента.
    /// Без второго правила клиент из другой подсети уходит в интернет без подмены адреса.
    /// </summary>
    private static string NatUp(ProtocolContext context, string action)
    {
        var iface = context.Exit.PublicInterface;
        var rules = TunnelSubnets(context)
            .Select(net => $"iptables -t nat -{action} POSTROUTING -s {net} -o {iface} -j MASQUERADE")
            .ToList();

        // Маршрут к подсети клиента нужен, если она отличается от серверной:
        // иначе ядру некуда отдать ответы для клиента.
        if (action == "A")
            rules.AddRange(TunnelSubnets(context).Skip(1).Select(net => $"ip route replace {net} dev %i"));

        return string.Join("; ", rules);
    }

    /// <summary>
    /// S3/S4 (padding cookie- и transport-сообщений) — поддержаны начиная с AmneziaWG 1.5.
    /// Значение 0 означает «не задавать»: строки в конфиг не попадают.
    /// </summary>
    private static string PaddingLines(ProtocolContext context)
    {
        var lines = new List<string>();
        var s3 = context.I("s3", 0);
        var s4 = context.I("s4", 0);

        if (s3 > 0) lines.Add($"S3 = {s3}");
        if (s4 > 0) lines.Add($"S4 = {s4}");

        return lines.Count == 0 ? "" : "\n" + string.Join("\n", lines);
    }

    public string BuildServerSetupScript(ProtocolContext context) => BuildNativeScript(context);

    /// <summary>
    /// Контейнер AmneziaWG в общем docker-compose узла B.
    /// Интерфейс создаётся внутри контейнера через модуль ядра хоста (host network).
    /// </summary>
    public string? BuildComposeService(ProtocolContext context)
    {
        var image = string.IsNullOrWhiteSpace(context.S("image")) ? DefaultImage : context.S("image");
        var container = Socks5Provider.SanitizeName(context.S("container"), DefaultContainer);
        var address = InterfaceAddress(context);
        var mtu = context.I("mtu", 1420);

        // Подсети, к которым узлу нужен маршрут через туннель (клиент может быть
        // в другой сети, чем серверный адрес — тогда без маршрута ответы теряются).
        var clientSubnets = string.Join(" ", TunnelSubnets(context));
        var iface = InterfaceName(context);

        return $"""
              # ---- AmneziaWG (интерфейс поднимает модуль ядра хоста) ----
              amneziawg:
                image: {image}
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
                  - ./amneziawg:/etc/amnezia/amneziawg:ro
                  - ./amneziawg/awg-entry.sh:/opt/awg-entry.sh:ro
                environment:
                  AWG_IFACE: {iface}
                  AWG_ADDR: {address}
                  AWG_MTU: "{mtu}"
                  AWG_CLIENT_SUBNETS: "{clientSubnets}"
                entrypoint: ["/bin/sh", "/opt/awg-entry.sh"]
            """;
    }

    /// <summary>
    /// Подготовка хоста под контейнер: модуль ядра, утилиты awg, конфиги и точка входа.
    /// Сам контейнер поднимает docker compose — отдельных `docker run` больше нет.
    /// </summary>
    public string? BuildHostPreparationScript(ProtocolContext context)
    {
        var serverConfig = BuildServerInterface(context);
        var wgConfig = StripAwgQuickDirectives(serverConfig);
        var address = InterfaceAddress(context);
        var mtu = context.I("mtu", 1420).ToString();
        var subnet = Subnet(address);

        // Клиент может быть в другой подсети, чем сервер (AllowedIPs задаёт его /32).
        // Тогда MASQUERADE только по серверной подсети не сработает, и трафик уйдёт
        // в интернет с внутренним адресом — ответы не вернутся.
        // Интерфейс подставляем сразу: %EGRESS% заменяется до вставки этого блока,
        // и плейсхолдер внутри него остался бы литералом.
        var natEgress = context.Exit.PublicInterface;
        var natBlock = string.Join("\n            ",
            TunnelSubnets(context).Skip(1).Select(net =>
                $"iptables -t nat -C POSTROUTING -s {net} -o {natEgress} -j MASQUERADE 2>/dev/null || \\\n" +
                $"  iptables -t nat -A POSTROUTING -s {net} -o {natEgress} -j MASQUERADE"));

        var script = """
            set -euo pipefail

            # --- AmneziaWG: подготовка узла B (%EXIT_NAME%) ---
            export DEBIAN_FRONTEND=noninteractive
            . /etc/os-release 2>/dev/null || true

            if ! command -v awg >/dev/null 2>&1 || ! modinfo amneziawg >/dev/null 2>&1; then
              echo ">> сборка amneziawg-tools и модуля ядра"
              apt-get update -y
              apt-get install -y build-essential libmnl-dev libelf-dev pkg-config git ca-certificates kmod
              apt-get install -y "linux-headers-$(uname -r)" || true

              if ! command -v awg >/dev/null 2>&1; then
                rm -rf /usr/local/src/amneziawg-tools
                git clone --depth 1 -q https://github.com/amnezia-vpn/amneziawg-tools /usr/local/src/amneziawg-tools
                make -C /usr/local/src/amneziawg-tools/src -j"$(nproc)" >/tmp/dh-awg-tools.log 2>&1 || {
                  echo "ОШИБКА сборки amneziawg-tools" >&2; tail -30 /tmp/dh-awg-tools.log >&2; exit 1; }
                make -C /usr/local/src/amneziawg-tools/src install >/dev/null
              fi

              if ! modinfo amneziawg >/dev/null 2>&1; then
                rm -rf /usr/local/src/amneziawg-linux-kernel-module
                git clone --depth 1 -q https://github.com/amnezia-vpn/amneziawg-linux-kernel-module \
                  /usr/local/src/amneziawg-linux-kernel-module
                make -C /usr/local/src/amneziawg-linux-kernel-module/src -j"$(nproc)" >/tmp/dh-awg-mod.log 2>&1 || {
                  echo "ОШИБКА сборки модуля ядра" >&2; tail -40 /tmp/dh-awg-mod.log >&2; exit 1; }
                make -C /usr/local/src/amneziawg-linux-kernel-module/src install >/tmp/dh-awg-mod-install.log 2>&1 || {
                  echo "ОШИБКА установки модуля" >&2; tail -20 /tmp/dh-awg-mod-install.log >&2; exit 1; }
                depmod -a
              fi

              # сборочный мусор больше не нужен
              rm -rf /usr/local/src/amneziawg-tools /usr/local/src/amneziawg-linux-kernel-module
              apt-get -y autoremove >/dev/null 2>&1 || true
            fi

            modprobe amneziawg
            echo "module: $(modinfo -F version amneziawg 2>/dev/null || echo unknown)"

            # конфиги для контейнера
            install -d -m 700 /opt/doublehop/amneziawg
            umask 077
            printf '%s\n' %SERVER_CONFIG_LINES% > /opt/doublehop/amneziawg/%IFACE%.conf
            printf '%s\n' %SETCONF_LINES% > /opt/doublehop/amneziawg/%IFACE%.wgconf
            chmod 600 /opt/doublehop/amneziawg/%IFACE%.conf /opt/doublehop/amneziawg/%IFACE%.wgconf
            %ENTRY_SCRIPT%
            # артефакт прежних версий: entrypoint лежал в корне каталога
            rm -f /opt/doublehop/awg-entry.sh

            # Убираем осиротевшие интерфейсы прежних развёртываний: контейнер удалён,
            # а интерфейс остался и держит адрес, из-за чего новый не поднимается
            # («Address in use»). Туннели (dhtun*) и свой интерфейс не трогаем.
            for IF in $(ls /sys/class/net 2>/dev/null); do
              case "$IF" in
                %IFACE%|dhtun*) continue ;;
              esac

              if ip -d link show "$IF" 2>/dev/null | grep -q amneziawg; then
                echo ">> убираем осиротевший интерфейс $IF"
                ip link del "$IF" 2>/dev/null || true
              fi
            done
            # нативный интерфейс больше не используется. Сам интерфейс не удаляем:
            # им владеет контейнер, и удаление выключило бы работающий туннель.
            systemctl disable --now awg-quick@awg0 >/dev/null 2>&1 || true

            echo 'net.ipv4.ip_forward = 1' > /etc/sysctl.d/99-doublehop-awg.conf
            sysctl -q -w net.ipv4.ip_forward=1

            iptables -t nat -C POSTROUTING -s %SUBNET% -o %EGRESS% -j MASQUERADE 2>/dev/null || \
              iptables -t nat -A POSTROUTING -s %SUBNET% -o %EGRESS% -j MASQUERADE
            %NAT_EXTRA%

            # Без clamp MSS крупные TCP-сегменты не влезают в MTU туннеля:
            # соединение устанавливается, но страницы не загружаются.
            iptables -t mangle -C FORWARD -p tcp --tcp-flags SYN,RST SYN -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || \
              iptables -t mangle -A FORWARD -p tcp --tcp-flags SYN,RST SYN -j TCPMSS --clamp-mss-to-pmtu

            # ufw по умолчанию запрещает routed: без этих правил туннель «подключается», но не работает
            if command -v ufw >/dev/null 2>&1; then
              ufw allow from %ENTRY_IP% to any port %TARGET_PORT% proto udp >/dev/null 2>&1 || true
              ufw route allow in on %IFACE% out on %EGRESS% comment 'doublehop awg forward' >/dev/null 2>&1 || true
              ufw route allow in on %EGRESS% out on %IFACE% comment 'doublehop awg return' >/dev/null 2>&1 || true
            fi

            echo "OK: узел готов к контейнерному запуску AmneziaWG"
            """;

        var prepared = script
            .Replace("%SERVER_CONFIG_LINES%", JoinForPrintf(serverConfig), StringComparison.Ordinal)
            .Replace("%SETCONF_LINES%", JoinForPrintf(wgConfig), StringComparison.Ordinal);

        var entryScript = ShellText.WriteFile("/opt/doublehop/amneziawg/awg-entry.sh", AwgEntryScript)
            .Replace("\r\n", "\n");
        prepared = prepared.Replace("%ENTRY_SCRIPT%", entryScript.TrimEnd(), StringComparison.Ordinal);

        return ShellText.Fill(prepared,
            ("%EXIT_NAME%", context.Exit.Name),
            ("%ENTRY_IP%", context.Entry.PublicAddress),
            ("%TARGET_PORT%", context.TargetPort.ToString()),
            ("%EGRESS%", context.Exit.PublicInterface),
            ("%ADDRESS%", address),
            ("%MTU%", mtu),
            ("%SUBNET%", subnet),
            ("%NAT_EXTRA%", natBlock),
            ("%IFACE%", InterfaceName(context)));
    }

    private string BuildNativeScript(ProtocolContext context)
    {
        var serverConfig = BuildServerInterface(context);

        var script = """
            set -euo pipefail

            # --- AmneziaWG на узле B (%EXIT_NAME%) ---
            export DEBIAN_FRONTEND=noninteractive
            . /etc/os-release 2>/dev/null || true

            # 1) зависимости сборки (официального apt-репозитория AmneziaWG нет —
            #    модуль ядра и утилиты собираются из исходников amnezia-vpn)
            if ! command -v gcc >/dev/null 2>&1 || ! command -v make >/dev/null 2>&1; then
              echo ">> установка зависимостей сборки"
              apt-get update -y
              apt-get install -y build-essential libmnl-dev libelf-dev pkg-config git ca-certificates
            fi

            # 2) amneziawg-tools: awg и awg-quick
            if ! command -v awg >/dev/null 2>&1; then
              echo ">> сборка amneziawg-tools"
              rm -rf /usr/local/src/amneziawg-tools
              git clone --depth 1 -q https://github.com/amnezia-vpn/amneziawg-tools /usr/local/src/amneziawg-tools
              make -C /usr/local/src/amneziawg-tools/src -j"$(nproc)" >/tmp/dh-awg-tools.log 2>&1 || {
                echo "ОШИБКА сборки amneziawg-tools" >&2; tail -30 /tmp/dh-awg-tools.log >&2; exit 1; }
              make -C /usr/local/src/amneziawg-tools/src install >/dev/null
            fi
            echo "tools: $(awg --version 2>&1 | head -1)"

            # 3) модуль ядра amneziawg
            if ! modinfo amneziawg >/dev/null 2>&1; then
              echo ">> сборка модуля ядра amneziawg"
              apt-get install -y "linux-headers-$(uname -r)" || true
              rm -rf /usr/local/src/amneziawg-linux-kernel-module
              git clone --depth 1 -q https://github.com/amnezia-vpn/amneziawg-linux-kernel-module \
                /usr/local/src/amneziawg-linux-kernel-module
              make -C /usr/local/src/amneziawg-linux-kernel-module/src -j"$(nproc)" >/tmp/dh-awg-mod.log 2>&1 || {
                echo "ОШИБКА сборки модуля ядра" >&2; tail -40 /tmp/dh-awg-mod.log >&2; exit 1; }
              make -C /usr/local/src/amneziawg-linux-kernel-module/src install >/tmp/dh-awg-mod-install.log 2>&1 || {
                echo "ОШИБКА установки модуля" >&2; tail -20 /tmp/dh-awg-mod-install.log >&2; exit 1; }
              depmod -a
              modprobe amneziawg
            fi
            echo "module: $(modinfo -F version amneziawg 2>/dev/null || echo unknown)"

            install -d -m 700 /etc/amnezia/amneziawg
            umask 077
            printf '%s\n' %SERVER_CONFIG_LINES% > /etc/amnezia/amneziawg/awg0.conf
            chmod 600 /etc/amnezia/amneziawg/awg0.conf

            echo 'net.ipv4.ip_forward = 1' > /etc/sysctl.d/99-doublehop-awg.conf
            sysctl -q -w net.ipv4.ip_forward=1

            systemctl enable awg-quick@awg0 >/dev/null 2>&1 || true
            systemctl restart awg-quick@awg0

            # ufw по умолчанию запрещает форвардинг (DEFAULT_FORWARD_POLICY=DROP):
            # без этих правил клиент подключается, но трафик из туннеля наружу не уходит.
            if command -v ufw >/dev/null 2>&1; then
              ufw allow from %ENTRY_IP% to any port %TARGET_PORT% proto udp >/dev/null 2>&1 || true
              ufw route allow in on %IFACE% out on %EGRESS% comment 'doublehop awg forward' >/dev/null 2>&1 || true
              ufw route allow in on %EGRESS% out on %IFACE% comment 'doublehop awg return' >/dev/null 2>&1 || true
            fi

            sleep 1
            awg show awg0 || { echo "ОШИБКА: интерфейс awg0 не поднялся" >&2; journalctl -u awg-quick@awg0 -n 40 --no-pager >&2; exit 1; }
            """;

        // printf принимает список аргументов, разделённых пробелами: каждый элемент — отдельная строка
        var printfPayload = string.Join(" ", serverConfig.Replace("\r\n", "\n").Split('\n')
            .Where(l => l.Length > 0)
            .Select(ShellText.Quote));

        script = script.Replace("%SERVER_CONFIG_LINES%", printfPayload, StringComparison.Ordinal);

        // Нативный режим тоже уважает имя интерфейса: копии протокола живут на awg1, awg2…
        var nativeIface = InterfaceName(context);
        if (!nativeIface.Equals("awg0", StringComparison.Ordinal))
            script = script.Replace("awg0", nativeIface);

        // ${ID:-} и ${PRETTY_NAME:-} должны остаться shell-переменными — они не входят в набор токенов.
        return ShellText.Fill(script,
            ("%EXIT_NAME%", context.Exit.Name),
            ("%ENTRY_IP%", context.Entry.PublicAddress),
            ("%TARGET_PORT%", context.TargetPort.ToString()),
            ("%EGRESS%", context.Exit.PublicInterface),
            ("%IFACE%", nativeIface));
    }

    /// <summary>Точка входа контейнера: создаёт интерфейс через модуль ядра хоста.</summary>
    private const string AwgEntryScript = """
        #!/bin/sh
        set -e
        IFACE="${AWG_IFACE:-awg0}"
        CONF="/etc/amnezia/amneziawg/${IFACE}.wgconf"

        echo ">> создаём интерфейс ${IFACE} через модуль ядра"
        ip link del "$IFACE" 2>/dev/null || true
        ip link add "$IFACE" type amneziawg
        awg setconf "$IFACE" "$CONF"
        [ -n "${AWG_ADDR:-}" ] && ip addr add "$AWG_ADDR" dev "$IFACE"
        [ -n "${AWG_MTU:-}" ] && ip link set mtu "$AWG_MTU" dev "$IFACE"
        ip link set "$IFACE" up

        # Маршрут к подсети клиента: она может не совпадать с подсетью серверного адреса,
        # и тогда ответы для клиента ядру некуда отдать — пакеты молча теряются.
        for net in ${AWG_CLIENT_SUBNETS:-}; do
          ip route replace "$net" dev "$IFACE" && echo ">> маршрут $net через ${IFACE}"
        done

        echo ">> OK: ${IFACE} поднят"
        exec tail -f /dev/null
        """;

    /// <summary>Убираем директивы awg-quick: их не понимает `awg setconf`.</summary>
    public static string StripAwgQuickDirectives(string config) =>
        string.Join("\n", config.Replace("\r\n", "\n").Split('\n')
            .Where(line => !line.TrimStart().StartsWith("Address", StringComparison.OrdinalIgnoreCase) &&
                           !line.TrimStart().StartsWith("MTU", StringComparison.OrdinalIgnoreCase) &&
                           !line.TrimStart().StartsWith("DNS", StringComparison.OrdinalIgnoreCase) &&
                           !line.TrimStart().StartsWith("PostUp", StringComparison.OrdinalIgnoreCase) &&
                           !line.TrimStart().StartsWith("PostDown", StringComparison.OrdinalIgnoreCase)));

    private static string JoinForPrintf(string config) =>
        string.Join(" ", config.Replace("\r\n", "\n").Split('\n')
            .Where(l => l.Length > 0)
            .Select(ShellText.Quote));

    public string BuildClientProfile(ProtocolContext context) =>
        BuildClientProfile(context, ActivePeers(context.Service).FirstOrDefault());

    /// <summary>Профиль конкретного пира: у каждого своя пара ключей и адрес.</summary>
    public string BuildClientProfile(ProtocolContext context, AwgPeer? peer) => $"""
        # AmneziaWG через double hop: {peer?.Name ?? "клиент"} -> {context.EntryHost}:{context.PublicPort} -> {context.Exit.Name}
        [Interface]
        PrivateKey = {peer?.PrivateKey ?? context.S("client_private_key")}
        Address = {peer?.Address ?? context.S("client_address")}
        DNS = {context.S("dns")}
        MTU = {context.I("mtu", 1420)}
        Jc = {context.I("jc", 5)}
        Jmin = {context.I("jmin", 50)}
        Jmax = {context.I("jmax", 1000)}
        S1 = {context.I("s1", 30)}
        S2 = {context.I("s2", 50)}{PaddingLines(context)}
        H1 = {context.S("h1")}
        H2 = {context.S("h2")}
        H3 = {context.S("h3")}
        H4 = {context.S("h4")}

        [Peer]
        PublicKey = {context.S("server_public_key")}
        Endpoint = {context.EntryHost}:{context.PublicPort}
        AllowedIPs = 0.0.0.0/0, ::/0
        PersistentKeepalive = 25
        """;

    public string BuildVerificationCommand(ProtocolContext context) => context.B("docker", false)
        ? $"docker inspect -f '{{{{.State.Status}}}}' {Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)} 2>/dev/null; awg show {InterfaceName(context)} 2>/dev/null | grep -cE '^peer:'; awg show {InterfaceName(context)} 2>/dev/null | head -n 6"
        : $"systemctl is-active awg-quick@{InterfaceName(context)}; awg show {InterfaceName(context)} | head -n 12";

    public IReadOnlyList<string> Characteristics(ProtocolContext context) => new[]
    {
        "транспорт: UDP",
        $"публичный порт A: {context.PublicPort} (DNAT)",
        $"порт сервиса B: {context.TargetPort}",
        PeersCharacteristic(context),
        TunnelCharacteristic(context),
        SubnetCharacteristic(context),
        $"обфускация: Jc={context.I("jc", 5)} S1={context.I("s1", 30)} S2={context.I("s2", 50)}",
        PaddingCharacteristic(context),
        $"MTU: {context.I("mtu", 1420)}",
        context.B("docker", false)
            ? $"режим: Docker ({Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)})"
            : "режим: нативно (awg-quick@awg0 + systemd)"
    };

    /// <summary>
    /// Предупреждение, если клиент оказался в другой подсети, чем сервер:
    /// это допустимо, но MASQUERADE должен покрывать обе (иначе «подключается, но не в сети»).
    /// </summary>
    public static string SubnetCharacteristic(ProtocolContext context)
    {
        var server = Subnet(context.S("server_address"));
        var client = Subnet(context.S("client_address"));

        return server == client
            ? $"подсеть туннеля: {server}"
            : $"подсеть туннеля: {server}, клиент в другой подсети ({client}) — NAT включён для обеих";
    }

    /// <summary>
    /// Подсети, для которых нужен MASQUERADE: серверная и (если отличается) клиентская.
    /// Клиент может быть в другой подсети — тогда без второй подсети его трафик уходит
    /// в интернет с внутренним адресом и ответы не возвращаются.
    /// </summary>
    public static IReadOnlyList<string> TunnelSubnets(ProtocolContext context)
    {
        var subnets = new List<string> { Subnet(context.S("server_address")) };

        // каждый пир может быть в своей подсети — NAT и маршруты нужны для всех
        foreach (var peer in ActivePeers(context.Service))
        {
            var net = TunnelMath.Subnet(peer.Address);
            if (!string.IsNullOrWhiteSpace(net) && !subnets.Contains(net, StringComparer.Ordinal))
                subnets.Add(net);
        }

        // совместимость со старыми проектами, где клиент лежал в настройках
        var legacy = context.S("client_address");
        if (!string.IsNullOrWhiteSpace(legacy))
        {
            var net = Subnet(legacy);
            if (!subnets.Contains(net, StringComparer.Ordinal)) subnets.Add(net);
        }

        return subnets;
    }

    /// <summary>Строка о S3/S4 для панели характеристик.</summary>
    private static string PaddingCharacteristic(ProtocolContext context)
    {
        var s3 = context.I("s3", 0);
        var s4 = context.I("s4", 0);

        if (s3 == 0 && s4 == 0)
            return "S3/S4: не заданы (padding cookie и transport)";

        var values = new List<string>();
        if (s3 > 0) values.Add($"S3={s3}");
        if (s4 > 0) values.Add($"S4={s4}");

        var warning = values.Any(v => int.Parse(v.Split('=')[1]) < 12) ? " · меньше 12: header protection недоступен" : "";
        return $"padding cookie/transport: {string.Join(" ", values)}{warning}";
    }

    /// <summary>
    /// Через какой туннель уходит трафик протокола: A → туннель → B.
    /// </summary>
    private static string TunnelCharacteristic(ProtocolContext context)
    {
        var tunnels = TunnelBuilder.TunnelsOf(context.Project, context.Service);

        if (tunnels.Count == 0)
            return "туннель A ↔ B: не задан — трафик идёт напрямую на узел B";

        var list = string.Join(", ", tunnels.Select(t =>
            $"«{t.Name}» ({TunnelBuilder.InterfaceOf(t)} → {TunnelMath.Host(t.PeerB.Address)})"));

        return $"туннель A ↔ B: {list}";
    }
    /// <summary>Строка о пирах для панели характеристик.</summary>
    private static string PeersCharacteristic(ProtocolContext context)
    {
        var peers = ActivePeers(context.Service);

        if (peers.Count == 0)
            return "устройства: не заданы";

        var addresses = peers.Select(p => p.Address).ToList();
        var range = addresses.Count == 1 ? addresses[0] : $"{addresses.First()} … {addresses.Last()}";

        return $"устройства ({peers.Count}): {range}";
    }
    private static string Subnet(string address)
    {
        var slash = address.IndexOf('/');
        if (slash < 0) return address;

        var parts = address[..slash].Split('.');
        if (parts.Length != 4) return address;

        return $"{parts[0]}.{parts[1]}.{parts[2]}.0/24";
    }
}
