using System.Text;
using System.Text.RegularExpressions;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;

namespace DoubleHop.Core.Config;

/// <summary>
/// Генерация docker-compose для узлов. Всё, что можно, живёт в контейнерах:
/// на A — HAProxy и UDP-хоп (nftables применяет sidecar-контейнер),
/// на B — протоколы и AmneziaWG (интерфейс поднимает модуль ядра внутри контейнера).
/// </summary>
public static class ComposeBuilder
{
    public const string Directory = "/opt/doublehop";
    public const string ComposePath = Directory + "/docker-compose.yml";
    public const string EnvPath = Directory + "/.env";

    public const string HaproxyDirectory = Directory + "/haproxy";
    public const string HaproxyConfigPath = HaproxyDirectory + "/haproxy.cfg";

    public const string NftDirectory = Directory + "/nft";
    public const string UdpRulesPath = NftDirectory + "/udp-dnat.nft";

    public const string NetopsDirectory = Directory + "/netops";
    public const string NetopsDockerfilePath = NetopsDirectory + "/Dockerfile";
    public const string NetopsScriptPath = NetopsDirectory + "/entry.sh";
    public const string NetopsImage = "doublehop/netops:1";

    public const string AmneziaWgDirectory = Directory + "/amneziawg";

    public const string ProjectName = "doublehop";

    /// <summary>Использует ли сервис Docker (иначе разворачивается нативно).</summary>
    public static bool IsDocker(PublishedService service)
    {
        var definition = ProtocolRegistry.TryGet(service.ProtocolKey)?.Definition;
        if (definition is null) return false;

        var flag = service.Setting("docker");
        if (string.IsNullOrWhiteSpace(flag)) return definition.DockerByDefault;

        return flag.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    public static List<PublishedService> DockerServices(VpnProject project) =>
        project.Services.Where(s => s.Enabled && IsDocker(s)).ToList();

    public static List<PublishedService> NativeServices(VpnProject project) =>
        project.Services.Where(s => s.Enabled && !IsDocker(s)).ToList();

    /// <summary>docker-compose.yml узла B: все протоколы в контейнерах.</summary>
    public static string BuildExitCompose(VpnProject project)
    {
        // На B остаются протоколы, которые завершаются на выходном узле.
        // Клиентский AmneziaWG поднимается на узле A и уходит в туннель.
        var services = DockerServices(project).Where(s => s.ProtocolKey != ProtocolType.amneziawg).ToList();
        var sb = new StringBuilder();

        sb.AppendLine("# DoubleHop :: docker-compose.yml для узла B (выход)");
        sb.AppendLine($"# Сгенерировано {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}. Файл перезаписывается утилитой.");
        sb.AppendLine($"# Каталог: {Directory} (секреты — в .env)");
        sb.AppendLine("# ВАЖНО: network_mode: host обязателен, иначе Docker публикует порты");
        sb.AppendLine("#        своими правилами iptables в обход ufw.");
        sb.AppendLine($"name: {ProjectName}");
        sb.AppendLine();
        sb.AppendLine("services:");

        if (services.Count == 0)
        {
            sb.AppendLine("  # нет контейнерных сервисов (все протоколы развёрнуты нативно)");
            sb.AppendLine("  placeholder:");
            sb.AppendLine("    image: hello-world");
            sb.AppendLine("    profiles: [\"never\"]");
            sb.AppendLine("    restart: \"no\"");
        }

        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedContainers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Туннель A <-> B: на узле B это серверная сторона
        foreach (var tunnel in project.Tunnels.Where(t => t.Enabled))
            AppendFragment(sb, TunnelBuilder.ComposeFragment(tunnel), $"туннель «{tunnel.Name}»", usedKeys, usedContainers);

        foreach (var service in services)
        {
            var provider = ProtocolRegistry.Get(service.ProtocolKey);
            var context = ProtocolRegistry.CreateContext(project, service);
            var fragment = provider.BuildComposeService(context);

            if (fragment is null) continue;

            AppendFragment(sb, fragment, provider.Definition.DisplayName, usedKeys, usedContainers);
        }

        sb.AppendLine();
        return sb.ToString();
    }

    /// <summary>
    /// Добавляет фрагмент сервиса, не допуская дублей: одинаковый контейнер означает
    /// тот же хоп и второй раз не описывается, занятый ключ получает суффикс.
    /// </summary>
    private static void AppendFragment(StringBuilder sb, string fragment, string? displayName,
        HashSet<string> keys, HashSet<string> containers)
    {
        var key = ComposeKey(fragment);
        var container = ContainerName(fragment);

        if (container is not null && !containers.Add(container))
        {
            sb.AppendLine();
            sb.AppendLine($"  # {displayName}: пропущен — контейнер {container} " +
                          "уже описан выше (совпадают адрес и хоп)");
            return;
        }

        if (key is not null && !keys.Add(key))
        {
            var unique = key;
            var index = 2;
            while (!keys.Add(unique = $"{key}-{index}")) index++;

            fragment = RenameServiceKey(fragment, key, unique);
        }

        sb.AppendLine();
        sb.Append(fragment.TrimEnd());
        sb.AppendLine();
    }
    /// <summary>Ключ сервиса из фрагмента compose (первая строка, заканчивающаяся двоеточием).</summary>
    private static string? ComposeKey(string fragment)
    {
        foreach (var line in fragment.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            return trimmed.EndsWith(':') ? trimmed[..^1].Trim() : null;
        }

        return null;
    }

    private static string? ContainerName(string fragment)
    {
        var match = Regex.Match(fragment, @"^\s*container_name:\s*(\S+)\s*$", RegexOptions.Multiline);
        return match.Success ? match.Groups[1].Value.Trim('"', '\'') : null;
    }

    private static string RenameServiceKey(string fragment, string oldKey, string newKey)
    {
        var lines = fragment.Replace("\r\n", "\n").Split('\n').ToList();

        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Trim() == oldKey + ":")
            {
                lines[i] = lines[i].Replace(oldKey + ":", newKey + ":");
                break;
            }
        }

        return string.Join("\n", lines);
    }

    /// <summary>Переменные окружения сервиса в формате .env.</summary>
    public static string BuildExitEnv(VpnProject project)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# DoubleHop :: секреты контейнеров. Права 0600, не пересылать.");
        sb.AppendLine($"# Сгенерировано {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");

        foreach (var service in DockerServices(project))
        {
            sb.AppendLine();
            sb.AppendLine($"# {ProtocolRegistry.Get(service.ProtocolKey).Definition.DisplayName} " +
                          $"(A:{service.PublicPort} -> B:{service.TargetPort})");
            foreach (var (name, value) in EnvironmentOf(service))
                sb.AppendLine($"{name}={value}");
        }

        return sb.ToString();
    }

    /// <summary>docker-compose.yml узла A: HAProxy и/или контейнер, применяющий nftables.</summary>
    public static string BuildEntryCompose(VpnProject project, VpsNode entry)
    {
        var tcp = HaproxyConfigBuilder.TcpServices(project, entry);
        var hasTcp = tcp.Count > 0;
        var hasUdp = UdpRelayBuilder.UdpServices(project, entry).Count > 0;
        var sb = new StringBuilder();

        sb.AppendLine("# DoubleHop :: docker-compose.yml для узла A (вход)");
        sb.AppendLine($"# Сгенерировано {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}. Файл перезаписывается утилитой.");
        if (hasTcp)
            sb.AppendLine($"# Конфиг HAProxy: {HaproxyConfigPath}");
        if (hasUdp)
            sb.AppendLine($"# Правила UDP DNAT: {UdpRulesPath} (применяет контейнер udp-dnat)");
        sb.AppendLine($"name: {ProjectName}");
        sb.AppendLine();
        sb.AppendLine("services:");

        var entryKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entryContainers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Туннель A <-> B: на узле A это клиентская сторона
        foreach (var tunnel in project.Tunnels.Where(t => t.Enabled))
            AppendFragment(sb, TunnelBuilder.ComposeFragment(tunnel), $"туннель «{tunnel.Name}»", entryKeys, entryContainers);

        // Клиентский AmneziaWG поднимается здесь, на входном узле
        foreach (var service in DockerServices(project).Where(s => s.ProtocolKey == ProtocolType.amneziawg))
        {
            var provider = ProtocolRegistry.Get(service.ProtocolKey);
            var context = ProtocolRegistry.CreateContext(project, service);
            var fragment = provider.BuildComposeService(context);

            if (fragment is null) continue;

            AppendFragment(sb, fragment, provider.Definition.DisplayName, entryKeys, entryContainers);
        }

        if (!hasTcp && !hasUdp)
        {
            sb.AppendLine("  # нет включённых сервисов — нечего разворачивать");
            sb.AppendLine("  placeholder:");
            sb.AppendLine("    image: hello-world");
            sb.AppendLine("    profiles: [\"never\"]");
            sb.AppendLine("    restart: \"no\"");
        }

        if (hasTcp)
        {
            sb.AppendLine("  haproxy:");
            sb.AppendLine("    image: haproxy:3.2");
            sb.AppendLine("    container_name: doublehop-haproxy");
            sb.AppendLine("    restart: unless-stopped");
            sb.AppendLine("    network_mode: host");
            // Образ по умолчанию сбрасывает привилегии и не может занять :443 —
            // запускаем от root внутри контейнера и явно задаём команду.
            sb.AppendLine("    user: \"0:0\"");
            sb.AppendLine("    cap_add:");
            sb.AppendLine("      - NET_BIND_SERVICE");
            sb.AppendLine("    command: [\"haproxy\", \"-W\", \"-db\", \"-f\", \"/usr/local/etc/haproxy/haproxy.cfg\"]");
            sb.AppendLine("    volumes:");
            sb.AppendLine($"      - {HaproxyConfigPath}:/usr/local/etc/haproxy/haproxy.cfg:ro");
            sb.AppendLine("    healthcheck:");
            sb.AppendLine("      test: [\"CMD\", \"haproxy\", \"-c\", \"-f\", \"/usr/local/etc/haproxy/haproxy.cfg\"]");
            sb.AppendLine("      interval: 30s");
            sb.AppendLine("      timeout: 5s");
            sb.AppendLine("      retries: 3");
        }

        if (hasUdp)
        {
            if (hasTcp) sb.AppendLine();
            sb.AppendLine("  # nftables живёт в ядре, поэтому контейнер лишь применяет правила при старте");
            sb.AppendLine("  # и снимает их при остановке — так не остаётся «мусора» в системе.");
            sb.AppendLine("  udp-dnat:");
            sb.AppendLine("    build: ./netops");
            sb.AppendLine($"    image: {NetopsImage}");
            sb.AppendLine("    container_name: doublehop-udp-dnat");
            sb.AppendLine("    restart: unless-stopped");
            sb.AppendLine("    network_mode: host");
            sb.AppendLine("    cap_add:");
            sb.AppendLine("      - NET_ADMIN");
            sb.AppendLine("    volumes:");
            sb.AppendLine($"      - {UdpRulesPath}:/rules.nft:ro");
            // общий volume для метки «правила уже применены новым контейнером»
            sb.AppendLine("      - doublehop-state:/run");
            sb.AppendLine("    environment:");
            sb.AppendLine("      RULES_FILE: /rules.nft");
            sb.AppendLine("      CLEANUP_ON_STOP: \"1\"");
        }

        if (hasUdp)
        {
            sb.AppendLine();
            sb.AppendLine("volumes:");
            sb.AppendLine("  doublehop-state:");
        }

        sb.AppendLine();
        return sb.ToString();
    }

    /// <summary>Dockerfile вспомогательного контейнера с nftables.</summary>
    public static string NetopsDockerfile => """
        # Минимальный образ с nftables для применения правил ядра
        FROM alpine:3.20
        RUN apk add --no-cache nftables
        COPY entry.sh /entry.sh
        RUN chmod +x /entry.sh
        ENTRYPOINT ["/bin/sh", "/entry.sh"]
        """;

    /// <summary>Точка входа вспомогательного контейнера: применяет правила и держит их.</summary>
    public static string NetopsEntryScript => """
        #!/bin/sh
        set -e
        RULES="${RULES_FILE:-/rules.nft}"
        STATE="/run/doublehop-nft.owner"
        # PID у контейнера всегда 1, поэтому владельца определяем по UUID
        ME="$(cat /proc/sys/kernel/random/uuid 2>/dev/null || echo "$$-$(date +%s%N)")"

        cleanup() {
          # Снимаем таблицу только если её всё ещё «владеет» этот контейнер.
          # При пересоздании Docker может прислать SIGTERM уже после того, как новый
          # контейнер применил правила — тогда удалять нельзя, иначе останемся без правил.
          if [ "$(cat "$STATE" 2>/dev/null)" = "$ME" ]; then
            echo ">> удаляем таблицу doublehop"
            nft delete table ip doublehop 2>/dev/null || true
            rm -f "$STATE" 2>/dev/null || true
          else
            echo ">> таблицу уже применяет другой контейнер, ничего не трогаем"
          fi
        }

        if [ "${CLEANUP_ON_STOP:-0}" = "1" ]; then
          trap 'cleanup; exit 0' TERM INT
        fi

        echo ">> применяем правила из ${RULES}"
        nft delete table ip doublehop 2>/dev/null || true
        nft -f "$RULES"
        echo "$ME" > "$STATE" 2>/dev/null || true

        nft list table ip doublehop | head -n 10
        echo ">> правила применены"

        while true; do
          sleep 3600 &
          wait $!
        done
        """;

    /// <summary>Образ контейнера: из настроек сервиса, иначе протокольный по умолчанию.</summary>
    public static string ResolveImage(PublishedService service)
    {
        var configured = service.Setting("image");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;

        return service.ProtocolKey switch
        {
            ProtocolType.mtproto => Protocols.Providers.MtProtoProvider.DefaultImage,
            ProtocolType.tgwebproxy => Protocols.Providers.TgWebProxyProvider.DefaultImage,
            ProtocolType.socks5 => Protocols.Providers.Socks5Provider.DefaultImage,
            ProtocolType.amneziawg => Protocols.Providers.AmneziaWgProvider.DefaultImage,
            _ => service.ProtocolKey + ":latest"
        };
    }

    /// <summary>Переменные окружения сервиса для .env.</summary>
    private static IEnumerable<(string Name, string Value)> EnvironmentOf(PublishedService service)
    {
        switch (service.ProtocolKey)
        {
            case ProtocolType.mtproto:
                yield return ("MT_SECRET", service.Setting("secret"));
                yield return ("MT_WORKERS", string.IsNullOrWhiteSpace(service.Setting("workers")) ? "4" : service.Setting("workers"));
                yield return ("MT_TAG", service.Setting("tag"));
                break;

            case ProtocolType.socks5:
                yield return ("SOCKS_USER", service.Setting("user"));
                yield return ("SOCKS_PASSWORD", service.Setting("password"));
                yield return ("SOCKS_PORT", service.TargetPort.ToString());
                break;

            case ProtocolType.tgwebproxy:
                yield return ("TGWP_DOMAIN", service.Setting("domain"));
                yield return ("TGWP_SECRET", service.Setting("secret"));
                yield return ("TGWP_EMAIL", service.Setting("acme_email"));
                break;
        }
    }

    /// <summary>Имя контейнера для сервиса (как в настройках, иначе по протоколу).</summary>
    public static string ContainerName(PublishedService service)
    {
        var configured = service.Setting("container");
        if (!string.IsNullOrWhiteSpace(configured))
            return Protocols.Providers.Socks5Provider.SanitizeName(configured, "doublehop-" + service.ProtocolKey);

        return service.ProtocolKey switch
        {
            ProtocolType.mtproto => Protocols.Providers.MtProtoProvider.DefaultContainer,
            ProtocolType.tgwebproxy => Protocols.Providers.TgWebProxyProvider.DefaultContainer,
            ProtocolType.socks5 => Protocols.Providers.Socks5Provider.DefaultContainer,
            ProtocolType.amneziawg => Protocols.Providers.AmneziaWgProvider.DefaultContainer,
            _ => "doublehop-" + Sanitize(service.ProtocolKey.ToString())
        };
    }

    public static string Sanitize(string value)
    {
        var cleaned = new string(value.Trim().ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-')
            .ToArray());
        return cleaned.Trim('-') is { Length: > 0 } result ? result : "service";
    }

    /// <summary>Скрипт записи файла с правами (для секретов — 0600).</summary>
    public static string WriteFile(string path, string content, string mode = "644") =>
        Shell.ShellText.WriteFile(path, content) + $"chmod {mode} {path}\n";
}
