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
        Key = "amneziawg",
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
            new SettingField("server_private_key", "Приватный ключ сервера", SettingFieldKind.Secret, IsGenerated: true),
            new SettingField("server_public_key", "Публичный ключ сервера", SettingFieldKind.Text, IsGenerated: true),
            new SettingField("client_private_key", "Приватный ключ клиента", SettingFieldKind.Secret, IsGenerated: true),
            new SettingField("client_public_key", "Публичный ключ клиента", SettingFieldKind.Text, IsGenerated: true),
            new SettingField("server_address", "Адрес сервера", SettingFieldKind.Text, "10.66.66.1/24"),
            new SettingField("client_address", "Адрес клиента", SettingFieldKind.Text, "10.66.66.2/32"),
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
        if (string.IsNullOrWhiteSpace(service.Setting("server_private_key")))
        {
            var server = WireGuardKeyPair.Generate();
            service.Set("server_private_key", server.PrivateKey);
            service.Set("server_public_key", server.PublicKey);
        }

        if (string.IsNullOrWhiteSpace(service.Setting("client_private_key")))
        {
            var client = WireGuardKeyPair.Generate();
            service.Set("client_private_key", client.PrivateKey);
            service.Set("client_public_key", client.PublicKey);
        }

        foreach (var key in new[] { "h1", "h2", "h3", "h4" })
        {
            if (string.IsNullOrWhiteSpace(service.Setting(key)))
                service.Set(key, SecretGen.Range(5, 2_147_483_647).ToString());
        }
    }

    /// <summary>Секция [Interface] сервера AmneziaWG.</summary>
    public static string BuildServerInterface(ProtocolContext context) => $"""
        [Interface]
        PrivateKey = {context.S("server_private_key")}
        Address = {context.S("server_address")}
        ListenPort = {context.TargetPort}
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
        PostUp = iptables -t nat -A POSTROUTING -s {Subnet(context.S("server_address"))} -o {context.Exit.PublicInterface} -j MASQUERADE
        PostDown = iptables -t nat -D POSTROUTING -s {Subnet(context.S("server_address"))} -o {context.Exit.PublicInterface} -j MASQUERADE

        [Peer]
        PublicKey = {context.S("client_public_key")}
        AllowedIPs = {context.S("client_address")}
        """;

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
        var address = context.S("server_address");
        var mtu = context.I("mtu", 1420);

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
                  AWG_IFACE: awg0
                  AWG_ADDR: {address}
                  AWG_MTU: "{mtu}"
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
        var address = context.S("server_address");
        var mtu = context.I("mtu", 1420).ToString();
        var subnet = Subnet(address);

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
            printf '%s\n' %SERVER_CONFIG_LINES% > /opt/doublehop/amneziawg/awg0.conf
            printf '%s\n' %SETCONF_LINES% > /opt/doublehop/amneziawg/awg0.wgconf
            chmod 600 /opt/doublehop/amneziawg/awg0.conf /opt/doublehop/amneziawg/awg0.wgconf
            %ENTRY_SCRIPT%
            # артефакт прежних версий: entrypoint лежал в корне каталога
            rm -f /opt/doublehop/awg-entry.sh

            # нативный интерфейс больше не используется
            systemctl disable --now awg-quick@awg0 >/dev/null 2>&1 || true
            ip link del awg0 >/dev/null 2>&1 || true

            echo 'net.ipv4.ip_forward = 1' > /etc/sysctl.d/99-doublehop-awg.conf
            sysctl -q -w net.ipv4.ip_forward=1

            iptables -t nat -C POSTROUTING -s %SUBNET% -o %EGRESS% -j MASQUERADE 2>/dev/null || \
              iptables -t nat -A POSTROUTING -s %SUBNET% -o %EGRESS% -j MASQUERADE

            # Без clamp MSS крупные TCP-сегменты не влезают в MTU туннеля:
            # соединение устанавливается, но страницы не загружаются.
            iptables -t mangle -C FORWARD -p tcp --tcp-flags SYN,RST SYN -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || \
              iptables -t mangle -A FORWARD -p tcp --tcp-flags SYN,RST SYN -j TCPMSS --clamp-mss-to-pmtu

            # ufw по умолчанию запрещает routed: без этих правил туннель «подключается», но не работает
            if command -v ufw >/dev/null 2>&1; then
              ufw allow from %ENTRY_IP% to any port %TARGET_PORT% proto udp >/dev/null 2>&1 || true
              ufw route allow in on awg0 out on %EGRESS% comment 'doublehop awg forward' >/dev/null 2>&1 || true
              ufw route allow in on %EGRESS% out on awg0 comment 'doublehop awg return' >/dev/null 2>&1 || true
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
            ("%SUBNET%", subnet));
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
              ufw route allow in on awg0 out on %EGRESS% comment 'doublehop awg forward' >/dev/null 2>&1 || true
              ufw route allow in on %EGRESS% out on awg0 comment 'doublehop awg return' >/dev/null 2>&1 || true
            fi

            sleep 1
            awg show awg0 || { echo "ОШИБКА: интерфейс awg0 не поднялся" >&2; journalctl -u awg-quick@awg0 -n 40 --no-pager >&2; exit 1; }
            """;

        // printf принимает список аргументов, разделённых пробелами: каждый элемент — отдельная строка
        var printfPayload = string.Join(" ", serverConfig.Replace("\r\n", "\n").Split('\n')
            .Where(l => l.Length > 0)
            .Select(ShellText.Quote));

        script = script.Replace("%SERVER_CONFIG_LINES%", printfPayload, StringComparison.Ordinal);

        // ${ID:-} и ${PRETTY_NAME:-} должны остаться shell-переменными — они не входят в набор токенов.
        return ShellText.Fill(script,
            ("%EXIT_NAME%", context.Exit.Name),
            ("%ENTRY_IP%", context.Entry.PublicAddress),
            ("%TARGET_PORT%", context.TargetPort.ToString()),
            ("%EGRESS%", context.Exit.PublicInterface));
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

    public string BuildClientProfile(ProtocolContext context) => $"""
        # AmneziaWG через double hop: клиент -> {context.EntryHost}:{context.PublicPort} (A, DNAT) -> {context.Exit.Name}:{context.TargetPort}
        [Interface]
        PrivateKey = {context.S("client_private_key")}
        Address = {context.S("client_address")}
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
        ? $"docker inspect -f '{{{{.State.Status}}}}' {Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)} 2>/dev/null; awg show awg0 2>/dev/null | head -n 8"
        : "systemctl is-active awg-quick@awg0; awg show awg0 | head -n 12";

    public IReadOnlyList<string> Characteristics(ProtocolContext context) => new[]
    {
        "транспорт: UDP",
        $"публичный порт A: {context.PublicPort} (DNAT)",
        $"порт сервиса B: {context.TargetPort}",
        $"адрес клиента: {context.S("client_address")}",
        $"обфускация: Jc={context.I("jc", 5)} S1={context.I("s1", 30)} S2={context.I("s2", 50)}",
        PaddingCharacteristic(context),
        $"MTU: {context.I("mtu", 1420)}",
        context.B("docker", false)
            ? $"режим: Docker ({Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)})"
            : "режим: нативно (awg-quick@awg0 + systemd)"
    };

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

    private static string Subnet(string address)
    {
        var slash = address.IndexOf('/');
        if (slash < 0) return address;

        var parts = address[..slash].Split('.');
        if (parts.Length != 4) return address;

        return $"{parts[0]}.{parts[1]}.{parts[2]}.0/24";
    }
}
