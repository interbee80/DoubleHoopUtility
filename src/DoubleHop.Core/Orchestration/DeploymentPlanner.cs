using DoubleHop.Core.Config;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;
using DoubleHop.Core.Protocols.Providers;
using DoubleHop.Core.Shell;

namespace DoubleHop.Core.Orchestration;

/// <summary>Один шаг развёртывания: скрипт, который исполняется на конкретном узле.</summary>
public sealed record DeploymentStep(
    string Title,
    string NodeName,
    Guid NodeId,
    string Script,
    bool Critical = true,
    string? Notes = null);

public sealed class DeploymentPlan
{
    public string Title { get; init; } = "План развёртывания";
    public List<DeploymentStep> Steps { get; init; } = new();
    public List<string> Warnings { get; init; } = new();

    public int CriticalCount => Steps.Count(s => s.Critical);
}

/// <summary>
/// План приведения узлов к желаемому состоянию. Всё, что можно, выносится в docker-compose:
/// на A — HAProxy и контейнер с nftables, на B — протоколы (AmneziaWG поднимает интерфейс
/// внутри контейнера через модуль ядра). На хостах остаются только kernel-вещи:
/// модуль amneziawg, masquerade и правила фаервола.
/// </summary>
public static class DeploymentPlanner
{
    public static DeploymentPlan Build(VpnProject project, bool includeEntry = true, bool includeExit = true)
    {
        var plan = new DeploymentPlan { Title = $"Развёртывание {project.Name}" };

        var entry = project.Entry;
        var exit = project.Exit;

        if (entry is null || exit is null)
        {
            plan.Warnings.Add("В проекте должны быть узлы A (вход) и B (выход).");
            return plan;
        }

        // Конфликты портов и адресов ловим до развёртывания: иначе протоколы
        // мешают друг другу, а туннель «подключается, но не работает».
        foreach (var message in ProjectValidator.Validate(project)
                     .Select(i => $"[{i.Severity}] {i.Title}: {i.Detail}")
                     .Distinct(StringComparer.Ordinal))
        {
            plan.Warnings.Add(message);
        }

        if (string.IsNullOrWhiteSpace(entry.PublicAddress))
            plan.Warnings.Add($"У узла {entry.Name} не задан публичный адрес.");

        if (string.IsNullOrWhiteSpace(exit.PublicAddress))
            plan.Warnings.Add($"У узла {exit.Name} не задан адрес.");

        var tcp = HaproxyConfigBuilder.TcpServices(project, entry);
        var udp = UdpRelayBuilder.UdpServices(project, entry);
        var dockerServices = ComposeBuilder.DockerServices(project);
        var nativeServices = ComposeBuilder.NativeServices(project);

        if (tcp.Count == 0 && udp.Count == 0)
            plan.Warnings.Add("Нет включённых сервисов — разворачивать нечего.");


        // Защита от «осиротевших» сервисов: узел A пропускает только свои сервисы,
        // и такой сервис молча выпадет из конфига HAProxy.
        foreach (var service in project.Services.Where(s => s.Enabled && s.EntryNodeId != entry.Id))
        {
            var provider = ProtocolRegistry.TryGet(service.ProtocolKey);
            plan.Warnings.Add(
                $"Сервис {provider?.Definition.ShortName ?? service.ProtocolKey.ToString()} привязан к узлу " +
                $"{project.FindNode(service.EntryNodeId)?.Name ?? "?"}, а вход — {entry.Name}: он не попадёт в конфиг.");
        }

        if (includeEntry)
        {
            plan.Steps.Add(new DeploymentStep(
                $"Узел A: подготовка ({entry.Name})",
                entry.Name,
                entry.Id,
                BuildEntryPreflightScript(entry),
                Notes: "Docker (если нет), ip_forward, каталог /opt/doublehop"));

            // Туннели A <-> B: на входном узле это клиентская сторона.
            // Шаг на каждый туннель — их может быть несколько.
            foreach (var tunnel in project.Tunnels.Where(t => t.Enabled))
            {
                plan.Steps.Add(new DeploymentStep(
                    $"Узел A: туннель «{tunnel.Name}» (подготовка)",
                    entry.Name,
                    entry.Id,
                    TunnelBuilder.PrepareScript(project, tunnel, isEntrySide: true),
                    Notes: $"{TunnelBuilder.InterfaceOf(tunnel)}, {TunnelBuilder.DirectoryOf(tunnel)}, порт {tunnel.ListenPort}"));
            }

            // Клиентский AmneziaWG поднимается на A и уводит трафик в туннель
            foreach (var service in dockerServices.Where(s => s.ProtocolKey == ProtocolType.amneziawg))
            {
                var provider = ProtocolRegistry.Get(service.ProtocolKey);
                var context = ProtocolRegistry.CreateContext(project, service);
                var prep = provider.BuildHostPreparationScript(context);

                if (prep is null) continue;

                plan.Steps.Add(new DeploymentStep(
                    $"Узел A: {provider.Definition.DisplayName} — подготовка хоста",
                    entry.Name,
                    entry.Id,
                    prep,
                    Notes: provider is AmneziaWgProvider
                        ? $"модуль ядра и конфиги в {ComposeBuilder.AmneziaWgDirectory}"
                        : $"конфиги в {ComposeBuilder.Directory}"));
            }

            if (tcp.Count > 0 || udp.Count > 0 || dockerServices.Any(s => s.ProtocolKey == ProtocolType.amneziawg))
            {
                var parts = new List<string>(project.Tunnels.Where(t => t.Enabled).Select(t => $"туннель «{t.Name}»"));
                if (dockerServices.Any(s => s.ProtocolKey == ProtocolType.amneziawg)) parts.Add("AmneziaWG");
                if (tcp.Count > 0) parts.Add($"HAProxy ({tcp.Count} TCP)");
                if (udp.Count > 0) parts.Add($"nftables-хоп ({udp.Count} UDP)");

                plan.Steps.Add(new DeploymentStep(
                    $"Узел A: docker compose — {string.Join(", ", parts)}",
                    entry.Name,
                    entry.Id,
                    BuildEntryComposeScript(project, entry),
                    Notes: $"{ComposeBuilder.ComposePath}, /opt/doublehop/tunnel-*, {ComposeBuilder.HaproxyDirectory}"));
            }

            plan.Steps.Add(new DeploymentStep(
                "Узел A: фаервол и маршрутизация в туннель",
                entry.Name,
                entry.Id,
                BuildEntryFirewallScript(project, entry),
                Notes: "публичные порты протоколов + NAT в туннель A ↔ B"));
        }

        if (includeExit)
        {
            plan.Steps.Add(new DeploymentStep(
                $"Узел B: подготовка ({exit.Name})",
                exit.Name,
                exit.Id,
                BuildExitPreflightScript(exit),
                Notes: "Docker, каталог /opt/doublehop"));

            // Туннель A <-> B: на выходном узле это серверная сторона
            foreach (var tunnel in project.Tunnels.Where(t => t.Enabled))
            {
                plan.Steps.Add(new DeploymentStep(
                    $"Узел B: туннель «{tunnel.Name}» (подготовка)",
                    exit.Name,
                    exit.Id,
                    TunnelBuilder.PrepareScript(project, tunnel, isEntrySide: false),
                    Notes: $"{TunnelBuilder.InterfaceOf(tunnel)}, {TunnelBuilder.DirectoryOf(tunnel)}, порт {tunnel.ListenPort}"));
            }

            // Модуль ядра нужен для интерфейса туннеля и клиентского AWG
            foreach (var service in dockerServices.Where(s => s.ProtocolKey != ProtocolType.amneziawg))
            {
                var provider = ProtocolRegistry.Get(service.ProtocolKey);
                var context = ProtocolRegistry.CreateContext(project, service);
                var prep = provider.BuildHostPreparationScript(context);

                if (prep is null) continue;

                plan.Steps.Add(new DeploymentStep(
                    $"Узел B: {provider.Definition.DisplayName} — подготовка хоста",
                    exit.Name,
                    exit.Id,
                    prep,
                    Notes: provider is AmneziaWgProvider
                        ? $"модуль ядра и конфиги в {ComposeBuilder.AmneziaWgDirectory}"
                        : $"конфиги в {ComposeBuilder.Directory}"));
            }

            if (dockerServices.Count > 0 || project.Tunnel.Enabled)
            {
                var names = new List<string> { "туннель" };
                names.AddRange(dockerServices.Where(s => s.ProtocolKey != ProtocolType.amneziawg).Select(s => s.ProtocolKey.ToString()));

                plan.Steps.Add(new DeploymentStep(
                    $"Узел B: docker compose ({string.Join(", ", names)})",
                    exit.Name,
                    exit.Id,
                    BuildExitComposeScript(project, exit),
                    Notes: $"{ComposeBuilder.ComposePath} + секреты в {ComposeBuilder.EnvPath}"));
            }

            foreach (var service in nativeServices)
            {
                var provider = ProtocolRegistry.Get(service.ProtocolKey);
                var context = ProtocolRegistry.CreateContext(project, service);
                var node = project.FindNode(service.ExitNodeId) ?? exit;

                plan.Steps.Add(new DeploymentStep(
                    $"Узел {node.Name}: {provider.Definition.DisplayName} :{service.TargetPort} (нативно)",
                    node.Name,
                    node.Id,
                    provider.BuildServerSetupScript(context),
                    Notes: provider.Definition.HopKind));
            }

            plan.Steps.Add(new DeploymentStep(
                "Узел B: фаервол (только туннель)",
                exit.Name,
                exit.Id,
                BuildExitFirewallScript(project, exit),
                Notes: "ufw: SSH, порты туннелей только с узла A, сервисы только внутри туннеля"));
        }

        return plan;
    }

    /// <summary>Документы для предпросмотра в UI (без выполнения).</summary>
    public static List<(string Title, string Content)> BuildPreviewDocuments(VpnProject project)
    {
        var docs = new List<(string, string)>();
        var entry = project.Entry;
        var exit = project.Exit;

        if (entry is null || exit is null) return docs;

        if (HaproxyConfigBuilder.TcpServices(project, entry).Count > 0)
            docs.Add(("A: haproxy.cfg", HaproxyConfigBuilder.Build(project, entry)));

        var nat = UdpRelayBuilder.Build(project, entry);
        if (nat is not null)
            docs.Add(($"A: nftables UDP DNAT ({ComposeBuilder.UdpRulesPath})", nat));

        docs.Add(($"A: docker-compose.yml", ComposeBuilder.BuildEntryCompose(project, entry)));

        if (ComposeBuilder.DockerServices(project).Count > 0)
        {
            docs.Add(($"B: docker-compose.yml", ComposeBuilder.BuildExitCompose(project)));
            docs.Add(($"B: .env (секреты)", ComposeBuilder.BuildExitEnv(project)));
        }

        foreach (var service in project.Services.Where(s => s.Enabled))
        {
            var provider = ProtocolRegistry.TryGet(service.ProtocolKey);
            if (provider is null) continue;

            var context = ProtocolRegistry.CreateContext(project, service);
            docs.Add(($"Профиль клиента: {provider.Definition.ShortName} :{service.PublicPort}",
                provider.BuildClientProfile(context)));
        }

        return docs;
    }

    // ---------------- узел A ----------------

    private static string BuildEntryPreflightScript(VpsNode entry) => ShellText.Fill("""
        set -euo pipefail
        export DEBIAN_FRONTEND=noninteractive

        echo "== DoubleHop: подготовка узла A (%NAME% / %IP%) =="
        . /etc/os-release 2>/dev/null || true
        echo "ОС: ${PRETTY_NAME:-unknown}"

        if ! command -v docker >/dev/null 2>&1; then
          echo ">> установка docker"
          apt-get update -y
          apt-get install -y ca-certificates curl nftables
          curl -fsSL https://get.docker.com | sh
        else
          # nftables на хосте нужен для диагностики (правила применяет контейнер)
          command -v nft >/dev/null 2>&1 || apt-get install -y nftables >/dev/null 2>&1 || true
        fi
        systemctl enable --now docker >/dev/null 2>&1 || true

        sysctl -q -w net.ipv4.ip_forward=1
        echo 'net.ipv4.ip_forward = 1' > /etc/sysctl.d/99-doublehop.conf

        mkdir -p /opt/doublehop
        if [ -f /etc/haproxy/haproxy.cfg ]; then
          cp -a /etc/haproxy/haproxy.cfg "/etc/haproxy/haproxy.cfg.bak.$(date +%s)"
        fi

        # переходим на контейнерный HAProxy: нативная служба освобождает порты
        if systemctl is-active --quiet haproxy 2>/dev/null; then
          echo ">> останавливаем нативный haproxy"
          systemctl disable --now haproxy >/dev/null 2>&1 || true
        fi

        echo "OK: узел A готов"
        """,
        ("%NAME%", entry.Name),
        ("%IP%", entry.PublicAddress));

    private static string BuildEntryComposeScript(VpnProject project, VpsNode entry)
    {
        var tcp = HaproxyConfigBuilder.TcpServices(project, entry);
        var udp = UdpRelayBuilder.UdpServices(project, entry);
        var compose = ComposeBuilder.BuildEntryCompose(project, entry);

        var script = new System.Text.StringBuilder();
        script.AppendLine("set -euo pipefail");
        script.AppendLine();
        script.AppendLine($"echo \"== DoubleHop: docker compose на узле {entry.Name} ==\"");
        script.AppendLine($"mkdir -p {ComposeBuilder.HaproxyDirectory} {ComposeBuilder.NetopsDirectory} {ComposeBuilder.NftDirectory}");

        if (tcp.Count > 0)
            script.AppendLine(ComposeBuilder.WriteFile(ComposeBuilder.HaproxyConfigPath,
                HaproxyConfigBuilder.Build(project, entry)));

        script.AppendLine(ComposeBuilder.WriteFile(ComposeBuilder.NetopsDockerfilePath, ComposeBuilder.NetopsDockerfile));
        script.AppendLine(ComposeBuilder.WriteFile(ComposeBuilder.NetopsScriptPath, ComposeBuilder.NetopsEntryScript));
        script.AppendLine($"chmod +x {ComposeBuilder.NetopsScriptPath}");

        if (udp.Count > 0)
            script.AppendLine(ComposeBuilder.WriteFile(ComposeBuilder.UdpRulesPath,
                UdpRelayBuilder.Build(project, entry) ?? ""));

        script.AppendLine(ComposeBuilder.WriteFile(ComposeBuilder.ComposePath, compose));

        // убираем прежние артефакты: systemd-юнит и файл правил больше не нужны
        script.AppendLine("# чистим артефакты прежних развёртываний");
        script.AppendLine("systemctl disable --now doublehop-udp >/dev/null 2>&1 || true");
        script.AppendLine("rm -f /etc/systemd/system/doublehop-udp.service /etc/nftables.d/doublehop-udp.nft");
        script.AppendLine("systemctl daemon-reload >/dev/null 2>&1 || true");

        script.AppendLine($"cd {ComposeBuilder.Directory}");
        script.AppendLine("docker compose pull -q 2>/dev/null || true");
        script.AppendLine("docker compose up -d --build --remove-orphans");

        // Подготовка хоста удаляет интерфейсы (awg0 и dhtun), а compose не трогает уже
        // запущенный контейнер — без пересоздания интерфейсы остались бы удалёнными.
        var recreate = new List<string>();
        // у каждого туннеля свой сервис: tunnel-dhtun, tunnel-dhtun2…
        foreach (var tunnel in project.Tunnels.Where(t => t.Enabled))
            recreate.Add($"tunnel-{TunnelBuilder.InterfaceOf(tunnel)}");
        if (project.Services.Any(s => s.Enabled && s.ProtocolKey == ProtocolType.amneziawg)) recreate.Add("amneziawg");
        // конфиг haproxy подключается bind-mount'ом: compose не замечает его изменения
        if (tcp.Count > 0) recreate.Add("haproxy");

        if (recreate.Count > 0)
            script.AppendLine($"docker compose up -d --force-recreate --no-deps {string.Join(" ", recreate)}");

        if (udp.Count > 0)
        {
            // compose может не тронуть уже запущенный контейнер, а правила нужно применить
            // к текущему состоянию — пересоздаём только udp-dnat (haproxy не трогаем).
            script.AppendLine("docker compose up -d --force-recreate --no-deps udp-dnat");
        }

        script.AppendLine("sleep 3");
        script.AppendLine("docker compose ps");

        foreach (var (service, _) in tcp)
        {
            script.AppendLine(
                $"ss -lnt | grep -q \":{service.PublicPort} \" || {{ echo \"ОШИБКА: порт {service.PublicPort} не слушается\" >&2; docker compose logs --tail 40 haproxy >&2; exit 1; }}");
        }

        if (udp.Count > 0)
        {
            // Правила применяет контейнер: может понадобиться несколько секунд.
            // Проверяем с хоста — nftables ставится предполётным шагом.
            script.AppendLine("""
                for _ in $(seq 1 15); do
                  nft list table ip doublehop >/dev/null 2>&1 && break
                  sleep 1
                done
                nft list table ip doublehop >/dev/null 2>&1 || { echo 'ОШИБКА: правила UDP DNAT не применены' >&2; docker compose logs --tail 40 udp-dnat >&2; exit 1; }
                nft list table ip doublehop | head -n 8
                """);
        }

        script.AppendLine("echo 'OK: узел A развёрнут через docker compose'");

        return script.ToString();
    }

    // ---------------- узел B ----------------

    private static string BuildExitPreflightScript(VpsNode exit) => ShellText.Fill("""
        set -euo pipefail
        export DEBIAN_FRONTEND=noninteractive

        echo "== DoubleHop: подготовка узла B (%NAME% / %IP%) =="
        . /etc/os-release 2>/dev/null || true

        if ! command -v docker >/dev/null 2>&1; then
          echo ">> установка docker"
          apt-get update -y
          apt-get install -y ca-certificates curl
          curl -fsSL https://get.docker.com | sh
        fi
        systemctl enable --now docker >/dev/null 2>&1 || true

        mkdir -p /opt/doublehop
        docker compose version
        echo "OK: узел B готов"
        """,
        ("%NAME%", exit.Name),
        ("%IP%", exit.PublicAddress));

    private static string BuildExitComposeScript(VpnProject project, VpsNode exit)
    {
        var compose = ComposeBuilder.BuildExitCompose(project);
        var env = ComposeBuilder.BuildExitEnv(project);

        // На узле B живут только протоколы выхода: клиентский AmneziaWG поднимается на A,
        // и проверять его контейнер здесь нельзя.
        var services = ComposeBuilder.DockerServices(project)
            .Where(s => s.ProtocolKey != ProtocolType.amneziawg)
            .ToList();

        var containers = services.Select(ComposeBuilder.ContainerName).ToList();

        var cleanup = string.Join("\n", containers.Select(c =>
            $"docker rm -f {ShellText.Quote(c)} >/dev/null 2>&1 || true"));

        // Проверяем каждый сервис его же командой: TCP — слушающий порт, UDP/VPN — интерфейс.
        var checks = new System.Text.StringBuilder();
        foreach (var service in services)
        {
            var provider = ProtocolRegistry.Get(service.ProtocolKey);
            var context = ProtocolRegistry.CreateContext(project, service);
            var verify = provider.BuildVerificationCommand(context).Replace("\n", " ");
            var container = ComposeBuilder.ContainerName(service);

            checks.AppendLine(
                $"{verify} >/dev/null 2>&1 || {{ echo \"ОШИБКА: {service.ProtocolKey} не поднялся\" >&2; docker compose logs --tail 40 {container} >&2; exit 1; }}");
        }

        var script = new System.Text.StringBuilder();
        script.AppendLine("set -euo pipefail");
        script.AppendLine();
        script.AppendLine($"echo \"== DoubleHop: docker compose на узле {exit.Name} ==\"");
        script.AppendLine($"mkdir -p {ComposeBuilder.Directory}");
        script.AppendLine(ComposeBuilder.WriteFile(ComposeBuilder.EnvPath, env, "600"));
        script.AppendLine(ComposeBuilder.WriteFile(ComposeBuilder.ComposePath, compose));
        script.AppendLine("# убираем контейнеры, созданные прошлыми запусками через docker run");
        script.AppendLine(cleanup);
        script.AppendLine($"cd {ComposeBuilder.Directory}");
        script.AppendLine("docker compose pull -q 2>/dev/null || true");
        script.AppendLine("docker compose up -d --remove-orphans");

        // подготовка туннеля удаляет интерфейс — контейнер пересоздаём, чтобы он его поднял
        if (project.Tunnels.Any(t => t.Enabled))
            foreach (var tunnel in project.Tunnels.Where(t => t.Enabled))
                script.AppendLine($"docker compose up -d --force-recreate --no-deps tunnel-{TunnelBuilder.InterfaceOf(tunnel)}");

        script.AppendLine("sleep 4");
        script.AppendLine("docker compose ps");
        script.AppendLine(checks.ToString().TrimEnd());
        script.AppendLine("echo 'OK: контейнеры запущены из compose'");

        return script.ToString();
    }

    /// <summary>
    /// Фаервол на выходном узле: B не должен быть доступен из интернета напрямую,
    /// исключение — SSH и порты сервисов с IP-адреса узла A, плюс форвардинг для awg0.
    /// </summary>
    /// <summary>
    /// Фаервол узла A: открыть публичные порты протоколов и увести их трафик в туннель A ↔ B.
    /// </summary>
    private static string BuildEntryFirewallScript(VpnProject project, VpsNode entry)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("set -euo pipefail");
        sb.AppendLine("export DEBIAN_FRONTEND=noninteractive");
        sb.AppendLine();
        sb.AppendLine("if ! command -v ufw >/dev/null 2>&1; then");
        sb.AppendLine("  apt-get update -y >/dev/null");
        sb.AppendLine("  apt-get install -y ufw");
        sb.AppendLine("fi");
        sb.AppendLine();
        sb.AppendLine("# --- фаервол узла A: публичные порты протоколов (клиент подключается сюда) ---");

        foreach (var service in project.Services.Where(s => s.Enabled && s.EntryNodeId == entry.Id))
        {
            var proto = ProtocolRegistry.TryGet(service.ProtocolKey)?.Definition.Transport == ProtocolTransport.Udp
                ? "udp"
                : "tcp";

            sb.AppendLine($"ufw allow {service.PublicPort}/{proto} " +
                          $"comment 'doublehop {service.ProtocolKey}' >/dev/null 2>&1 || true");

            // дополнительные порты протокола (например :80 для ACME у web-proxy)
            var context = ProtocolRegistry.CreateContext(project, service);

            foreach (var forward in HaproxyConfigBuilder.ExtraForwards(context))
            {
                sb.AppendLine($"ufw allow {forward.PublicPort}/{proto} " +
                              $"comment 'doublehop {service.ProtocolKey} extra' >/dev/null 2>&1 || true");
            }
        }

        sb.AppendLine("ufw allow 22/tcp comment 'doublehop ssh' >/dev/null 2>&1 || true");
        sb.AppendLine("ufw default deny incoming >/dev/null");
        sb.AppendLine("ufw default allow outgoing >/dev/null");
        sb.AppendLine("ufw --force enable >/dev/null");
        sb.AppendLine("ufw status verbose");
        sb.AppendLine();
        sb.AppendLine("# --- маршрутизация трафика протоколов в туннель A <-> B ---");

        if (project.Tunnels.Any(t => t.Enabled))
            sb.AppendLine(TunnelBuilder.EntryHostRules(project, entry));

        sb.AppendLine();
        sb.AppendLine("echo 'OK: узел A готов, трафик протоколов уходит в туннель'");
        return sb.ToString();
    }
    /// <summary>
    /// Интерфейс, на котором сервис принимает трафик от узла A: это интерфейс туннеля,
    /// через который идёт протокол (не интерфейс клиентского VPN).
    /// </summary>
    private static string TunnelInterfaceFor(VpnProject project, PublishedService service) =>
        TunnelBuilder.TunnelsOf(project, service).FirstOrDefault() is { } tunnel
            ? TunnelBuilder.InterfaceOf(tunnel)
            : TunnelBuilder.DefaultInterface;
    private static string BuildExitFirewallScript(VpnProject project, VpsNode exit)
    {
        var entryIp = project.Entry?.PublicAddress ?? "";
        var hasEntry = !string.IsNullOrWhiteSpace(entryIp);
        var egress = exit.PublicInterface;

        // NAT для туннеля: подсети сервера И клиента (они могут различаться).
        // Шаг фаервола выполняется последним, поэтому он же чинит уже развёрнутые узлы,
        // где правило было только для серверной подсети — иначе «подключается, но не в сети».
        var natRules = new System.Text.StringBuilder();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var service in project.Services.Where(s => s.Enabled && s.ProtocolKey == ProtocolType.amneziawg))
        {
            var context = ProtocolRegistry.CreateContext(project, service);
            var subnets = AmneziaWgProvider.TunnelSubnets(context);
            var iface = AmneziaWgProvider.InterfaceName(context);

            // маршрут к подсети клиента (может отличаться от серверной — иначе ответы теряются)
            foreach (var net in subnets.Skip(1))
            {
                if (!seen.Add($"route:{iface}:{net}")) continue;
                natRules.AppendLine($"  ip route replace {net} dev {iface} 2>/dev/null || true");
            }

            foreach (var net in subnets)
            {
                // два протокола с одной подсетью не должны плодить одинаковые правила
                if (!seen.Add($"nat:{net}")) continue;

                natRules.AppendLine(
                    $"  iptables -t nat -C POSTROUTING -s {net} -o {egress} -j MASQUERADE 2>/dev/null || \\");
                natRules.AppendLine(
                    $"    iptables -t nat -A POSTROUTING -s {net} -o {egress} -j MASQUERADE");
            }
        }

        var interfaces = project.Services
            .Where(s => s.Enabled && s.ProtocolKey == ProtocolType.amneziawg)
            .Select(s => AmneziaWgProvider.InterfaceName(ProtocolRegistry.CreateContext(project, s)))
            .ToList();

        foreach (var tunnel in project.Tunnels.Where(t => t.Enabled))
            interfaces.Insert(0, TunnelBuilder.InterfaceOf(tunnel));

        var awgInterfaces = string.Join(" ", interfaces.Distinct(StringComparer.Ordinal));

        var hasAwg = awgInterfaces.Length > 0;

        // в bash нужно true/false, а bool.ToString() даёт True/False —
        // из-за этого блок с NAT молча не выполнялся
        var hasAwgShell = hasAwg ? "true" : "false";

        var rules = new System.Text.StringBuilder();
        rules.AppendLine("ufw allow 22/tcp comment 'doublehop ssh' >/dev/null 2>&1 || true");

        // Порт туннеля открыт только для узла A
        if (project.Tunnels.Any(t => t.Enabled) && hasEntry)
        {
            rules.AppendLine(
                $"ufw allow from {entryIp} to any port {project.Tunnel.ListenPort} proto udp " +
                "comment 'doublehop tunnel' >/dev/null 2>&1 || true");
        }

        // Сервисы на B принимаются только из туннеля — наружу они не смотрят
        foreach (var service in project.Services
                     .Where(s => s.Enabled && s.ProtocolKey != ProtocolType.amneziawg && s.ExitNodeId == exit.Id))
        {
            var provider = ProtocolRegistry.TryGet(service.ProtocolKey);
            var proto = provider?.Definition.Transport == ProtocolTransport.Udp ? "udp" : "tcp";

            rules.AppendLine(
                $"ufw allow in on {TunnelInterfaceFor(project, service)} to any port {service.TargetPort} proto {proto} " +
                $"comment 'doublehop {service.ProtocolKey} via tunnel' >/dev/null 2>&1 || true");

            // дополнительные порты внутри туннеля (например :80 для ACME у web-proxy)
            var context = ProtocolRegistry.CreateContext(project, service);

            foreach (var forward in HaproxyConfigBuilder.ExtraForwards(context))
            {
                rules.AppendLine(
                    $"ufw allow in on {TunnelInterfaceFor(project, service)} to any port {forward.TargetPort} proto {proto} " +
                    $"comment 'doublehop {service.ProtocolKey} extra via tunnel' >/dev/null 2>&1 || true");
            }
        }

        return $"""
            set -euo pipefail
            export DEBIAN_FRONTEND=noninteractive

            echo "== DoubleHop: фаервол на узле {exit.Name} =="

            if ! command -v ufw >/dev/null 2>&1; then
              apt-get update -y
              apt-get install -y ufw
            fi

            {rules.ToString().TrimEnd()}

            ufw default deny incoming >/dev/null
            ufw default allow outgoing >/dev/null
            ufw --force enable
            ufw status verbose

            # VPN-интерфейсы должны форвардиться в интернет: ufw по умолчанию
            # запрещает routed (DEFAULT_FORWARD_POLICY=DROP), и туннель «подключается», но не работает.
            for IFACE in {awgInterfaces}; do
              [ -d "/sys/class/net/$IFACE" ] || continue
              ufw route allow in on "$IFACE" out on eth0 comment 'doublehop tunnel forward' >/dev/null 2>&1 || true
              ufw route allow in on eth0 out on "$IFACE" comment 'doublehop tunnel return' >/dev/null 2>&1 || true
            done

            if {hasAwgShell}; then
              {TunnelBuilder.ExitHostRules(project, exit)}
              {natRules.ToString().TrimEnd()}

              # Крупные TCP-сегменты из интернета не влезают в MTU туннеля —
              # без clamp MSS страницы не открываются, хотя пинг и handshake проходят.
              iptables -t mangle -C FORWARD -p tcp --tcp-flags SYN,RST SYN -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || \
                iptables -t mangle -A FORWARD -p tcp --tcp-flags SYN,RST SYN -j TCPMSS --clamp-mss-to-pmtu
            fi

            # Убираем прежний костыль: правило в DOCKER-USER с `-i eth0 -p tcp -j DROP`
            # блокировало ВЕСЬ входящий TCP, включая трафик из интернета в туннель.
            if command -v iptables >/dev/null 2>&1 && iptables -nL DOCKER-USER >/dev/null 2>&1; then
              while iptables -D DOCKER-USER -i eth0 -p tcp -j DROP 2>/dev/null; do :; done
              while iptables -D DOCKER-USER -s {entryIp}/32 -j RETURN 2>/dev/null; do :; done
            fi

            echo 'OK: узел B закрыт, доступ только с узла A'
            """;
    }
}
