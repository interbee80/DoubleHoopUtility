using DoubleHop.Core.Config;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;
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

        var usedPorts = project.ServicesOfEntry(entry.Id).Where(s => s.Enabled)
            .GroupBy(s => s.PublicPort).Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (usedPorts.Count > 0)
            plan.Warnings.Add($"Публичные порты заняты более одного раза: {string.Join(", ", usedPorts)}");

        // Защита от «осиротевших» сервисов: узел A пропускает только свои сервисы,
        // и такой сервис молча выпадет из конфига HAProxy.
        foreach (var service in project.Services.Where(s => s.Enabled && s.EntryNodeId != entry.Id))
        {
            var provider = ProtocolRegistry.TryGet(service.ProtocolKey);
            plan.Warnings.Add(
                $"Сервис {provider?.Definition.ShortName ?? service.ProtocolKey} привязан к узлу " +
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

            if (tcp.Count > 0 || udp.Count > 0)
            {
                var parts = new List<string>();
                if (tcp.Count > 0) parts.Add($"HAProxy ({tcp.Count} TCP)");
                if (udp.Count > 0) parts.Add($"nftables-хоп ({udp.Count} UDP)");

                plan.Steps.Add(new DeploymentStep(
                    $"Узел A: docker compose — {string.Join(", ", parts)}",
                    entry.Name,
                    entry.Id,
                    BuildEntryComposeScript(project, entry),
                    Notes: $"{ComposeBuilder.ComposePath}, {ComposeBuilder.NftDirectory}, {ComposeBuilder.HaproxyDirectory}"));
            }
        }

        if (includeExit)
        {
            plan.Steps.Add(new DeploymentStep(
                $"Узел B: подготовка ({exit.Name})",
                exit.Name,
                exit.Id,
                BuildExitPreflightScript(exit),
                Notes: "Docker, каталог /opt/doublehop"));

            // AmneziaWG: модуль ядра и конфиги готовятся на хосте, контейнер поднимает compose
            foreach (var service in dockerServices)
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
                    Notes: $"модуль ядра и конфиги в {ComposeBuilder.AmneziaWgDirectory}"));
            }

            if (dockerServices.Count > 0)
            {
                plan.Steps.Add(new DeploymentStep(
                    $"Узел B: docker compose ({string.Join(", ", dockerServices.Select(s => s.ProtocolKey))})",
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
                "Узел B: фаервол (только узел A)",
                exit.Name,
                exit.Id,
                BuildExitFirewallScript(project, exit),
                Notes: "ufw: SSH + порты сервисов только с IP узла A, форвардинг для awg0"));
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
        var services = ComposeBuilder.DockerServices(project);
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
    private static string BuildExitFirewallScript(VpnProject project, VpsNode exit)
    {
        var entryIp = project.Entry?.PublicAddress ?? "";
        var hasEntry = !string.IsNullOrWhiteSpace(entryIp);

        var rules = new System.Text.StringBuilder();
        rules.AppendLine("ufw allow 22/tcp comment 'doublehop ssh' >/dev/null 2>&1 || true");

        foreach (var service in project.Services.Where(s => s.Enabled))
        {
            var provider = ProtocolRegistry.TryGet(service.ProtocolKey);
            var proto = provider?.Definition.Transport == ProtocolTransport.Udp ? "udp" : "tcp";

            if (hasEntry)
            {
                rules.AppendLine(
                    $"ufw allow from {entryIp} to any port {service.TargetPort} proto {proto} " +
                    $"comment 'doublehop {service.ProtocolKey}' >/dev/null 2>&1 || true");
            }
            else
            {
                rules.AppendLine(
                    $"ufw allow {service.TargetPort}/{proto} comment 'doublehop {service.ProtocolKey}' " +
                    ">/dev/null 2>&1 || true");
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

            # VPN-интерфейс должен форвардиться в интернет: ufw по умолчанию
            # запрещает routed (DEFAULT_FORWARD_POLICY=DROP), и туннель «подключается», но не работает.
            if [ -d /sys/class/net/awg0 ]; then
              ufw route allow in on awg0 out on eth0 comment 'doublehop awg forward' >/dev/null 2>&1 || true
              ufw route allow in on eth0 out on awg0 comment 'doublehop awg return' >/dev/null 2>&1 || true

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
