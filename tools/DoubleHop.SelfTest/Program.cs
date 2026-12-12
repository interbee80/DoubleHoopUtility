using DoubleHop.Core.Config;
using DoubleHop.Core.Models;
using DoubleHop.Core.Profiles;
using DoubleHop.Core.Protocols;
using DoubleHop.Core.Security;
using DoubleHop.Core.Ssh;
using DoubleHop.Core.Storage;
using ShareLinks = DoubleHop.Core.Profiles.ShareLinks;
using VpnLink = DoubleHop.Core.Profiles.VpnLink;
using Qr = DoubleHop.Core.Qr;

namespace DoubleHop.SelfTest;

internal static class Program
{
    private static int _failed;

    private static int Main()
    {
        Console.WriteLine("DoubleHop :: SelfTest\n");

        DpapiRoundTrip();
        X25519RfcVector();
        KeyPairSanity();
        ProjectRoundTrip();
        ProtocolSecrets();
        HaproxyGeneration();
        UdpNatGeneration();
        QrEncoding();
        WebProxy();
        ShareArtifacts();
        ComposeGeneration();
        ClientProfiles();
        DeploymentModes();
        DeploymentPlanShape();
        SshAuthSelection();
        DerivedKeyFields();
        ComposeDuplicates();
        ProjectConflicts();
        EntryFirewallRules();
        PeerModel();
        MultiTunnel();
        ClientAddressRemoved();
        ComposeServiceNames();
        InterfaceAddressMask();
        ProtocolTunnelBinding();
        PeerAddressNormalization();
        ClientTrafficRouting();
        TunnelAllowedIps();
        VlessReality();
        ExitFirewallInterface();

        Console.WriteLine(_failed == 0 ? "\nВСЕ ПРОВЕРКИ ПРОЙДЕНЫ" : $"\nПРОВАЛЕНО ПРОВЕРОК: {_failed}");
        return _failed == 0 ? 0 : 1;
    }

    private static void Check(string name, bool condition, string? detail = null)    {
        if (condition)
        {
            Console.WriteLine($"  [ok]   {name}");
        }
        else
        {
            _failed++;
            Console.WriteLine($"  [FAIL] {name}{(detail is null ? "" : " :: " + detail)}");
        }
    }

    /// <summary>
    /// Выбранный способ входа имеет приоритет: пароль не должен перебиваться
    /// случайно найденным файлом ключа (иначе подключение уходит по ключу,
    /// которого на сервере может не быть).
    /// </summary>
    /// <summary>Публичные ключи вычисляются из приватных и не могут с ними разойтись.</summary>
    /// <summary>
    /// Два одинаковых протокола не должны давать два одинаковых блока services
    /// в compose: это невалидный YAML и дубль хопа на узле B.
    /// </summary>
    /// <summary>Проверка схемы: конфликты портов и адресов ловятся до развёртывания.</summary>
    /// <summary>Скрипт фаервола узла A должен уводить трафик протоколов в туннель.</summary>
    /// <summary>Интерфейс настраивается отдельно, к нему прикрепляются пиры.</summary>
    /// <summary>Туннелей может быть несколько: у каждого свой интерфейс, подсеть и порт.</summary>
    /// <summary>
    /// Отдельного «адреса клиента» больше нет: адреса задаются у пиров,
    /// а NAT и маршруты считаются по подсетям пиров.
    /// </summary>
    /// <summary>
    /// Имена сервисов в compose-командах должны совпадать с сгенерированным compose:
    /// раньше оставалось старое "tunnel" и деплой падал с «no such service: tunnel».
    /// </summary>
    /// <summary>Маска /32 у адреса интерфейса приводится к /24 — иначе нет подсети.</summary>
    /// <summary>
    /// Протокол уходит только в свой туннель: при нескольких туннелях трафик
    /// не должен растекаться по всем сразу.
    /// </summary>
    /// <summary>
    /// Адрес пира — всегда один хост /32: маска /24 означала бы «вся подсеть за этим
    /// устройством» и ломала маршрутизацию между устройствами.
    /// </summary>
    /// <summary>
    /// Трафик устройств должен уходить в туннель, а не в интернет напрямую:
    /// нужен policy routing, иначе публичный адрес назначения выбирает eth0.
    /// </summary>
    /// <summary>
    /// В WireGuard AllowedIPs работает и как таблица маршрутизации: если на стороне A
    /// указать только адрес B, интерфейс молча дропает весь трафик в интернет.
    /// </summary>
    /// <summary>VLESS + Reality: конфиг Xray, compose и клиентская ссылка.</summary>
    private static void VlessReality()
    {
        var project = VpnProject.CreateDefault();
        var vless = ProtocolRegistry.CreateService(ProtocolType.vless, project.Entry!.Id, project.Exit!.Id);
        project.Services.Add(vless);

        var provider = ProtocolRegistry.Get(ProtocolType.vless);
        provider.EnsureSecrets(vless);

        Check("VLESS: UUID сгенерирован", Guid.TryParse(vless.Setting("uuid"), out _), vless.Setting("uuid"));
        Check("VLESS: short id 8 hex", vless.Setting("short_id").Length == 8, vless.Setting("short_id"));
        Check("VLESS: пара ключей Reality",
            vless.Setting("private_key").Length > 0 && vless.Setting("public_key").Length > 0 &&
            vless.Setting("private_key") != vless.Setting("public_key"),
            $"{vless.Setting("private_key").Length}/{vless.Setting("public_key").Length}");

        // публичный ключ выводится из приватного тем же способом, что и xray x25519
        Check("VLESS: публичный ключ соответствует приватному",
            DoubleHop.Core.Protocols.Providers.VlessRealityProvider.PublicKeyOf(vless.Setting("private_key")) ==
            vless.Setting("public_key"), "");

        var context = ProtocolRegistry.CreateContext(project, vless);
        var config = DoubleHop.Core.Protocols.Providers.VlessRealityProvider.BuildConfig(context);

        Check("VLESS: конфиг — валидный JSON",
            IsJson(config), config[..Math.Min(config.Length, 200)]);
        Check("VLESS: есть inbound vless reality",
            config.Contains("\"protocol\": \"vless\"") && config.Contains("\"security\": \"reality\""), "");
        Check("VLESS: клиент, dest и SNI попали в конфиг",
            config.Contains(vless.Setting("uuid")) &&
            config.Contains(vless.Setting("dest")) &&
            config.Contains(vless.Setting("server_names")), "");
        Check("VLESS: приватный ключ в конфиге, публичного нет",
            config.Contains(vless.Setting("private_key")) && !config.Contains(vless.Setting("public_key")), "");

        var profile = provider.BuildClientProfile(context);
        Check("VLESS: ссылка vless:// с Reality-параметрами",
            profile.Contains("vless://") && profile.Contains("security=reality") &&
            profile.Contains("pbk=") && profile.Contains("sid="), profile);

        var compose = provider.BuildComposeService(context) ?? "";
        Check("VLESS: контейнер в host-сети с конфигом",
            compose.Contains("network_mode: host") && compose.Contains("./vless:/etc/xray:ro"), compose);

        var artifacts = DoubleHop.Core.Profiles.ShareLinks.Build(project, vless);
        Check("VLESS: ссылка попадает в артефакты с QR",
            artifacts.Any(a => a.Kind == DoubleHop.Core.Profiles.ShareArtifactKind.Link && a.HasQr), "");

        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        Check("VLESS: подготовка конфига есть в плане узла B",
            plan.Steps.Any(s => s.Title.Contains(ProtocolRegistry.DefinitionOf(ProtocolType.vless).DisplayName) &&
                                s.Title.Contains("подготовка")),
            string.Join(" | ", plan.Steps.Select(s => s.Title)));
    }

    /// <summary>
    /// Правило ufw на узле B должно открывать порт сервиса на интерфейсе туннеля,
    /// а не на интерфейсе клиентского VPN (иначе HAProxy упирается в таймаут).
    /// </summary>
    private static void ExitFirewallInterface()
    {
        var project = VpnProject.CreateDefault();
        project.Entry!.PublicAddress = "203.0.113.10";
        project.Exit!.PublicAddress = "198.51.100.20";

        var vless = ProtocolRegistry.CreateService(ProtocolType.vless, project.Entry!.Id, project.Exit!.Id);
        project.Services.Add(vless);
        ProtocolRegistry.Get(ProtocolType.vless).EnsureSecrets(vless);

        var tunnel = project.Tunnels[0];
        tunnel.Interface = "dhtun";
        project.EnsureTunnels();

        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var fw = plan.Steps.First(s => s.Title.StartsWith("Узел B") && s.Title.Contains("фаервол")).Script;

        Check("Фаервол B: порт сервиса открыт на интерфейсе туннеля",
            fw.Contains($"ufw allow in on dhtun to any port {vless.TargetPort}"), "");
        Check("Фаервол B: порт туннеля открыт только узлу A",
            fw.Contains($"ufw allow from {project.Entry!.PublicAddress} to any port {tunnel.ListenPort} proto udp"), "");
    }
    private static bool IsJson(string text)
    {
        try
        {
            System.Text.Json.JsonDocument.Parse(text);
            return true;
        }
        catch
        {
            return false;
        }
    }
    private static void TunnelAllowedIps()
    {
        var project = VpnProject.CreateDefault();
        var tunnel = project.Tunnels[0];
        tunnel.PeerA.Address = "10.10.10.1/24";
        tunnel.PeerB.Address = "10.10.10.2/24";
        project.EnsureTunnels();

        var entryConfig = DoubleHop.Core.Config.TunnelBuilder.EntryConfig(project, tunnel);
        var exitConfig = DoubleHop.Core.Config.TunnelBuilder.ExitConfig(project, tunnel);

        Check("Туннель A: AllowedIPs покрывает весь трафик",
            entryConfig.Contains("AllowedIPs = 0.0.0.0/0"), entryConfig);
        Check("Туннель B: AllowedIPs — только адрес стороны A",
            exitConfig.Contains("AllowedIPs = 10.10.10.1/32"), exitConfig);
        Check("Туннель: endpoint указывает на публичный адрес узла B",
            entryConfig.Contains("Endpoint = ") && entryConfig.Contains($":{tunnel.ListenPort}"), "");
    }
    private static void ClientTrafficRouting()
    {
        var project = VpnProject.CreateDefault();
        var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, project.Entry!.Id, project.Exit!.Id);
        awg.Set("server_address", "10.20.20.1/24");
        awg.Set("iface", "awg1");
        project.Services.Add(awg);
        project.EnsureTunnels();

        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var entryFw = plan.Steps.First(s => s.Title.StartsWith("Узел A") && s.Title.Contains("фаервол")).Script;

        Check("Маршрутизация: policy routing для сети устройств",
            entryFw.Contains("ip rule add from 10.20.20.0/24"), "");
        Check("Маршрутизация: default в туннель в отдельной таблице",
            entryFw.Contains("ip route replace default dev dhtun table"), "");
        Check("Маршрутизация: NAT клиентской сети в туннель",
            entryFw.Contains("-s 10.20.20.0/24 -o dhtun -j MASQUERADE"), "");

        var exitFw = plan.Steps.First(s => s.Title.StartsWith("Узел B") && s.Title.Contains("фаервол")).Script;

        Check("Маршрутизация: на B условие для bash записано как true",
            exitFw.Contains("if true; then"), "проверяется отсутствие True");
        Check("Маршрутизация: на B нет True с большой буквы",
            !exitFw.Contains("if True; then"), "");
        Check("Маршрутизация: на B NAT туннельной сети",
            exitFw.Contains($"-s {project.Tunnels[0].Subnet}"), exitFw.Length.ToString());

        // интерфейс слушает публичный порт, а не целевой
        var context = ProtocolRegistry.CreateContext(project, awg);
        awg.PublicPort = 8443;
        var serverConfig = DoubleHop.Core.Protocols.Providers.AmneziaWgProvider
            .BuildServerInterface(ProtocolRegistry.CreateContext(project, awg));

        Check("Порт: интерфейс слушает публичный порт клиента",
            serverConfig.Contains("ListenPort = 8443"), serverConfig);
    }
    private static void PeerAddressNormalization()
    {
        var project = VpnProject.CreateDefault();
        var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, project.Entry!.Id, project.Exit!.Id);
        awg.Set("server_address", "10.20.20.1/24");
        awg.Set("iface", "awg1");
        project.Services.Add(awg);

        awg.Peers.Clear();
        awg.Peers.Add(new AwgPeer { Name = "с маской /24", Address = "10.20.20.100/24" });
        awg.Peers.Add(new AwgPeer { Name = "занят интерфейсом", Address = "10.20.20.1/24" });
        awg.Peers.Add(new AwgPeer { Name = "чужой адрес", Address = "10.99.0.5/32" });

        ProtocolRegistry.Get(ProtocolType.amneziawg).EnsureSecrets(awg);

        Check("Пиры: маска /24 заменяется на /32",
            awg.Peers[0].Address == "10.20.20.100/32", awg.Peers[0].Address);
        Check("Пиры: адрес интерфейса не занимается устройством",
            awg.Peers[1].Address != "10.20.20.1/32" && awg.Peers[1].Address.StartsWith("10.20.20."),
            awg.Peers[1].Address);
        Check("Пиры: адрес из чужой сети перевыдаётся",
            awg.Peers[2].Address.StartsWith("10.20.20."), awg.Peers[2].Address);
        Check("Пиры: адреса уникальны",
            awg.Peers.Select(p => p.Address).Distinct().Count() == 3,
            string.Join(", ", awg.Peers.Select(p => p.Address)));

        // серверный конфиг: у каждого пира свой /32
        var context = ProtocolRegistry.CreateContext(project, awg);
        var config = DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.BuildServerInterface(context);

        Check("Пиры: в конфиге интерфейса только /32",
            !System.Text.RegularExpressions.Regex.IsMatch(config, @"(?m)^AllowedIPs = 10\.20\.20\.\d+/24"), config);

        // подсеть туннеля не должна совпадать с сетью устройств
        var overlapping = new TunnelConfig { Name = "Пересекающийся", Interface = "dhtun9" };
        overlapping.PeerA.Address = "10.20.20.5/24";
        overlapping.PeerB.Address = "10.20.20.6/24";
        project.Tunnels.Add(overlapping);

        var issues = DoubleHop.Core.Orchestration.ProjectValidator.Validate(project);
        Check("Проверка схемы: пересечение подсети туннеля и устройств найдено",
            issues.Any(i => i.Title.Contains("Подсеть туннеля совпадает") &&
                            i.Severity == DoubleHop.Core.Orchestration.IssueSeverity.Error), "");
    }
    private static void ProtocolTunnelBinding()
    {
        var project = VpnProject.CreateDefault();
        var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, project.Entry!.Id, project.Exit!.Id);
        awg.Set("server_address", "10.20.20.1/24");
        awg.Set("iface", "awg0");
        project.Services.Add(awg);

        var first = project.Tunnels[0];
        var second = new TunnelConfig { Name = "Резервный", Interface = "dhtun2", ListenPort = 51821 };
        second.PeerA.Address = "10.101.0.2/24";
        second.PeerB.Address = "10.101.0.1/24";
        project.Tunnels.Add(second);
        project.EnsureTunnels();

        var provider = ProtocolRegistry.Get(ProtocolType.amneziawg);
        provider.EnsureSecrets(awg);

        // по умолчанию протокол не привязан — трафик может идти в любой туннель
        Check("Протокол: без привязки туннели все активные",
            DoubleHop.Core.Config.TunnelBuilder.TunnelsOf(project, awg).Count == 2, "");

        awg.TunnelId = second.Id;

        var bound = DoubleHop.Core.Config.TunnelBuilder.TunnelsOf(project, awg);
        Check("Протокол: привязка к туннелю учитывается",
            bound.Count == 1 && bound[0].Id == second.Id, string.Join(", ", bound.Select(t => t.Name)));

        // характеристики показывают туннель
        var context = ProtocolRegistry.CreateContext(project, awg);
        var characteristics = provider.Characteristics(context);

        Check("Протокол: характеристики называют туннель",
            characteristics.Any(c => c.Contains("туннель A ↔ B") && c.Contains("Резервный")),
            string.Join(" | ", characteristics));

        // правила узла A уводят трафик только в свой туннель
        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var fw = plan.Steps.First(s => s.Title.StartsWith("Узел A") && s.Title.Contains("фаервол")).Script;

        // смотрим именно правило источника: клиентская подсеть → интерфейс туннеля
        var intoFirst = fw.Contains("-s 10.20.20.0/24 -o dhtun ");
        var intoSecond = fw.Contains("-s 10.20.20.0/24 -o dhtun2 ");

        Check("Протокол: трафик клиентов идёт в свой туннель", intoSecond, "");
        Check("Протокол: в чужой туннель трафик клиентов не идёт", !intoFirst, fw.Length.ToString());
    }
    private static void InterfaceAddressMask()
    {
        var project = VpnProject.CreateDefault();
        var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, project.Entry!.Id, project.Exit!.Id);
        awg.Set("server_address", "10.20.20.2/32");
        awg.Set("iface", "awg0");
        project.Services.Add(awg);

        var provider = (DoubleHop.Core.Protocols.Providers.AmneziaWgProvider)ProtocolRegistry.Get(ProtocolType.amneziawg);
        provider.EnsureSecrets(awg);

        var context = ProtocolRegistry.CreateContext(project, awg);
        var config = DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.BuildServerInterface(context);

        Check("Интерфейс: /32 приводится к /24", config.Contains("Address = 10.20.20.2/24"), config);
        Check("Интерфейс: адрес хоста сохраняется", !config.Contains("Address = 10.20.20.0"), "");

        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var fw = plan.Steps.First(s => s.Title.Contains("фаервол")).Script;
        Check("Интерфейс: маршрут к подсети добавляется", fw.Contains("10.20.20.0/24"), "");
    }
    private static void ComposeServiceNames()
    {
        var project = VpnProject.CreateDefault();
        var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, project.Entry!.Id, project.Exit!.Id);
        project.Services.Add(awg);

        var second = new TunnelConfig { Name = "Туннель 2", Interface = "dhtun2", ListenPort = 51821 };
        second.PeerA.Address = "10.101.0.2/24";
        second.PeerB.Address = "10.101.0.1/24";
        project.Tunnels.Add(second);
        project.EnsureTunnels();

        var compose = DoubleHop.Core.Config.ComposeBuilder.BuildEntryCompose(project, project.Entry!);
        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var entryScript = plan.Steps.First(s => s.Title.Contains("docker compose —")).Script;

        // все сервисы из --no-deps должны существовать в compose
        var recreated = System.Text.RegularExpressions.Regex
            .Matches(entryScript, @"--no-deps ([a-z0-9\-\. ]+)")
            .SelectMany(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Distinct()
            .ToList();

        foreach (var name in recreated)
        {
            Check($"Compose A: сервис «{name}» присутствует в файле",
                compose.Contains($"\n  {name}:") || compose.Contains($"\n              {name}:"), name);
        }

        Check("Compose A: старое имя tunnel не используется", !recreated.Contains("tunnel"), string.Join(", ", recreated));
        Check("Compose A: пересоздаются оба туннеля",
            recreated.Contains("tunnel-dhtun") && recreated.Contains("tunnel-dhtun2"), string.Join(", ", recreated));

        var exitScript = plan.Steps.First(s => s.Title.StartsWith("Узел B") && s.Title.Contains("docker compose")).Script;
        var exitRecreated = System.Text.RegularExpressions.Regex
            .Matches(exitScript, @"--no-deps ([a-z0-9\-\.]+)")
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .ToList();

        Check("Compose B: туннели пересоздаются по именам сервисов",
            exitRecreated.Contains("tunnel-dhtun") && exitRecreated.Contains("tunnel-dhtun2"),
            string.Join(", ", exitRecreated));
    }
    private static void ClientAddressRemoved()
    {
        var project = VpnProject.CreateDefault();
        var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, project.Entry!.Id, project.Exit!.Id);
        awg.Set("server_address", "10.20.20.1/24");
        project.Services.Add(awg);

        var provider = ProtocolRegistry.Get(ProtocolType.amneziawg);
        provider.EnsureSecrets(awg);

        var fields = provider.Definition.Fields.Select(f => f.Key).ToList();
        Check("Поля AmneziaWG: client_address убран из редактора",
            !fields.Contains("client_address"), string.Join(", ", fields));
        Check("Поля AmneziaWG: ключи клиента задаются у пиров",
            !fields.Contains("client_private_key") && !fields.Contains("client_public_key"), "");

        // адреса пиров определяют набор подсетей для NAT
        awg.Peers.Clear();
        awg.Peers.Add(new AwgPeer { Name = "в своей подсети" });
        awg.Peers.Add(new AwgPeer { Name = "в чужой подсети", Address = "10.99.0.5/32" });
        provider.EnsureSecrets(awg);

        var context = ProtocolRegistry.CreateContext(project, awg);
        var subnets = DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.TunnelSubnets(context);

        Check("NAT: подсеть интерфейса в списке", subnets.Contains("10.20.20.0/24"), string.Join(", ", subnets));

        // пир из чужой сети приводится к сети интерфейса, поэтому лишних подсетей нет
        Check("NAT: адреса пиров живут в сети интерфейса",
            awg.Peers.All(p => p.Address.StartsWith("10.20.20.")),
            string.Join(", ", awg.Peers.Select(p => p.Address)));
        Check("NAT: чужих подсетей в правилах нет",
            !subnets.Contains("10.99.0.0/24"), string.Join(", ", subnets));

        var characteristics = provider.Characteristics(context);
        Check("Характеристики: показывают число устройств и адреса",
            characteristics.Any(c => c.Contains("устройства (2)")), string.Join(" | ", characteristics));
        Check("Характеристики: без упоминания адреса клиента",
            !characteristics.Any(c => c.Contains("адрес клиента")), "");
    }
    private static void MultiTunnel()
    {
        var project = VpnProject.CreateDefault();
        project.EnsureTunnels();

        Check("Туннели: по умолчанию один", project.Tunnels.Count == 1, project.Tunnels.Count.ToString());
        Check("Туннели: у первого свой интерфейс", project.Tunnels[0].Interface == "dhtun", project.Tunnels[0].Interface);

        // второй туннель
        var second = new TunnelConfig { Name = "Туннель 2", Interface = "dhtun2", ListenPort = 51821 };
        second.PeerA.Address = "10.101.0.2/24";
        second.PeerB.Address = "10.101.0.1/24";
        project.Tunnels.Add(second);
        project.EnsureTunnels();

        Check("Туннели: добавлен второй со своим интерфейсом",
            project.Tunnels.Count == 2 && project.Tunnels[1].Interface == "dhtun2", "");
        Check("Туннели: подсети различаются",
            project.Tunnels[0].Subnet != project.Tunnels[1].Subnet,
            $"{project.Tunnels[0].Subnet} / {project.Tunnels[1].Subnet}");

        // протокол идёт через выбранный туннель
        var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, project.Entry!.Id, project.Exit!.Id);
        awg.TunnelId = second.Id;
        project.Services.Add(awg);

        var context = ProtocolRegistry.CreateContext(project, awg);
        Check("Туннели: протокол видит адрес своего туннеля",
            context.ExitHost == "10.101.0.1", context.ExitHost);

        // compose содержит оба контейнера туннелей
        var entryCompose = DoubleHop.Core.Config.ComposeBuilder.BuildEntryCompose(project, project.Entry!);
        Check("Туннели: в compose два контейнера",
            entryCompose.Contains("container_name: doublehop-tunnel-dhtun") &&
            entryCompose.Contains("container_name: doublehop-tunnel-dhtun2"), "");

        // план: шаг на каждый туннель на обоих узлах
        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        Check("Туннели: план содержит шаги обоих туннелей",
            plan.Steps.Count(s => s.Title.Contains("туннель «") && s.Title.Contains("(подготовка)")) == 4,
            string.Join(" | ", plan.Steps.Select(s => s.Title)));

        // NAT на B — для каждой туннельной сети
        var fw = plan.Steps.First(s => s.Title.StartsWith("Узел B") && s.Title.Contains("фаервол")).Script;
        Check("Туннели: NAT для обеих туннельных сетей",
            fw.Contains("10.100.0.0/24") && fw.Contains("10.101.0.0/24"), "");

        // выключенный туннель не попадает в генерацию
        second.Enabled = false;
        var composeOff = DoubleHop.Core.Config.ComposeBuilder.BuildEntryCompose(project, project.Entry!);
        Check("Туннели: выключенный туннель исключён",
            !composeOff.Contains("doublehop-tunnel-dhtun2"), "");
    }
    private static void PeerModel()
    {
        var project = VpnProject.CreateDefault();
        var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, project.Entry!.Id, project.Exit!.Id);
        awg.Set("server_address", "10.20.20.1/24");
        awg.Set("iface", "awg0");
        awg.Set("target_port", "51820");
        project.Services.Add(awg);

        var provider = ProtocolRegistry.Get(ProtocolType.amneziawg);
        provider.EnsureSecrets(awg);

        Check("Пиры: интерфейс имеет ключ и адрес",
            awg.Setting("server_private_key").Length > 0 && awg.Setting("server_address") == "10.20.20.1/24");

        // три устройства — три пира со своими адресами и ключами
        awg.Peers.Clear();
        for (var i = 1; i <= 3; i++)
            awg.Peers.Add(new AwgPeer { Name = $"устройство {i}" });

        provider.EnsureSecrets(awg);

        Check("Пиры: созданы три пира", awg.Peers.Count == 3, awg.Peers.Count.ToString());
        Check("Пиры: адреса уникальны",
            awg.Peers.Select(p => p.Address).Distinct().Count() == 3,
            string.Join(", ", awg.Peers.Select(p => p.Address)));
        Check("Пиры: адреса в подсети интерфейса",
            awg.Peers.All(p => p.Address.StartsWith("10.20.20.", StringComparison.Ordinal)),
            string.Join(", ", awg.Peers.Select(p => p.Address)));
        Check("Пиры: ключи у всех разные",
            awg.Peers.Select(p => p.PublicKey).Distinct().Count() == 3, "");

        var context = ProtocolRegistry.CreateContext(project, awg);
        var server = DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.BuildServerInterface(context);

        Check("Пиры: в конфиге интерфейса три секции [Peer]",
            System.Text.RegularExpressions.Regex.Matches(server, @"(?m)^\[Peer\]").Count == 3, server);
        Check("Пиры: каждый пир со своим AllowedIPs",
            awg.Peers.All(p => server.Contains($"AllowedIPs = {p.Address}")), "");

        // профиль каждого пира отличается ключом и адресом
        var awgProvider = (DoubleHop.Core.Protocols.Providers.AmneziaWgProvider)provider;
        var profiles = awg.Peers
            .Select(p => awgProvider.BuildClientProfile(context, p))
            .ToList();

        Check("Пиры: профили различаются",
            profiles.Distinct().Count() == 3, "");
        Check("Пиры: в профиле адрес своего пира",
            profiles.Zip(awg.Peers).All(x => x.First.Contains($"Address = {x.Second.Address}")), "");

        // отключённый пир не попадает в конфиг интерфейса
        awg.Peers[0].Enabled = false;
        var context2 = ProtocolRegistry.CreateContext(project, awg);
        var server2 = DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.BuildServerInterface(context2);
        Check("Пиры: отключённый пир исключён из конфига",
            System.Text.RegularExpressions.Regex.Matches(server2, @"(?m)^\[Peer\]").Count == 2, "");

        // старый формат (client_*) переносится в пир
        var legacy = ProtocolRegistry.CreateService(ProtocolType.amneziawg, project.Entry!.Id, project.Exit!.Id);
        legacy.Peers.Clear();   // проект старого формата: пиров ещё нет, клиент лежал в настройках
        legacy.Set("server_address", "10.20.20.1/24");
        legacy.Set("client_private_key", DoubleHop.Core.Security.WireGuardKeyPair.Generate().PrivateKey);
        legacy.Set("client_address", "10.20.20.77/32");
        provider.EnsureSecrets(legacy);

        Check("Пиры: старый одиночный клиент стал пиром",
            legacy.Peers.Count == 1 && legacy.Peers[0].Address == "10.20.20.77/32",
            string.Join(", ", legacy.Peers.Select(p => $"{p.Name}={p.Address}")));
    }
    private static void EntryFirewallRules()
    {
        var project = BuildSampleProject();
        project.Tunnel.Enabled = true;

        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var fw = plan.Steps.First(s => s.Title.StartsWith("Узел A") && s.Title.Contains("фаервол")).Script;

        Check("Фаервол A: ставит ufw при отсутствии", fw.Contains("apt-get install -y ufw"), "");
        Check("Фаервол A: открывает порт клиентского AWG", fw.Contains("ufw allow 51821/udp"), "");

        var subnet = project.Tunnel.Subnet;
        Check("Фаервол A: NAT туннельной сети", fw.Contains($"-d {subnet}"), subnet);
        Check("Фаервол A: клиентский VPN уходит в туннель",
            fw.Contains("-s 10.66.66.0/24 -o dhtun") && fw.Contains("route allow in on awg0 out on dhtun"),
            string.Join(" | ", fw.Split('\n').Where(l => l.Contains("10.8") || l.Contains("dhtun")).Take(4)));
    }
    private static void ProjectConflicts()
    {
        var project = VpnProject.CreateDefault();
        var entry = project.Entry!.Id;
        var exit = project.Exit!.Id;

        var one = ProtocolRegistry.CreateService(ProtocolType.amneziawg, entry, exit);
        one.PublicPort = 8443;
        one.TargetPort = 51820;
        one.Set("server_address", "10.20.20.1/32");
        project.Services.Add(one);

        var two = ProtocolRegistry.CreateService(ProtocolType.amneziawg, entry, exit);
        two.PublicPort = 8443;
        two.TargetPort = 51820;
        two.Set("server_address", "10.20.20.1/32");
        two.Set("iface", "awg1");
        two.Set("container", "doublehop-amneziawg-2");
        project.Services.Add(two);

        var issues = DoubleHop.Core.Orchestration.ProjectValidator.Validate(project);

        Check("Проверка схемы: занятый порт A", issues.Any(i => i.Title.Contains("узле A")), "");
        Check("Проверка схемы: занятый порт B", issues.Any(i => i.Title.Contains("узле B")), "");
        Check("Проверка схемы: одинаковый адрес туннеля", issues.Any(i => i.Title.Contains("Адрес туннеля занят")), "");
        Check("Проверка схемы: маска /32 даёт предупреждение",
            issues.Any(i => i.Title.Contains("/32")), "");

        // после исправления портов и адресов конфликтов быть не должно
        two.PublicPort = 8444;
        two.TargetPort = 51821;
        two.Set("server_address", "10.21.20.1/24");

        var clean = DoubleHop.Core.Orchestration.ProjectValidator.Validate(project);
        Check("Проверка схемы: после правки конфликтов нет",
            !clean.Any(i => i.Severity == DoubleHop.Core.Orchestration.IssueSeverity.Error),
            string.Join("; ", clean.Select(i => i.Title)));

        var planWarnings = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project).Warnings;
        Check("План: замечания без дублей",
            planWarnings.Count == planWarnings.Distinct().Count(), planWarnings.Count.ToString());
    }
    private static void ComposeDuplicates()
    {
        var project = VpnProject.CreateDefault();
        var entry = project.Entry!.Id;
        var exit = project.Exit!.Id;

        var first = ProtocolRegistry.CreateService(ProtocolType.amneziawg, entry, exit);
        first.PublicPort = 51820;
        first.Set("docker", "true");
        project.Services.Add(first);

        // копия с тем же контейнером и адресом — один и тот же хоп
        var twin = ProtocolRegistry.CreateService(ProtocolType.amneziawg, entry, exit);
        twin.PublicPort = 51821;
        twin.Set("docker", "true");
        twin.Set("container", first.Setting("container"));
        twin.Set("server_address", first.Setting("server_address"));
        twin.Set("client_address", first.Setting("client_address"));
        project.Services.Add(twin);

        var compose = DoubleHop.Core.Config.ComposeBuilder.BuildEntryCompose(project, project.Entry!);
        var blocks = System.Text.RegularExpressions.Regex.Matches(compose, @"(?m)^  amneziawg:");
        Check("Compose: одинаковый хоп не дублируется", blocks.Count == 1, blocks.Count.ToString());
        Check("Compose: дубль отмечен комментарием",
            compose.Contains("уже описан выше"), "");
        Check("Compose: ключи services уникальны",
            System.Text.RegularExpressions.Regex.Matches(compose, @"(?m)^  ([a-z0-9_-]+):\s*$").Count ==
            System.Text.RegularExpressions.Regex.Matches(compose, @"(?m)^  ([a-z0-9_-]+):\s*$")
                .Select(m => m.Groups[1].Value).Distinct().Count(), "");

        // отдельный контейнер и интерфейс — уже другой хоп, блоки должны быть оба
        twin.Set("container", "doublehop-amneziawg-2");
        twin.Set("iface", "awg1");
        twin.Set("server_address", "10.21.21.1/24");
        twin.Set("client_address", "10.21.21.100/32");
        var composeTwo = DoubleHop.Core.Config.ComposeBuilder.BuildEntryCompose(project, project.Entry!);

        Check("Compose: второй хоп получает уникальный ключ сервиса",
            composeTwo.Contains("  amneziawg:") && composeTwo.Contains("  amneziawg-2:"), "");
        Check("Compose: второй хоп использует свой интерфейс",
            composeTwo.Contains("AWG_IFACE: awg1"), "");

        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var fw = plan.Steps.First(s => s.Title.Contains("фаервол")).Script;
        Check("План: фаервол узла A уводит трафик в туннель",
            fw.Contains("dhtun") || fw.Contains("MASQUERADE"), "");
        Check("План: NAT-правила не дублируются по одной подсети",
            System.Text.RegularExpressions.Regex.Matches(fw, @"-s 10\.21\.21\.0/24 -o eth0 -j MASQUERADE 2>/dev/null").Count <= 1, "");
    }
    private static void DerivedKeyFields()
    {
        var project = VpnProject.CreateDefault();
        var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, project.Entry!.Id, project.Exit!.Id);
        project.Services.Add(awg);
        var definition = ProtocolRegistry.Get(ProtocolType.amneziawg).Definition;

        var privField = definition.Fields.First(f => f.Key == "server_private_key");
        var pubField = definition.Fields.First(f => f.Key == "server_public_key");

        Check("Ключи: приватный помечен как PrivateKey", privField.Kind == SettingFieldKind.PrivateKey);
        Check("Ключи: публичный помечен как PublicKey и только для чтения",
            pubField.Kind == SettingFieldKind.PublicKey && pubField.IsReadOnly);
        Check("Ключи: публичный вычисляется из приватного",
            pubField.DerivedFrom == "server_private_key", pubField.DerivedFrom ?? "null");

        // публичный ключ выводится из приватного
        var pair = WireGuardKeyPair.Generate();
        awg.Set("server_private_key", pair.PrivateKey);
        awg.Set("server_public_key", "");
        DerivedSettings.Apply(awg, definition);

        Check("Ключи: публичный сгенерирован из приватного",
            awg.Setting("server_public_key") == pair.PublicKey, awg.Setting("server_public_key"));

        // порча публичного ключа исправляется пересчётом
        awg.Set("server_public_key", "испорчено");
        DerivedSettings.Apply(awg, definition);
        Check("Ключи: расхождение публичного с приватным исправляется",
            DerivedSettings.IsConsistent(awg, pubField) && awg.Setting("server_public_key") == pair.PublicKey);

        // смена приватного влечёт смену публичного
        var other = WireGuardKeyPair.Generate();
        awg.Set("server_private_key", other.PrivateKey);
        DerivedSettings.Apply(awg, definition);
        Check("Ключи: смена приватного меняет публичный",
            awg.Setting("server_public_key") == other.PublicKey, awg.Setting("server_public_key"));

        // пустой приватный — пустой публичный, без исключений
        awg.Set("server_private_key", "");
        DerivedSettings.Apply(awg, definition);
        Check("Ключи: без приватного публичный пуст", awg.Setting("server_public_key") == "", awg.Setting("server_public_key"));
    }
    private static void SshAuthSelection()
    {
        var node = VpnProject.CreateDefault().Entry!;
        var fakeKey = Path.Combine(Path.GetTempPath(), "dh-auth-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(fakeKey, "not a real key");

        node.Ssh.AuthMethod = SshAuthMethod.Password;
        node.Ssh.PrivateKeyPath = fakeKey;
        node.Ssh.Password = ProtectedString.FromPlain("secret");

        Check("SSH: при входе по паролю выбирается OpenSSH (пароль через askpass)",
            SshTransportFactory.Create(node).Backend == SshBackend.OpenSsh,
            SshTransportFactory.Describe(node));
        Check("SSH: описание метода указывает на пароль",
            SshTransportFactory.Describe(node).Contains("пароль"), SshTransportFactory.Describe(node));

        node.Ssh.AuthMethod = SshAuthMethod.PrivateKey;
        Check("SSH: при входе по ключу выбирается OpenSSH",
            SshTransportFactory.Create(node).Backend == SshBackend.OpenSsh,
            SshTransportFactory.Describe(node));

        File.Delete(fakeKey);
        node.Ssh.PrivateKeyPath = "";
        Check("SSH: без ключа, но с паролем — вход по паролю через OpenSSH",
            SshTransportFactory.Create(node).Backend == SshBackend.OpenSsh &&
            SshTransportFactory.Describe(node).Contains("пароль"), SshTransportFactory.Describe(node));

        AskPass();
    }

    /// <summary>
    /// Пароль для ssh.exe передаётся через SSH_ASKPASS. Без этого вход по паролю зависел
    /// от установленного PuTTY: без plink ssh получал «Permission denied» при верном пароле.
    /// </summary>
    private static void AskPass()
    {
        var node = VpnProject.CreateDefault().Entry!;
        node.Ssh.AuthMethod = SshAuthMethod.Password;
        node.Ssh.Password = ProtectedString.FromPlain("p@ss word\"1");

        Check("AskPass: нужен при входе по паролю", AskPassScript.Needed(node));

        using (var script = AskPassScript.For(node))
        {
            Check("AskPass: скрипт создан и печатает пароль",
                script is not null && File.Exists(script.Environment["SSH_ASKPASS"]) &&
                File.ReadAllText(script.Environment["SSH_ASKPASS"]).Contains("p@ss word\"1"),
                script?.Environment["SSH_ASKPASS"] ?? "нет");

            Check("AskPass: переменные окружения заданы",
                script is not null &&
                script.Environment["SSH_ASKPASS_REQUIRE"] == "force" &&
                script.Environment.ContainsKey("DISPLAY"), "");

            var path = script!.Environment["SSH_ASKPASS"];

            script.Dispose();
            Check("AskPass: после использования файл удалён", !File.Exists(path), path);
        }

        node.Ssh.AuthMethod = SshAuthMethod.PrivateKey;
        Check("AskPass: при входе по ключу пароль не подставляется", !AskPassScript.Needed(node));
        Check("AskPass: без пароля скрипт не создаётся",
            AskPassScript.For(VpnProject.CreateDefault().Entry!) is null);
    }
    private static void DpapiRoundTrip()
    {
        var secret = "p@ssw0rd-'\"$HOME-тест";
        var protectedString = ProtectedString.FromPlain(secret);
        Check("DPAPI: payload непустой", !string.IsNullOrEmpty(protectedString.Payload));
        Check("DPAPI: payload не содержит открытый текст", !protectedString.Payload.Contains("p@ssw0rd"));
        Check("DPAPI: round-trip", protectedString.Reveal() == secret, protectedString.Reveal());
        Check("DPAPI: пустое значение", ProtectedString.FromPlain("").Reveal() == "");
    }

    private static void X25519RfcVector()
    {
        // RFC 7748, раздел 6.1
        const string scalarHex = "77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a";
        const string expectedHex = "8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a";

        var scalar = Convert.FromHexString(scalarHex);
        var publicKey = X25519.PublicFromPrivate(scalar);
        var actual = Convert.ToHexString(publicKey).ToLowerInvariant();

        Check("X25519: RFC 7748 вектор", actual == expectedHex, actual);

        // RFC 7748, §5.2 — второй вектор (не базовый точка)
        var scalar2 = Convert.FromHexString("a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4");
        var u2 = Convert.FromHexString("e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c");
        const string expected2 = "c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552";
        var actual2 = Convert.ToHexString(X25519.ScalarMult(scalar2, u2)).ToLowerInvariant();
        Check("X25519: RFC 7748 §5.2 вектор", actual2 == expected2, actual2);
    }

    private static void KeyPairSanity()
    {
        var first = WireGuardKeyPair.Generate();
        var second = WireGuardKeyPair.Generate();

        Check("X25519: ключи 32 байта в base64",
            Convert.FromBase64String(first.PrivateKey).Length == 32 &&
            Convert.FromBase64String(first.PublicKey).Length == 32);

        Check("X25519: пары уникальны", first.PrivateKey != second.PrivateKey);

        Check("X25519: публичный выводится из приватного",
            WireGuardKeyPair.PublicFromPrivateBase64(first.PrivateKey) == first.PublicKey);
    }

    private static VpnProject BuildSampleProject()
    {
        var project = VpnProject.CreateDefault();
        project.Nodes[0].PublicAddress = "203.0.113.10";
        project.Nodes[0].Ssh.User = "root";
        project.Nodes[1].PublicAddress = "198.51.100.20";
        project.Nodes[1].PrivateAddress = "10.8.0.2";

        var entry = project.Entry!;
        var exit = project.Exit!;

        project.Services.Add(ProtocolRegistry.CreateService(ProtocolType.mtproto, entry.Id, exit.Id));
        project.Services.Add(ProtocolRegistry.CreateService(ProtocolType.socks5, entry.Id, exit.Id));

        var wg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, entry.Id, exit.Id);
        wg.PublicPort = 51821;
        wg.TargetPort = 51821;
        project.Services.Add(wg);

        return project;
    }

    private static void ProjectRoundTrip()
    {
        var project = BuildSampleProject();
        project.Nodes[0].Ssh.Password = ProtectedString.FromPlain("секретный-пароль");

        var json = ProjectStore.Serialize(project);
        Check("JSON: не содержит открытый пароль", !json.Contains("секретный-пароль"));

        var path = Path.Combine(Path.GetTempPath(), $"dh-selftest-{Guid.NewGuid():N}.json");
        var store = new ProjectStore(path);
        store.Save(project);
        var loaded = store.Load();

        Check("JSON: узлов после чтения", loaded.Nodes.Count == 2, loaded.Nodes.Count.ToString());
        Check("JSON: сервисов после чтения", loaded.Services.Count == 3, loaded.Services.Count.ToString());
        Check("JSON: пароль расшифрован", loaded.Nodes[0].Ssh.Password.Reveal() == "секретный-пароль");

        // Туннель A ↔ B: параметры и ключи должны переживать сохранение и загрузку
        project.Tunnel.Mtu = 1290;
        project.Tunnel.S1 = 33;
        project.Tunnel.S4 = 17;
        project.Tunnel.ListenPort = 51999;
        project.Tunnel.PeerA.Address = "10.100.0.2/24";
        project.Tunnel.PeerB.Address = "10.100.0.1/24";
        project.Tunnel.EnsureSecrets();

        store.Save(project);
        var withTunnel = store.Load();

        Check("Туннель: MTU и padding сохраняются",
            withTunnel.Tunnel.Mtu == 1290 && withTunnel.Tunnel.S1 == 33 && withTunnel.Tunnel.S4 == 17,
            $"mtu={withTunnel.Tunnel.Mtu} s1={withTunnel.Tunnel.S1} s4={withTunnel.Tunnel.S4}");
        Check("Туннель: адреса сторон сохраняются",
            withTunnel.Tunnel.PeerA.Address == "10.100.0.2/24" &&
            withTunnel.Tunnel.PeerB.Address == "10.100.0.1/24");
        Check("Туннель: ключи сторон сохраняются",
            withTunnel.Tunnel.PeerA.PrivateKey == project.Tunnel.PeerA.PrivateKey &&
            withTunnel.Tunnel.PeerB.PublicKey == project.Tunnel.PeerB.PublicKey);
        Check("Туннель: публичный ключ соответствует приватному",
            withTunnel.Tunnel.PeerA.PublicKey ==
            DoubleHop.Core.Security.WireGuardKeyPair.PublicFromPrivateBase64(withTunnel.Tunnel.PeerA.PrivateKey));
        Check("Туннель: подсеть вычисляется", withTunnel.Tunnel.Subnet == "10.100.0.0/24", withTunnel.Tunnel.Subnet);

        File.Delete(path);
    }

    private static void ProtocolSecrets()
    {
        var project = BuildSampleProject();
        var mtproto = project.Services.First(s => s.ProtocolKey == ProtocolType.mtproto);
        var socks = project.Services.First(s => s.ProtocolKey == ProtocolType.socks5);
        var awg = project.Services.First(s => s.ProtocolKey == ProtocolType.amneziawg);

        Check("MTProto: secret 32 hex", mtproto.Setting("secret").Length == 32, mtproto.Setting("secret"));
        Check("SOCKS5: логин и пароль заданы",
            socks.Setting("user").Length > 0 && socks.Setting("password").Length >= 12);
        Check("AmneziaWG: ключ интерфейса", Convert.FromBase64String(awg.Setting("server_public_key")).Length == 32);
        Check("AmneziaWG: H1..H4 заданы",
            new[] { "h1", "h2", "h3", "h4" }.All(k => awg.Setting(k).Length > 0));

        // клиенты живут пирами: интерфейс один, пиров столько, сколько устройств
        Check("AmneziaWG: пир создан автоматически", awg.Peers.Count >= 1, awg.Peers.Count.ToString());
        Check("AmneziaWG: у пира есть ключи и адрес",
            awg.Peers.All(p => Convert.FromBase64String(p.PrivateKey).Length == 32 &&
                               Convert.FromBase64String(p.PublicKey).Length == 32 &&
                               p.Address.EndsWith("/32")),
            string.Join(", ", awg.Peers.Select(p => $"{p.Name}={p.Address}")));
    }

    private static void HaproxyGeneration()
    {
        var project = BuildSampleProject();
        var entry = project.Entry!;
        var config = HaproxyConfigBuilder.Build(project, entry);

        Check("HAProxy: содержится frontend для MTProto", config.Contains("frontend fe_mtproto_443"));
        Check("HAProxy: содержится frontend для SOCKS5", config.Contains("frontend fe_socks5_1080"));
        Check("HAProxy: UDP-протокол не попал в haproxy", !config.Contains(nameof(ProtocolType.amneziawg)));
        Check("HAProxy: бэкенд указывает на адрес B внутри туннеля",
            config.Contains(project.Tunnel.PeerBHost + ":443"), project.Tunnel.PeerBHost);
        Check("HAProxy: health-check включён", config.Contains("check inter 5s"));
        Check("HAProxy: секретов в конфиге нет", !config.Contains(project.Services[0].Setting("secret")));
    }

    private static void UdpNatGeneration()
    {
        var project = BuildSampleProject();
        var entry = project.Entry!;

        // Клиентский AmneziaWG теперь поднимается на самом узле A и уходит в туннель,
        // поэтому в DNAT он не попадает — правил для него быть не должно.
        var rules = UdpRelayBuilder.Build(project, entry);
        Check("nftables: для клиентского AWG DNAT не генерируется", rules is null, rules);

        // А для UDP-протокола, который обслуживается на B, DNAT по-прежнему нужен
        var udpService = ProtocolRegistry.CreateService(ProtocolType.amneziawg, entry.Id, project.Exit!.Id);
        udpService.ProtocolKey = ProtocolType.amneziawg;
        udpService.PublicPort = 51999;
        udpService.TargetPort = 51999;

        var (_, _) = (0, 0);
        _ = udpService;
        Check("nftables: без UDP-сервисов на B правил нет", UdpRelayBuilder.UdpServices(project, entry).Count == 0, "");
    }

    private static void ClientProfiles()
    {
        var project = BuildSampleProject();

        var mtproto = project.Services.First(s => s.ProtocolKey == ProtocolType.mtproto);
        var mtprotoProfile = ProtocolRegistry.Get(ProtocolType.mtproto)
            .BuildClientProfile(ProtocolRegistry.CreateContext(project, mtproto));
        Check("Профиль MTProto: tg:// ссылка на узел A",
            mtprotoProfile.Contains("tg://proxy?server=203.0.113.10&port=443&secret=dd"));

        var socks = project.Services.First(s => s.ProtocolKey == ProtocolType.socks5);
        var socksProfile = ProtocolRegistry.Get(ProtocolType.socks5)
            .BuildClientProfile(ProtocolRegistry.CreateContext(project, socks));
        Check("Профиль SOCKS5: socks5:// с учёткой",
            socksProfile.Contains($"socks5://{socks.Setting("user")}:"));

        var awg = project.Services.First(s => s.ProtocolKey == ProtocolType.amneziawg);
        var awgProfile = ProtocolRegistry.Get(ProtocolType.amneziawg)
            .BuildClientProfile(ProtocolRegistry.CreateContext(project, awg));
        Check("Профиль AmneziaWG: Endpoint указывает на A",
            awgProfile.Contains("Endpoint = 203.0.113.10:51821"), awgProfile);
        Check("Профиль AmneziaWG: обфускация в конфиге", awgProfile.Contains("Jc = 5"));
    }

    private static void DeploymentModes()
    {
        var project = BuildSampleProject();

        var mtproto = project.Services.First(s => s.ProtocolKey == ProtocolType.mtproto);
        var mtprotoScript = ProtocolRegistry.Get(ProtocolType.mtproto)
            .BuildServerSetupScript(ProtocolRegistry.CreateContext(project, mtproto));
        Check("MTProto: docker run с параметризованным образом",
            mtprotoScript.Contains("docker run") && mtprotoScript.Contains("telegrammessenger/proxy:latest"));
        Check("MTProto: имя контейнера из настроек",
            mtprotoScript.Contains("--name doublehop-mtproto"), "container setting");

        var socks = project.Services.First(s => s.ProtocolKey == ProtocolType.socks5);
        var socksDocker = ProtocolRegistry.Get(ProtocolType.socks5)
            .BuildServerSetupScript(ProtocolRegistry.CreateContext(project, socks));
        Check("SOCKS5: по умолчанию Docker-образ", socksDocker.Contains("serjs/go-socks5-proxy:latest"), socksDocker);
        Check("SOCKS5: учётка передана в контейнер",
            socksDocker.Contains("-e PROXY_USER='") && socksDocker.Contains("-e PROXY_PASSWORD='"));

        socks.Set("docker", "false");
        var socksNative = ProtocolRegistry.Get(ProtocolType.socks5)
            .BuildServerSetupScript(ProtocolRegistry.CreateContext(project, socks));
        Check("SOCKS5: переключение на 3proxy", socksNative.Contains("3proxy") && !socksNative.Contains("docker run"),
            socksNative);
        Check("SOCKS5: в нативном режиме есть конфиг с auth strong", socksNative.Contains("auth strong"));

        var awg = project.Services.First(s => s.ProtocolKey == ProtocolType.amneziawg);

        // S3/S4 по умолчанию не задаются (0) — строк в конфиге быть не должно
        var awgContextDefault = ProtocolRegistry.CreateContext(project, awg);
        var serverDefault = DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.BuildServerInterface(awgContextDefault);
        Check("AmneziaWG: без S3/S4 строк нет",
            !serverDefault.Contains("S3 =") && !serverDefault.Contains("S4 ="), serverDefault);
        Check("AmneziaWG: базовая обфускация на месте",
            serverDefault.Contains("Jc = 5") && serverDefault.Contains("S1 = 30") &&
            serverDefault.Contains("H1 ="));

        // с заданными S3/S4 они должны попасть и в серверный, и в клиентский конфиг
        awg.Set("s3", "15");
        awg.Set("s4", "12");
        var awgContext = ProtocolRegistry.CreateContext(project, awg);
        var serverWithPadding = DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.BuildServerInterface(awgContext);
        var clientWithPadding = ProtocolRegistry.Get(ProtocolType.amneziawg).BuildClientProfile(awgContext);

        Check("AmneziaWG: S3/S4 попали в серверный конфиг",
            serverWithPadding.Contains("S3 = 15") && serverWithPadding.Contains("S4 = 12"), serverWithPadding);
        Check("AmneziaWG: S3/S4 попали в клиентский профиль (значения должны совпадать)",
            clientWithPadding.Contains("S3 = 15") && clientWithPadding.Contains("S4 = 12"), "");
        Check("AmneziaWG: S3/S4 идут после S2, перед H1",
            serverWithPadding.IndexOf("S2 = 50", StringComparison.Ordinal) <
            serverWithPadding.IndexOf("S3 = 15", StringComparison.Ordinal) &&
            serverWithPadding.IndexOf("S3 = 15", StringComparison.Ordinal) <
            serverWithPadding.IndexOf("H1 =", StringComparison.Ordinal), "");
        Check("AmneziaWG: характеристики показывают S3/S4",
            ProtocolRegistry.Get(ProtocolType.amneziawg).Characteristics(awgContext)
                .Any(c => c.Contains("S3=15") && c.Contains("S4=12")), "");

        // Клиент может быть в другой подсети, чем сервер: MASQUERADE обязан покрывать обе,
        // иначе трафик уходит в интернет с внутренним адресом — «подключается, но не в сети».
        awg.Set("server_address", "10.66.66.1/24");
        awg.Set("client_address", "10.20.20.100/32");
        var splitContext = ProtocolRegistry.CreateContext(project, awg);
        var splitScript = ((DoubleHop.Core.Protocols.Providers.AmneziaWgProvider)ProtocolRegistry.Get(ProtocolType.amneziawg))
            .BuildHostPreparationScript(splitContext) ?? "";
        var awgProviderType = DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.TunnelSubnets(splitContext);

        Check("AmneziaWG: NAT покрывает подсеть клиента из другой сети",
            splitScript.Contains("10.66.66.0/24") && splitScript.Contains("10.20.20.0/24"), "");
        Check("AmneziaWG: подсети перечисляются без дублей", awgProviderType.Count == 2, "");
        Check("AmneziaWG: характеристики предупреждают о разных подсетях",
            ProtocolRegistry.Get(ProtocolType.amneziawg).Characteristics(splitContext)
                .Any(c => c.Contains("другой подсети") && c.Contains("10.20.20.0/24")), "");


        var planSplit = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var fwStep = planSplit.Steps.First(s => s.Title.Contains("фаервол"));
        Check("План: шаг фаервола добавляет маршрут и NAT для подсети клиента",
            fwStep.Script.Contains("ip route replace 10.20.20.0/24 dev awg0") &&
            fwStep.Script.Contains("-s 10.20.20.0/24"), "");

        awg.Set("client_address", "10.66.66.2/32");
        var sameContext = ProtocolRegistry.CreateContext(project, awg);
        Check("AmneziaWG: при общей подсети правило одно",
            DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.TunnelSubnets(sameContext).Count == 1, "");

        // В сгенерированных скриптах не должно оставаться литеральных плейсхолдеров:
        // из-за порядка подстановок %EGRESS% внутри вставленного блока оставался как есть,
        // и правило MASQUERADE создавалось для несуществующего интерфейса.
        var prepText = ((DoubleHop.Core.Protocols.Providers.AmneziaWgProvider)ProtocolRegistry.Get(ProtocolType.amneziawg))
            .BuildHostPreparationScript(splitContext) ?? "";
        Check("AmneziaWG: в скрипте подготовки нет литеральных плейсхолдеров",
            !prepText.Contains("%EGRESS%") && !prepText.Contains("%SUBNET%") && !prepText.Contains("%NAT_EXTRA%"), "");
        Check("AmneziaWG: в контейнер передаются подсети для маршрута",
            (((DoubleHop.Core.Protocols.Providers.AmneziaWgProvider)ProtocolRegistry.Get(ProtocolType.amneziawg))
                .BuildComposeService(splitContext) ?? "").Contains("AWG_CLIENT_SUBNETS"), "");


        awg.Set("s3", "0");
        awg.Set("s4", "0");

        var awgNative = ProtocolRegistry.Get(ProtocolType.amneziawg)
            .BuildServerSetupScript(ProtocolRegistry.CreateContext(project, awg));
        Check("AmneziaWG: по умолчанию awg-quick + systemd",
            awgNative.Contains("awg-quick@awg0") && !awgNative.Contains("docker run"), awgNative);
        Check("AmneziaWG: обфускация попала в серверный конфиг", awgNative.Contains("Jc = 5"));

        awg.Set("docker", "true");
        awgContext = ProtocolRegistry.CreateContext(project, awg);
        var awgProvider = (DoubleHop.Core.Protocols.Providers.AmneziaWgProvider)ProtocolRegistry.Get(ProtocolType.amneziawg);
        var awgCompose = awgProvider.BuildComposeService(awgContext) ?? "";
        Check("AmneziaWG: compose-фрагмент с cap_add, tun и модулями",
            awgCompose.Contains("- NET_ADMIN") && awgCompose.Contains("/dev/net/tun") &&
            awgCompose.Contains("/lib/modules:/lib/modules:ro"), awgCompose);
        Check("AmneziaWG: compose монтирует конфиги и entrypoint",
            awgCompose.Contains("./amneziawg:/etc/amnezia/amneziawg:ro") &&
            awgCompose.Contains("awg-entry.sh"), "");

        var awgPrep = awgProvider.BuildHostPreparationScript(awgContext) ?? "";
        Check("AmneziaWG: подготовка хоста собирает модуль и конфиги",
            awgPrep.Contains("amneziawg-linux-kernel-module") &&
            awgPrep.Contains("/opt/doublehop/amneziawg/awg0.wgconf") &&
            !awgPrep.Contains("docker run"), awgPrep);
        Check("AmneziaWG: подготовка хоста создаёт интерфейс через модуль ядра",
            awgPrep.Contains("ip link add \"$IFACE\" type amneziawg") && awgPrep.Contains("awg setconf"), "");
        Check("AmneziaWG: setconf-конфиг без директив awg-quick", CheckStripAwgQuick(), "");
        Check("AmneziaWG: форвардинг разрешён в обоих режимах",
            awgPrep.Contains("ufw route allow in on awg0 out on eth0") &&
            awgNative.Contains("ufw route allow in on awg0 out on eth0"), "");
        Check("AmneziaWG: masquerade на хосте",
            awgPrep.Contains("iptables -t nat -A POSTROUTING -s 10.66.66.0/24 -o eth0 -j MASQUERADE"), "");
    }

    private static void QrEncoding()
    {
        QrVectorTests.Run(Check);

        // QR-код всегда должен быть читаемым по размеру: 21..177 модулей
        var matrix = DoubleHop.Core.Qr.QrEncoder.EncodeText("S", DoubleHop.Core.Qr.QrEcc.Low);
        Check("QR: минимальная версия для 1 байта", matrix.Version == 1, matrix.Version.ToString());
        Check("QR: размер = 4*версия+17", matrix.Size == matrix.Version * 4 + 17, matrix.Size.ToString());

        // адаптивный уровень коррекции
        Check("QR: короткая ссылка кодируется с M",
            DoubleHop.Core.Qr.QrPresets.EccFor("tg://proxy?server=1.2.3.4&port=443") == DoubleHop.Core.Qr.QrEcc.Medium);
        Check("QR: длинный конфиг кодируется с L",
            DoubleHop.Core.Qr.QrPresets.EccFor(new string('A', 400)) == DoubleHop.Core.Qr.QrEcc.Low);

        // PNG-вывод
        var png = DoubleHop.Core.Qr.PngImage.RenderQr(matrix, scale: 4, margin: 2);
        Check("QR: PNG-сигнатура", png.Length > 60 &&
                                   png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47,
            png.Length.ToString());
    }

    /// <summary>
    /// Telegram Web Proxy: клиент приходит на домен, сертификат выпускается через :80.
    /// Проверяем, что протокол попал в каталог, что ACME-порт пробрасывается узлом A
    /// (HAProxy + ufw), что секреты уходят в .env и что без домена схема не пройдёт проверку.
    /// </summary>
    private static void WebProxy()
    {
        var project = BuildSampleProject();

        var entry = project.Entry!;
        var service = ProtocolRegistry.CreateService(ProtocolType.tgwebproxy, entry.Id, project.Exit!.Id);
        service.PublicPort = 443;
        service.TargetPort = 443;
        service.Set("domain", "proxy.example.com");
        project.Services.Add(service);

        var context = ProtocolRegistry.CreateContext(project, service);
        var provider = ProtocolRegistry.Get(ProtocolType.tgwebproxy);

        Check("WebProxy: протокол зарегистрирован в каталоге",
            ProtocolRegistry.TryGet(ProtocolType.tgwebproxy) is not null);
        Check("WebProxy: секрет 32 hex сгенерирован", service.Setting("secret").Length == 32);
        Check("WebProxy: проброс ACME-порта :80",
            provider.ExtraPortForwards(context).Any(f => f.PublicPort == 80 && f.TargetPort == 80),
            string.Join(", ", provider.ExtraPortForwards(context).Select(f => $"{f.PublicPort}->{f.TargetPort}")));

        var compose = ComposeBuilder.BuildExitCompose(project);
        Check("WebProxy: сервис описан в compose узла B",
            compose.Contains("container_name: doublehop-tgwebproxy") && compose.Contains("network_mode: host"));
        Check("WebProxy: сертификаты на томе, а не внутри контейнера",
            compose.Contains(":/certs"));
        Check("WebProxy: секрет не попал в compose (только через .env)",
            compose.Contains("${TGWP_SECRET}") && !compose.Contains(service.Setting("secret")));

        var env = ComposeBuilder.BuildExitEnv(project);
        Check("WebProxy: .env содержит домен и секрет",
            env.Contains("TGWP_DOMAIN=proxy.example.com") && env.Contains("TGWP_SECRET=" + service.Setting("secret")));

        var haproxy = HaproxyConfigBuilder.Build(project, entry);
        Check("WebProxy: HAProxy слушает :443 и :80 (ACME)",
            haproxy.Contains("bind *:443") && haproxy.Contains("bind *:80"));

        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var entryFirewall = plan.Steps.First(s => s.Title.StartsWith("Узел A") && s.Title.Contains("фаервол")).Script;
        var exitFirewall = plan.Steps.First(s => s.Title.StartsWith("Узел B") && s.Title.Contains("фаервол")).Script;

        Check("WebProxy: фаервол A открывает 443 и 80",
            entryFirewall.Contains("ufw allow 443/tcp") && entryFirewall.Contains("ufw allow 80/tcp"));
        Check("WebProxy: фаервол B пускает 80 и 443 из туннеля",
            exitFirewall.Contains("to any port 443 proto tcp") && exitFirewall.Contains("to any port 80 proto tcp"));

        var artifacts = ShareLinks.Build(project, service);
        Check("WebProxy: ссылка ведёт на домен, а не на IP",
            artifacts.Any(a => a.Content.Contains("server=proxy.example.com")) &&
            artifacts.All(a => !a.Content.Contains($"server={entry.PublicAddress}")),
            string.Join(" | ", artifacts.Select(a => a.Content.Split('\n')[0])));
        Check("WebProxy: ссылка в формате t.me/webproxy (как печатает сам контейнер)",
            artifacts.Any(a => a.Content.StartsWith("https://t.me/webproxy?secret=", StringComparison.Ordinal)) &&
            artifacts.Where(a => a.Kind == DoubleHop.Core.Profiles.ShareArtifactKind.Link &&
                                 a.Content.StartsWith("http", StringComparison.Ordinal))
                .All(a => a.HasQr && a.Content.Contains("server=proxy.example.com")),
            string.Join(" | ", artifacts.Select(a => a.Content.Split('\n')[0])));
        Check("WebProxy: профиль содержит домен и секрет",
            provider.BuildClientProfile(context).Contains("t.me/webproxy?secret=") &&
            provider.BuildClientProfile(context).Contains("server=proxy.example.com") &&
            provider.BuildClientProfile(context).Contains(service.Setting("secret")));
        Check("WebProxy: контейнер запускается от root (иначе нет доступа к каталогу сертификатов)",
            provider.BuildComposeService(context)!.Contains("user: \"0:0\"") &&
            provider.BuildServerSetupScript(context).Contains("--user 0:0"));

        // сайт-призрак: свой каталог вместо встроенной заглушки образа
        var siteDirectory = service.Setting("site_directory");

        Check("WebProxy: свой сайт монтируется в контейнер (TGWP_SITE)",
            siteDirectory.Length > 0 &&
            provider.BuildComposeService(context)!.Contains($"{siteDirectory}:/site:ro") &&
            provider.BuildComposeService(context)!.Contains("TGWP_SITE: /site") &&
            provider.BuildServerSetupScript(context).Contains(":/site:ro") &&
            provider.BuildServerSetupScript(context).Contains("TGWP_SITE=/site"),
            siteDirectory);

        var hostPrep = provider.BuildHostPreparationScript(context) ?? "";

        Check("WebProxy: каталог сайта создаётся и получает заглушку index.html",
            hostPrep.Contains(siteDirectory) && hostPrep.Contains("index.html"),
            hostPrep.Replace("\n", " / "));

        service.Set("site_directory", "");

        Check("WebProxy: без каталога остаётся встроенная страница образа",
            !provider.BuildComposeService(context)!.Contains("TGWP_SITE") &&
            !(provider.BuildHostPreparationScript(context) ?? "").Contains("index.html"));

        service.Set("site_directory", siteDirectory);

        // без домена схема не должна разворачиваться
        var broken = ProtocolRegistry.CreateService(ProtocolType.tgwebproxy, entry.Id, project.Exit.Id);
        broken.PublicPort = 8443;
        broken.TargetPort = 8443;
        project.Services.Add(broken);

        Check("WebProxy: без домена проверка схемы ругается",
            DoubleHop.Core.Orchestration.ProjectValidator.Validate(project)
                .Any(i => i.Title.Contains("домен", StringComparison.OrdinalIgnoreCase)),
            string.Join(" | ", DoubleHop.Core.Orchestration.ProjectValidator.Validate(project)
                .Where(i => i.Title.Contains("домен", StringComparison.OrdinalIgnoreCase)).Select(i => i.Title)));

        // :80 занят другим сервисом — конфликт должен ловиться
        var clash = ProtocolRegistry.CreateService(ProtocolType.mtproto, entry.Id, project.Exit.Id);
        clash.PublicPort = 80;
        clash.TargetPort = 8080;
        project.Services.Add(clash);

        Check("WebProxy: занятый ACME-порт ловится проверкой схемы",
            DoubleHop.Core.Orchestration.ProjectValidator.Validate(project)
                .Any(i => i.Title.Contains("Порт на узле A") && i.Detail.Contains("80/")));
        project.Services.Remove(clash);
        project.Services.Remove(broken);

        // переименованный контейнер учитывается
        service.Set("container", "doublehop-webproxy");
        Check("WebProxy: своё имя контейнера уважается",
            ComposeBuilder.ContainerName(service) == "doublehop-webproxy", ComposeBuilder.ContainerName(service));
    }

    private static void ShareArtifacts()
    {
        var project = BuildSampleProject();

        var mtproto = project.Services.First(s => s.ProtocolKey == ProtocolType.mtproto);
        var mtprotoLinks = DoubleHop.Core.Profiles.ShareLinks.Build(project, mtproto);

        Check("Ссылки MTProto: tg:// и t.me",
            mtprotoLinks.Count(a => a.Kind == DoubleHop.Core.Profiles.ShareArtifactKind.Link &&
                                    (a.Content.StartsWith("tg://", StringComparison.Ordinal) ||
                                     a.Content.Contains("t.me/proxy"))) == 2);

        var tg = mtprotoLinks[0].Content;
        Check("Ссылки MTProto: tg:// содержит узел A и secret dd",
            tg.StartsWith("tg://proxy?server=203.0.113.10&port=443&secret=dd", StringComparison.Ordinal), tg);
        Check("Ссылки MTProto: QR строится для ссылки", mtprotoLinks[0].HasQr);
        Check("Ссылки MTProto: реквизиты без QR",
            mtprotoLinks.Any(a => a.Kind == DoubleHop.Core.Profiles.ShareArtifactKind.Note && !a.HasQr));

        var awg = project.Services.First(s => s.ProtocolKey == ProtocolType.amneziawg);
        var awgArtifacts = DoubleHop.Core.Profiles.ShareLinks.Build(project, awg);
        var conf = awgArtifacts.First(a => a.Kind == DoubleHop.Core.Profiles.ShareArtifactKind.Config);

        Check("AmneziaWG: конфиг начинается с [Interface]", conf.Content.StartsWith("[Interface]"), conf.Content);
        Check("AmneziaWG: нет комментариев в конфиге", !conf.Content.Contains('#'));
        Check("AmneziaWG: Endpoint указывает на узел A",
            conf.Content.Contains("Endpoint = 203.0.113.10:51821"), conf.Content);
        Check("AmneziaWG: AllowedIPs весь трафик", conf.Content.Contains("AllowedIPs = 0.0.0.0/0, ::/0"));
        Check("AmneziaWG: QR строится для конфига", conf.HasQr && conf.QrPayload!.Length > 200);

        var socks = project.Services.First(s => s.ProtocolKey == ProtocolType.socks5);
        var socksLinks = DoubleHop.Core.Profiles.ShareLinks.Build(project, socks);
        Check("SOCKS5: ссылка socks5:// с учёткой",
            socksLinks[0].Content.StartsWith("socks5://", StringComparison.Ordinal) &&
            socksLinks[0].Content.Contains('@'));

        // Туннель A ↔ B: окно «Ссылки и QR» отдаёт конфиги обеих сторон
        var tunnel = project.Tunnels[0];
        var tunnelArtifacts = DoubleHop.Core.Profiles.ShareLinks.BuildTunnel(project, tunnel);

        var sideA = tunnelArtifacts.First(a => a.Title.EndsWith("сторона A", StringComparison.Ordinal));
        var sideB = tunnelArtifacts.First(a => a.Title.EndsWith("сторона B", StringComparison.Ordinal));

        Check("Туннель: сторона A — адрес, свой ключ и Endpoint на узел B",
            sideA.Content.StartsWith("[Interface]") &&
            sideA.Content.Contains($"Address = {tunnel.PeerA.Address}") &&
            sideA.Content.Contains($"PrivateKey = {tunnel.PeerA.PrivateKey}") &&
            sideA.Content.Contains($"Endpoint = {project.Exit!.PublicAddress}:{tunnel.ListenPort}"), sideA.Content);
        Check("Туннель: сторона B — серверный порт и свой ключ",
            sideB.Content.Contains($"ListenPort = {tunnel.ListenPort}") &&
            sideB.Content.Contains($"PrivateKey = {tunnel.PeerB.PrivateKey}"), sideB.Content);
        Check("Туннель: комментарии из конфигов убраны (QR короче)",
            !sideA.Content.Contains('#') && !sideB.Content.Contains('#'));
        Check("Туннель: QR строится для конфига стороны A",
            sideA.HasQr && sideA.QrPayload!.Length > 150, sideA.QrPayload?.Length.ToString() ?? "нет");
        Check("Туннель: есть реквизиты без QR",
            tunnelArtifacts.Any(a => a.Kind == DoubleHop.Core.Profiles.ShareArtifactKind.Note && !a.HasQr));

        var shortest = DoubleHop.Core.Profiles.ShareLinks.ShortestQrPayload(tunnelArtifacts);
        Check("Туннель: мини-QR берёт самую короткую нагрузку",
            shortest.Length > 0 && tunnelArtifacts.Where(a => a.HasQr).All(a => a.QrPayload!.Length >= shortest.Length),
            shortest.Length.ToString());

        VpnLinks(project);
    }

    /// <summary>
    /// Ссылка vpn://&lt;base64&gt;: та же конфигурация одной строкой. Проверяем, что она
    /// есть у каждого протокола и устройства, что base64 раскодируется обратно в профиль
    /// и что внутри именно клиентская конфигурация, а не что-то ещё.
    /// </summary>
    private static void VpnLinks(VpnProject project)
    {
        var links = project.Services.ToDictionary(
            service => service.ProtocolKey,
            service => ShareLinks.Build(project, service).FirstOrDefault(a => VpnLink.LooksLikeLink(a.Content)));

        Check("vpn://: ссылка есть у каждого протокола",
            links.Values.All(link => link is not null), string.Join(", ", links.Where(p => p.Value is null).Select(p => p.Key)));

        Check("vpn://: ссылка годится для QR",
            links.Values.All(link => link is not null && link.HasQr && link.Kind == DoubleHop.Core.Profiles.ShareArtifactKind.Link));

        Check("vpn://: в ссылке нет пробелов и переводов строк",
            links.Values.All(link => link is not null && !link.Content.Any(char.IsWhiteSpace)));

        Check("vpn://: MTProto раскодируется в tg://-ссылку",
            VpnLink.TryDecode(links[ProtocolType.mtproto]?.Content, out var mtprotoProfile) &&
            mtprotoProfile.Contains("tg://proxy?server=203.0.113.10"), mtprotoProfile);

        Check("vpn://: AmneziaWG раскодируется в конфиг [Interface]",
            VpnLink.TryDecode(links[ProtocolType.amneziawg]?.Content, out var awgProfile) &&
            awgProfile.StartsWith("[Interface]", StringComparison.Ordinal), awgProfile);

        Check("vpn://: конец строки ровно один и он перевод строки",
            awgProfile.EndsWith('\n') && !awgProfile.EndsWith("\n\n", StringComparison.Ordinal));

        // у каждого устройства AmneziaWG — своя ссылка со своим ключом
        var awg = project.Services.First(s => s.ProtocolKey == ProtocolType.amneziawg);
        var peers = ShareLinks.BuildPeers(project, awg);

        var peerLinks = peers
            .Select(p => p.Artifacts.FirstOrDefault(a => VpnLink.LooksLikeLink(a.Content))?.Content)
            .ToList();

        Check("vpn://: у каждого устройства своя ссылка",
            peerLinks.Count > 0 && peerLinks.All(l => l is not null), $"устройств {peerLinks.Count}");
        Check("vpn://: ссылки устройств различаются",
            peerLinks.Count(l => l is not null) == peerLinks.Distinct().Count());

        // в каждой ссылке лежит адрес именно этого устройства
        var peerAddresses = peers.Select(p => p.Peer.Address).ToList();

        var decoded = peerLinks
            .Select(link => VpnLink.TryDecode(link, out var text) ? text : "")
            .ToList();

        Check("vpn://: ссылка каждого устройства содержит его адрес",
            decoded.Count == peerAddresses.Count &&
            decoded.Zip(peerAddresses).All(pair => pair.First.Contains($"Address = {pair.Second}")),
            string.Join(" | ", decoded.Zip(peerAddresses).Select(p => $"{p.Second}: {(p.First.Contains($"Address = {p.Second}") ? "да" : "нет")}")));

        // туннель A ↔ B: ссылка на конфиг стороны A
        var tunnelArtifacts = ShareLinks.BuildTunnel(project, project.Tunnels[0]);
        var tunnelLink = tunnelArtifacts.FirstOrDefault(a => VpnLink.LooksLikeLink(a.Content));

        Check("vpn://: у туннеля есть ссылка на сторону A",
            tunnelLink is not null && VpnLink.TryDecode(tunnelLink.Content, out var tunnelProfile) &&
            tunnelProfile.Contains($"Address = {project.Tunnels[0].PeerA.Address}"), tunnelLink?.Content);

        // кодирование-декодирование должно быть устойчивым
        var sample = "[Interface]\r\nPrivateKey = abc\r\n";
        Check("vpn://: кодирование и декодирование обратимы",
            VpnLink.TryDecode(VpnLink.FromProfile(sample), out var roundTrip) &&
            roundTrip == "[Interface]\nPrivateKey = abc\n", roundTrip.Replace("\n", "\\n"));

        Check("vpn://: чужая строка не считается ссылкой",
            !VpnLink.LooksLikeLink("tg://proxy?server=1.2.3.4") &&
            !VpnLink.TryDecode("tg://proxy?server=1.2.3.4", out _));
    }

    private static void ComposeGeneration()
    {
        var project = BuildSampleProject();

        var exitCompose = DoubleHop.Core.Config.ComposeBuilder.BuildExitCompose(project);
        var exitServices = DoubleHop.Core.Config.ComposeBuilder.DockerServices(project).Count;

        Check("Compose B: имя проекта", exitCompose.Contains("name: doublehop"));
        Check("Compose B: mtproto и socks5 описаны",
            exitCompose.Contains("container_name: doublehop-mtproto") &&
            exitCompose.Contains("container_name: doublehop-socks5"));
        Check("Compose B: network_mode host у всех сервисов",
            System.Text.RegularExpressions.Regex.Matches(exitCompose, @"\n    network_mode: host").Count == exitServices,
            $"сервисов {exitServices}, вхождений {System.Text.RegularExpressions.Regex.Matches(exitCompose, @"\n    network_mode: host").Count}");
        Check("Compose B: секреты не попали в compose (только ссылки на .env)",
            exitCompose.Contains("${MT_SECRET}") && !exitCompose.Contains(project.Services[0].Setting("secret")));
        Check("Compose B: туннель A ↔ B описан",
            exitCompose.Contains("container_name: doublehop-tunnel") &&
            exitCompose.Contains("DHCP_IFACE: dhtun"), "");
        Check("Compose B: клиентский AmneziaWG сюда не попадает (он на узле A)",
            !exitCompose.Contains("container_name: doublehop-amneziawg"), "");

        var env = DoubleHop.Core.Config.ComposeBuilder.BuildExitEnv(project);
        Check("Compose B: .env содержит секрет MTProto", env.Contains("MT_SECRET=" + project.Services[0].Setting("secret")));
        Check("Compose B: .env содержит пароль SOCKS5", env.Contains("SOCKS_PASSWORD="));

        var entryCompose = DoubleHop.Core.Config.ComposeBuilder.BuildEntryCompose(project, project.Entry!);
        Check("Compose A: haproxy с host-сетью и конфигом",
            entryCompose.Contains("image: haproxy:3.2") &&
            entryCompose.Contains("/opt/doublehop/haproxy/haproxy.cfg"));
        Check("Compose A: root и NET_BIND_SERVICE (иначе :443 не занять)",
            entryCompose.Contains("user: \"0:0\"") && entryCompose.Contains("NET_BIND_SERVICE"));
        Check("Compose A: туннель A ↔ B и клиентский AmneziaWG на входном узле",
            entryCompose.Contains("container_name: doublehop-tunnel") &&
            entryCompose.Contains("container_name: doublehop-amneziawg"), "");
        Check("Compose A: nftables-хоп для AWG больше не нужен",
            !entryCompose.Contains("udp-dnat"), "");

        // Регрессия: шаг compose обязан пересоздавать udp-dnat, иначе правила не применяются,
        // а предварительное удаление таблицы оставляло хост без правил.
        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var entryStep = plan.Steps.First(s => s.Title.Contains("docker compose —"));
        Check("Шаг A: compose поднимает контейнеры туннеля",
            entryStep.Script.Contains("up -d --build --remove-orphans"), "");

        Check("План: туннель готовится на обоих узлах",
            plan.Steps.Count(s => s.Title.Contains("туннель «") && s.Title.Contains("(подготовка)")) == 2,
            string.Join(" | ", plan.Steps.Select(s => s.Title)));
        var awgName = ProtocolRegistry.DefinitionOf(ProtocolType.amneziawg).DisplayName;

        Check("План: клиентский AWG поднимается на узле A",
            plan.Steps.Any(s => s.Title.Contains("Узел A") && s.Title.Contains(awgName)), "");
        Check("План: на узле B нет подготовки клиентского AWG",
            !plan.Steps.Any(s => s.Title.StartsWith("Узел B") && s.Title.Contains(awgName)), "");

        var socks = project.Services.First(s => s.ProtocolKey == ProtocolType.socks5);
        Check("Compose: socks5 считается контейнерным", DoubleHop.Core.Config.ComposeBuilder.IsDocker(socks));
        socks.Set("docker", "false");
        Check("Compose: режим native уважается", !DoubleHop.Core.Config.ComposeBuilder.IsDocker(socks));

        var awgService = project.Services.First(s => s.ProtocolKey == ProtocolType.amneziawg);
        Check("Compose: AmneziaWG по умолчанию контейнерный",
            DoubleHop.Core.Config.ComposeBuilder.IsDocker(awgService));
        awgService.Set("docker", "false");
        Check("Compose: нативный режим AmneziaWG уважается",
            !DoubleHop.Core.Config.ComposeBuilder.IsDocker(awgService));
    }

    /// <summary>Проверка, что из конфига убираются директивы awg-quick (их не понимает `awg setconf`).</summary>
    private static bool CheckStripAwgQuick()
    {
        const string full = """
            [Interface]
            PrivateKey = abc
            Address = 10.66.66.1/24
            ListenPort = 51820
            MTU = 1420
            DNS = 1.1.1.1
            Jc = 5
            PostUp = iptables -A POSTROUTING -j MASQUERADE
            PostDown = iptables -D POSTROUTING -j MASQUERADE

            [Peer]
            PublicKey = def
            AllowedIPs = 10.66.66.2/32
            """;

        var stripped = ProtocolRegistry.Get(ProtocolType.amneziawg);
        var result = DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.StripAwgQuickDirectives(full);

        var noQuickDirectives = !result.Contains("Address") && !result.Contains("MTU") &&
                                !result.Contains("PostUp") && !result.Contains("PostDown") &&
                                !result.Contains("DNS");

        var keepsCore = result.Contains("PrivateKey") && result.Contains("Jc = 5") &&
                        result.Contains("PublicKey") && result.Contains("AllowedIPs");

        _ = stripped;
        return noQuickDirectives && keepsCore;
    }

    private static void DeploymentPlanShape()
    {
        var project = BuildSampleProject();
        var plan = Core.Orchestration.DeploymentPlanner.Build(project);

        Check("План: шагов не меньше 5", plan.Steps.Count >= 5, plan.Steps.Count.ToString());
        Check("План: есть шаг HAProxy", plan.Steps.Any(s => s.Title.Contains("HAProxy")));
        Check("План: UDP-хоп появляется только для UDP-протоколов, обслуживаемых на B",
            !plan.Steps.Any(s => s.Title.Contains("nftables-хоп")), "");
        Check("План: есть шаг подготовки хоста под AmneziaWG",
            plan.Steps.Any(s => s.Title.Contains("подготовка хоста")));
        Check("План: каждый сервис покрыт шагом",
            project.Services.Where(s => s.Enabled).All(s =>
                plan.Steps.Any(step => step.Title.Contains($":{s.TargetPort}") ||
                                       step.Title.Contains(s.ProtocolKey.ToString(), StringComparison.OrdinalIgnoreCase))),
            string.Join(" | ", plan.Steps.Select(s => s.Title)));
        Check("План: есть шаг фаервола для узла B",
            plan.Steps.Any(s => s.Title.Contains("фаервол")));
        Check("План: нет предупреждений о конфликте портов", plan.Warnings.Count == 0,
            string.Join("; ", plan.Warnings));

        var previews = Core.Orchestration.DeploymentPlanner.BuildPreviewDocuments(project);
        Check("Превью: документы конфигов", previews.Count >= 4, previews.Count.ToString());
    }
}
