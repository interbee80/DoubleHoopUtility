using System.Diagnostics;
using System.IO;
using DoubleHop.Core.Health;
using DoubleHop.Core.Models;
using DoubleHop.Core.Orchestration;
using DoubleHop.Core.Profiles;
using DoubleHop.Core.Protocols;
using DoubleHop.Core.Qr;
using DoubleHop.Core.Ssh;
using DoubleHop.Core.Security;
using DoubleHop.Core.Storage;

namespace DoubleHop.Cli;

/// <summary>
/// Headless-обёртка над ядром DoubleHop: инициализация проекта, проверка узлов,
/// план и выполнение развёртывания по SSH.
/// </summary>
internal static class Program
{
    private static readonly Dictionary<string, string> Options = new(StringComparer.OrdinalIgnoreCase);

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 1;
        }

        var command = args[0].ToLowerInvariant();
        for (var i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            var key = args[i][2..];
            var value = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
            Options[key] = value;
        }

        try
        {
            return command switch
            {
                "init" => Init(),
                "probe" => await ProbeAsync(),
                "plan" => Plan(),
                "deploy" => await DeployAsync(),
                "verify" => await VerifyAsync(),
                "keyinstall" => await KeyInstallAsync(),
                "hostkey" => await HostKeyAsync(),
                "ping" => await PingAsync(),
                "qr" => Qr(),
                _ => Unknown(command)
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ОШИБКА: {ex.Message}");
            return 1;
        }
    }

    private static int Unknown(string command)
    {
        Console.WriteLine($"Неизвестная команда: {command}");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage() => Console.WriteLine("""
        doublehop-cli — headless управление схемой DOUBLE_HOP

          init      --a-ip <ip> --a-pass <pw> --b-ip <ip> --b-pass <pw>
                    [--a-user root] [--b-user root] [--a-port 22] [--b-port 22]
                    [--project <файл>] [--no-socks5] [--no-awg]
          ping      [--project <файл>]            проверить SSH-связь с узлами
          probe     [--project <файл>]            сведения о системах узлов
          plan      [--project <файл>] [--out <каталог>]  план и артефакты
          deploy    [--project <файл>] [--only A|B] [--continue-on-error]
          verify    [--project <файл>]            проверka публичных портов и сервисов
          keyinstall [--project <файл>] [--node A|B]  установить SSH-ключ и переключиться на него
          hostkey   [--project <файл>] [--node A|B] [--reset]  сбросить/обновить host key узла
          qr        [--project <файл>] [--service mtproto|socks5|amneziawg] [--out <каталог>] [--scale 10]
                    ссылки, конфиги и QR-коды (PNG) для клиентов

        По умолчанию проект: %APPDATA%\DoubleHop\project.json
        """);

    private static string ProjectPath =>
        Options.TryGetValue("project", out var path) ? path : AppPaths.StateFile;

    private static ProjectStore Store => new(ProjectPath);

    private static VpnProject LoadProject()
    {
        var store = Store;
        if (!File.Exists(store.FilePath) && !Options.ContainsKey("project"))
            throw new InvalidOperationException(
                $"Проект не найден: {store.FilePath}. Сначала выполните init.");

        return store.Load();
    }

    /// <summary>
    /// Сохраняет проект, если файл доступен на запись.
    /// Чужой файл (например, каталог %APPDATA% другого пользователя) не должен ломать операцию.
    /// </summary>
    private static void TrySave(VpnProject project)
    {
        try
        {
            Store.Save(project);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[!] проект не сохранён: {ex.Message}");
        }
    }

    private static string Required(string name) =>
        Options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Не задан параметр --{name}");

    private static string Optional(string name, string fallback) =>
        Options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : fallback;

    // ---------------- init ----------------

    private static int Init()
    {
        var project = VpnProject.CreateDefault();
        project.Name = "DOUBLE_HOP";

        var entry = project.Entry!;
        entry.Name = "A";
        entry.PublicAddress = Required("a-ip");
        entry.Ssh.User = Optional("a-user", "root");
        entry.Ssh.Port = int.Parse(Optional("a-port", "22"));
        entry.Ssh.Password = ProtectedString.FromPlain(Required("a-pass"));

        var exit = project.Exit!;
        exit.Name = "B";
        exit.PublicAddress = Required("b-ip");
        exit.Ssh.User = Optional("b-user", "root");
        exit.Ssh.Port = int.Parse(Optional("b-port", "22"));
        exit.Ssh.Password = ProtectedString.FromPlain(Required("b-pass"));

        project.Services.Clear();

        var mtproto = ProtocolRegistry.CreateService(ProtocolType.mtproto, entry.Id, exit.Id);
        mtproto.PublicPort = 443;
        mtproto.TargetPort = 443;
        project.Services.Add(mtproto);

        if (!Options.ContainsKey("no-socks5"))
        {
            var socks = ProtocolRegistry.CreateService(ProtocolType.socks5, entry.Id, exit.Id);
            socks.PublicPort = 1080;
            socks.TargetPort = 1080;
            project.Services.Add(socks);
        }

        if (!Options.ContainsKey("no-awg"))
        {
            var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, entry.Id, exit.Id);
            awg.PublicPort = 51820;
            awg.TargetPort = 51820;
            project.Services.Add(awg);
        }

        var store = Store;
        store.Save(project);

        Console.WriteLine($"Проект создан: {store.FilePath}");
        Console.WriteLine($"  A: {entry.PublicAddress} ({entry.Ssh.User}@{entry.Ssh.Port})");
        Console.WriteLine($"  B: {exit.PublicAddress} ({exit.Ssh.User}@{exit.Ssh.Port})");
        foreach (var service in project.Services)
        {
            var definition = ProtocolRegistry.DefinitionOf(service.ProtocolKey);
            Console.WriteLine($"  сервис: {definition.ShortName} ({definition.Transport}) A:{service.PublicPort} -> B:{service.TargetPort}");
        }

        return 0;
    }

    // ---------------- ping / probe ----------------

    private static async Task<int> PingAsync()
    {
        var project = LoadProject();
        var failed = 0;

        foreach (var node in project.Nodes)
        {
            var result = await SshSession.TestAsync(node);
            Console.WriteLine($"[{node.Name}] {node.Ssh.User}@{node.SshHost}:{node.Ssh.Port} -> " +
                              (result.Success ? "OK" : "ОШИБКА"));
            Console.WriteLine($"    {SshTransportFactory.Describe(node)}");
            Console.WriteLine(Indent(result.Combined));

            if (result.Success && !string.IsNullOrWhiteSpace(node.Ssh.HostKeyFingerprint))
                Console.WriteLine($"    host key: {node.Ssh.HostKeyFingerprint}");
            else if (!result.Success) failed++;
        }

        TrySave(project); // сохраняем запинненные отпечатки
        return failed == 0 ? 0 : 1;
    }

    private static async Task<int> ProbeAsync()
    {
        var project = LoadProject();

        const string script = """
            echo "host: $(hostname)"
            . /etc/os-release 2>/dev/null && echo "os: $PRETTY_NAME"
            echo "kernel: $(uname -sr)"
            echo "cpu: $(nproc) · ram: $(free -m | awk '/Mem:/{print $2}') MB"
            echo "disk: $(df -h / | tail -1 | awk '{print $4" free of "$2}')"
            for t in docker haproxy nft ufw curl awg modinfo; do
              if command -v "$t" >/dev/null 2>&1; then echo "tool $t: yes"; else echo "tool $t: no"; fi
            done
            echo "listen:"
            ss -lntH | awk '{print "  "$4}' | sort -u | head -12
            """;

        foreach (var node in project.Nodes)
        {
            Console.WriteLine($"===== {node.Name} ({node.PublicAddress}) =====");
            var result = await SshSession.RunScriptAsync(node, script, TimeSpan.FromSeconds(90));

            if (!result.Success)
            {
                Console.WriteLine("ОШИБКА: " + result.Combined);
                Console.WriteLine();
                continue;
            }

            Console.WriteLine(result.StdOut.TrimEnd());
            Console.WriteLine();
        }

        TrySave(project);
        return 0;
    }

    // ---------------- plan ----------------

    private static int Plan()
    {
        var project = LoadProject();
        var plan = DeploymentPlanner.Build(project);

        Console.WriteLine($"План: {plan.Title} (шагов: {plan.Steps.Count})");
        foreach (var warning in plan.Warnings) Console.WriteLine($"  [!] {warning}");

        var index = 1;
        foreach (var step in plan.Steps)
            Console.WriteLine($"  {index++}. [{step.NodeName}] {step.Title}{(step.Notes is null ? "" : $" · {step.Notes}")}");

        if (Options.TryGetValue("out", out var outDir))
        {
            Directory.CreateDirectory(outDir);
            foreach (var (title, content) in DeploymentPlanner.BuildPreviewDocuments(project))
            {
                var name = string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                var file = Path.Combine(outDir, name + ".txt");
                File.WriteAllText(file, content);
                Console.WriteLine($"  артефакт: {file}");
            }

            var stepIndex = 1;
            foreach (var step in plan.Steps)
            {
                var file = Path.Combine(outDir, $"step-{stepIndex++:00}-{step.NodeName}.sh");
                File.WriteAllText(file, step.Script.Replace("\r\n", "\n"));
                Console.WriteLine($"  скрипт:   {file}");
            }
        }

        return 0;
    }

    // ---------------- deploy ----------------

    private static async Task<int> DeployAsync()
    {
        var project = LoadProject();
        var only = Optional("only", "all").ToUpperInvariant();

        var plan = DeploymentPlanner.Build(project);

        var steps = only switch
        {
            "ALL" => plan.Steps,
            "A" => plan.Steps.Where(s => project.FindNode(s.NodeId)?.Role == NodeRole.Entry).ToList(),
            "B" => plan.Steps.Where(s => project.FindNode(s.NodeId)?.Role == NodeRole.Exit).ToList(),
            _ => throw new InvalidOperationException("--only принимает A, B или all")
        };

        var filtered = new DeploymentPlan
        {
            Title = $"{plan.Title} ({only})",
            Steps = steps,
            Warnings = plan.Warnings
        };

        Console.WriteLine($"Развёртывание: {filtered.Title}, шагов: {filtered.Steps.Count}");
        foreach (var warning in filtered.Warnings) Console.WriteLine($"  [!] {warning}");
        Console.WriteLine();

        var runner = new DeploymentRunner();
        runner.Log += entry =>
        {
            Console.WriteLine($"[{entry.At:HH:mm:ss}] {entry.Level.ToString().ToUpperInvariant(),-7} {entry.Title}");
            if (!string.IsNullOrWhiteSpace(entry.Text))
                Console.WriteLine(Indent(entry.Text));
        };

        var report = await runner.RunAsync(project, filtered,
            stopOnError: !Options.ContainsKey("continue-on-error"));

        TrySave(project);

        Console.WriteLine();
        Console.WriteLine(report.Success ? "РЕЗУЛЬТАТ: успех" : "РЕЗУЛЬТАТ: есть ошибки");
        Console.WriteLine($"длительность: {(report.FinishedAt - report.StartedAt).TotalSeconds:0.0} c");
        return report.Success ? 0 : 1;
    }

    // ---------------- verify ----------------

    private static async Task<int> VerifyAsync()
    {
        var project = LoadProject();

        var monitor = new HealthMonitor(() => project);
        var snapshot = await monitor.CheckAsync();

        Console.WriteLine("Узлы:");
        foreach (var nodeHealth in snapshot.Nodes)
        {
            var node = project.FindNode(nodeHealth.NodeId);
            Console.WriteLine($"  {node?.Name ?? "?"}: {nodeHealth.State} · {nodeHealth.Detail}");
        }

        Console.WriteLine("Сервисы:");
        foreach (var serviceHealth in snapshot.Services)
        {
            var service = project.FindService(serviceHealth.ServiceId);
            if (service is null) continue;
            var definition = ProtocolRegistry.DefinitionOf(service.ProtocolKey);
            Console.WriteLine($"  {definition.ShortName} A:{service.PublicPort}: {serviceHealth.State} · {serviceHealth.Detail}");
        }

        Console.WriteLine();
        Console.WriteLine("Проверка сервисов по SSH на узле B:");
        foreach (var service in project.Services.Where(s => s.Enabled))
        {
            var exit = project.FindNode(service.ExitNodeId) ?? project.Exit;
            if (exit is null) continue;

            var provider = ProtocolRegistry.TryGet(service.ProtocolKey);
            if (provider is null) continue;

            var context = ProtocolRegistry.CreateContext(project, service);
            var result = await SshSession.RunCommandAsync(exit, provider.BuildVerificationCommand(context),
                TimeSpan.FromSeconds(30));

            Console.WriteLine($"  {provider.Definition.ShortName}: {(result.Success ? "ok" : "ошибка")}");
            Console.WriteLine(Indent(result.Combined));
        }

        return 0;
    }

    // ---------------- keyinstall ----------------

    private static async Task<int> KeyInstallAsync()
    {
        var project = LoadProject();
        var nodeName = Optional("node", "all");

        var (keyPath, publicKey, error) = await SshSession.EnsureLocalKeyPairAsync();
        if (publicKey is null)
        {
            Console.WriteLine("ОШИБКА: " + (error ?? "не удалось создать ключ"));
            return 1;
        }

        Console.WriteLine($"локальный ключ: {keyPath}");

        var targets = nodeName.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? project.Nodes
            : project.Nodes.Where(n => MatchesNode(n, nodeName)).ToList();

        var failed = 0;
        foreach (var node in targets)
        {
            var result = await SshSession.InstallPublicKeyAsync(node, publicKey);
            Console.WriteLine($"[{node.Name}] установка ключа: {(result.Success ? "ok" : "ошибка")}");
            if (!result.Success)
            {
                Console.WriteLine(Indent(result.Combined));
                failed++;
                continue;
            }

            node.Ssh.AuthMethod = SshAuthMethod.PrivateKey;
            node.Ssh.PrivateKeyPath = keyPath!;

            var test = await SshSession.TestAsync(node);
            Console.WriteLine($"[{node.Name}] вход по ключу: {(test.Success ? "ok" : "проверьте вручную")}");
            if (!test.Success) Console.WriteLine(Indent(test.Combined));
        }

        TrySave(project);
        Console.WriteLine(failed == 0 ? "Готово." : $"Ошибок: {failed}");
        return failed == 0 ? 0 : 1;
    }

    // ---------------- qr ----------------

    private static int Qr()
    {
        var project = LoadProject();
        var filter = Optional("service", "all");
        var scale = int.Parse(Optional("scale", "10"));

        var services = filter.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? project.Services.Where(s => s.Enabled)
            : project.Services.Where(s => s.Enabled &&
                                          s.ProtocolKey.ToString().Equals(filter, StringComparison.OrdinalIgnoreCase));

        var outDir = Options.TryGetValue("out", out var dir)
            ? dir
            : Path.Combine(Path.GetDirectoryName(Store.FilePath) ?? ".", "qr");

        Directory.CreateDirectory(outDir);

        var count = 0;
        foreach (var service in services)
        {
            var artifacts = ShareLinks.Build(project, service);
            Console.WriteLine($"== {service.ProtocolKey} (A:{service.PublicPort}) ==");

            // AmneziaWG: у каждого пира (устройства) свой профиль и свой QR
            foreach (var peers in ShareLinks.BuildPeers(project, service))
            {
                Console.WriteLine($"  -- устройство «{peers.Peer.Name}» ({peers.Peer.Address}) --");

                foreach (var artifact in peers.Artifacts)
                    count += WriteArtifact(artifact, outDir, scale, "    ");
            }

            foreach (var artifact in artifacts)
                count += WriteArtifact(artifact, outDir, scale, "  ");

            Console.WriteLine();
        }

        Console.WriteLine($"Каталог: {outDir} · QR-файлов: {count}");
        return 0;
    }

    /// <summary>Пишет артефакт (текст + при необходимости PNG) и печатает строки отчёта.</summary>
    private static int WriteArtifact(ShareArtifact artifact, string outDir, int scale, string indent)
    {
        var baseName = Sanitize(artifact.Title);
        var textFile = Path.Combine(outDir, baseName + (artifact.Kind == ShareArtifactKind.Config ? ".conf" : ".txt"));
        File.WriteAllText(textFile, artifact.Content);
        Console.WriteLine($"{indent}{artifact.Title}");
        Console.WriteLine($"{indent}  текст: {textFile}");

        if (!artifact.HasQr)
        {
            Console.WriteLine($"{indent}  QR: не требуется");
            return 0;
        }

        var matrix = QrPresets.Encode(artifact.QrPayload!);
        var png = PngImage.RenderQr(matrix, Math.Max(scale, QrPresets.ScaleFor(matrix.Size)), margin: 3);
        var pngFile = Path.Combine(outDir, baseName + ".png");
        File.WriteAllBytes(pngFile, png);

        Console.WriteLine($"{indent}  QR:    {pngFile} (v{matrix.Version}, {matrix.Size}x{matrix.Size})");
        return 1;
    }

    private static string Sanitize(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    // ---------------- hostkey ----------------

    /// <summary>`hostkey --reset` — сбросить пиннинг, иначе — получить/обновить отпечаток.</summary>
    private static async Task<int> HostKeyAsync()
    {
        var project = LoadProject();
        var nodeFilter = Optional("node", "all");

        var nodes = nodeFilter.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? project.Nodes
            : project.Nodes.Where(n => MatchesNode(n, nodeFilter)).ToList();

        var reset = Options.ContainsKey("reset");

        foreach (var node in nodes)
        {
            Console.WriteLine($"[{node.Name}] {(reset ? "сброс" : "обновление")} host key");

            if (reset)
            {
                var before = node.Ssh.HostKeyFingerprint;
                var knownHostsCleared = await HostKeyService.ResetAsync(node);
                Console.WriteLine($"  было:        {(string.IsNullOrWhiteSpace(before) ? "(пусто)" : before)}");
                Console.WriteLine($"  known_hosts: {(knownHostsCleared ? "запись удалена" : "записи не было")}");
            }

            var fingerprint = await HostKeyService.EnsureAsync(node);
            Console.WriteLine(fingerprint is null
                ? "  ОШИБКА: отпечаток получить не удалось"
                : $"  стало:       {fingerprint}");
        }

        TrySave(project);
        return 0;
    }
    /// <summary>
    /// Узел можно указать как «A», «A (Ru)» или «a» — сравниваем и по имени,
    /// и по первому слову: узлы часто называются с пояснением в скобках.
    /// </summary>
    private static bool MatchesNode(VpsNode node, string filter)
    {
        if (node.Name.Equals(filter, StringComparison.OrdinalIgnoreCase)) return true;
        if (node.Name.StartsWith(filter + " ", StringComparison.OrdinalIgnoreCase)) return true;
        if (node.Name.StartsWith(filter + "(", StringComparison.OrdinalIgnoreCase)) return true;

        return node.Name.Length > 0 &&
               node.Name[..1].Equals(filter, StringComparison.OrdinalIgnoreCase);
    }
    private static string Indent(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return string.Join("\n", text.Replace("\r\n", "\n").TrimEnd().Split('\n')
            .Select(line => "    " + line));
    }
}
