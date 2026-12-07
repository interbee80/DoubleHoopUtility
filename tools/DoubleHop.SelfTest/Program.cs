using DoubleHop.Core.Config;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;
using DoubleHop.Core.Security;
using DoubleHop.Core.Storage;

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
        ShareArtifacts();
        ComposeGeneration();
        ClientProfiles();
        DeploymentModes();
        DeploymentPlanShape();

        Console.WriteLine(_failed == 0 ? "\nВСЕ ПРОВЕРКИ ПРОЙДЕНЫ" : $"\nПРОВАЛЕНО ПРОВЕРОК: {_failed}");
        return _failed == 0 ? 0 : 1;
    }

    private static void Check(string name, bool condition, string? detail = null)
    {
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

        project.Services.Add(ProtocolRegistry.CreateService("mtproto", entry.Id, exit.Id));
        project.Services.Add(ProtocolRegistry.CreateService("socks5", entry.Id, exit.Id));

        var wg = ProtocolRegistry.CreateService("amneziawg", entry.Id, exit.Id);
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

        File.Delete(path);
    }

    private static void ProtocolSecrets()
    {
        var project = BuildSampleProject();
        var mtproto = project.Services.First(s => s.ProtocolKey == "mtproto");
        var socks = project.Services.First(s => s.ProtocolKey == "socks5");
        var awg = project.Services.First(s => s.ProtocolKey == "amneziawg");

        Check("MTProto: secret 32 hex", mtproto.Setting("secret").Length == 32, mtproto.Setting("secret"));
        Check("SOCKS5: логин и пароль заданы",
            socks.Setting("user").Length > 0 && socks.Setting("password").Length >= 12);
        Check("AmneziaWG: ключи сервера/клиента",
            Convert.FromBase64String(awg.Setting("server_public_key")).Length == 32 &&
            Convert.FromBase64String(awg.Setting("client_private_key")).Length == 32);
        Check("AmneziaWG: H1..H4 заданы",
            new[] { "h1", "h2", "h3", "h4" }.All(k => awg.Setting(k).Length > 0));
    }

    private static void HaproxyGeneration()
    {
        var project = BuildSampleProject();
        var entry = project.Entry!;
        var config = HaproxyConfigBuilder.Build(project, entry);

        Check("HAProxy: содержится frontend для MTProto", config.Contains("frontend fe_mtproto_443"));
        Check("HAProxy: содержится frontend для SOCKS5", config.Contains("frontend fe_socks5_1080"));
        Check("HAProxy: UDP-протокол не попал в haproxy", !config.Contains("amneziawg"));
        Check("HAProxy: бэкенд указывает на приватный адрес B", config.Contains("10.8.0.2:443"));
        Check("HAProxy: health-check включён", config.Contains("check inter 5s"));
        Check("HAProxy: секретов в конфиге нет", !config.Contains(project.Services[0].Setting("secret")));
    }

    private static void UdpNatGeneration()
    {
        var project = BuildSampleProject();
        var entry = project.Entry!;
        var rules = UdpRelayBuilder.Build(project, entry);

        Check("nftables: правила сгенерированы", rules is not null);
        Check("nftables: DNAT на B", rules?.Contains("udp dport 51821 counter dnat to 10.8.0.2:51821") == true, rules);
        Check("nftables: masquerade обратного трафика",
            rules?.Contains("ip daddr 10.8.0.2 udp dport 51821 counter masquerade") == true);
    }

    private static void ClientProfiles()
    {
        var project = BuildSampleProject();

        var mtproto = project.Services.First(s => s.ProtocolKey == "mtproto");
        var mtprotoProfile = ProtocolRegistry.Get("mtproto")
            .BuildClientProfile(ProtocolRegistry.CreateContext(project, mtproto));
        Check("Профиль MTProto: tg:// ссылка на узел A",
            mtprotoProfile.Contains("tg://proxy?server=203.0.113.10&port=443&secret=dd"));

        var socks = project.Services.First(s => s.ProtocolKey == "socks5");
        var socksProfile = ProtocolRegistry.Get("socks5")
            .BuildClientProfile(ProtocolRegistry.CreateContext(project, socks));
        Check("Профиль SOCKS5: socks5:// с учёткой",
            socksProfile.Contains($"socks5://{socks.Setting("user")}:"));

        var awg = project.Services.First(s => s.ProtocolKey == "amneziawg");
        var awgProfile = ProtocolRegistry.Get("amneziawg")
            .BuildClientProfile(ProtocolRegistry.CreateContext(project, awg));
        Check("Профиль AmneziaWG: Endpoint указывает на A",
            awgProfile.Contains("Endpoint = 203.0.113.10:51821"), awgProfile);
        Check("Профиль AmneziaWG: обфускация в конфиге", awgProfile.Contains("Jc = 5"));
    }

    private static void DeploymentModes()
    {
        var project = BuildSampleProject();

        var mtproto = project.Services.First(s => s.ProtocolKey == "mtproto");
        var mtprotoScript = ProtocolRegistry.Get("mtproto")
            .BuildServerSetupScript(ProtocolRegistry.CreateContext(project, mtproto));
        Check("MTProto: docker run с параметризованным образом",
            mtprotoScript.Contains("docker run") && mtprotoScript.Contains("telegrammessenger/proxy:latest"));
        Check("MTProto: имя контейнера из настроек",
            mtprotoScript.Contains("--name doublehop-mtproto"), "container setting");

        var socks = project.Services.First(s => s.ProtocolKey == "socks5");
        var socksDocker = ProtocolRegistry.Get("socks5")
            .BuildServerSetupScript(ProtocolRegistry.CreateContext(project, socks));
        Check("SOCKS5: по умолчанию Docker-образ", socksDocker.Contains("serjs/go-socks5-proxy:latest"), socksDocker);
        Check("SOCKS5: учётка передана в контейнер",
            socksDocker.Contains("-e PROXY_USER='") && socksDocker.Contains("-e PROXY_PASSWORD='"));

        socks.Set("docker", "false");
        var socksNative = ProtocolRegistry.Get("socks5")
            .BuildServerSetupScript(ProtocolRegistry.CreateContext(project, socks));
        Check("SOCKS5: переключение на 3proxy", socksNative.Contains("3proxy") && !socksNative.Contains("docker run"),
            socksNative);
        Check("SOCKS5: в нативном режиме есть конфиг с auth strong", socksNative.Contains("auth strong"));

        var awg = project.Services.First(s => s.ProtocolKey == "amneziawg");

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
        var clientWithPadding = ProtocolRegistry.Get("amneziawg").BuildClientProfile(awgContext);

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
            ProtocolRegistry.Get("amneziawg").Characteristics(awgContext)
                .Any(c => c.Contains("S3=15") && c.Contains("S4=12")), "");

        awg.Set("s3", "0");
        awg.Set("s4", "0");

        var awgNative = ProtocolRegistry.Get("amneziawg")
            .BuildServerSetupScript(ProtocolRegistry.CreateContext(project, awg));
        Check("AmneziaWG: по умолчанию awg-quick + systemd",
            awgNative.Contains("awg-quick@awg0") && !awgNative.Contains("docker run"), awgNative);
        Check("AmneziaWG: обфускация попала в серверный конфиг", awgNative.Contains("Jc = 5"));

        awg.Set("docker", "true");
        awgContext = ProtocolRegistry.CreateContext(project, awg);
        var awgProvider = (DoubleHop.Core.Protocols.Providers.AmneziaWgProvider)ProtocolRegistry.Get("amneziawg");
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

    private static void ShareArtifacts()
    {
        var project = BuildSampleProject();

        var mtproto = project.Services.First(s => s.ProtocolKey == "mtproto");
        var mtprotoLinks = DoubleHop.Core.Profiles.ShareLinks.Build(project, mtproto);

        Check("Ссылки MTProto: tg:// и t.me",
            mtprotoLinks.Count(a => a.Kind == DoubleHop.Core.Profiles.ShareArtifactKind.Link) == 2);

        var tg = mtprotoLinks[0].Content;
        Check("Ссылки MTProto: tg:// содержит узел A и secret dd",
            tg.StartsWith("tg://proxy?server=203.0.113.10&port=443&secret=dd", StringComparison.Ordinal), tg);
        Check("Ссылки MTProto: QR строится для ссылки", mtprotoLinks[0].HasQr);
        Check("Ссылки MTProto: реквизиты без QR",
            mtprotoLinks.Any(a => a.Kind == DoubleHop.Core.Profiles.ShareArtifactKind.Note && !a.HasQr));

        var awg = project.Services.First(s => s.ProtocolKey == "amneziawg");
        var awgArtifacts = DoubleHop.Core.Profiles.ShareLinks.Build(project, awg);
        var conf = awgArtifacts.First(a => a.Kind == DoubleHop.Core.Profiles.ShareArtifactKind.Config);

        Check("AmneziaWG: конфиг начинается с [Interface]", conf.Content.StartsWith("[Interface]"), conf.Content);
        Check("AmneziaWG: нет комментариев в конфиге", !conf.Content.Contains('#'));
        Check("AmneziaWG: Endpoint указывает на узел A",
            conf.Content.Contains("Endpoint = 203.0.113.10:51821"), conf.Content);
        Check("AmneziaWG: AllowedIPs весь трафик", conf.Content.Contains("AllowedIPs = 0.0.0.0/0, ::/0"));
        Check("AmneziaWG: QR строится для конфига", conf.HasQr && conf.QrPayload!.Length > 200);

        var socks = project.Services.First(s => s.ProtocolKey == "socks5");
        var socksLinks = DoubleHop.Core.Profiles.ShareLinks.Build(project, socks);
        Check("SOCKS5: ссылка socks5:// с учёткой",
            socksLinks[0].Content.StartsWith("socks5://", StringComparison.Ordinal) &&
            socksLinks[0].Content.Contains('@'));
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
        Check("Compose B: AmneziaWG тоже в compose (единый проект)",
            exitCompose.Contains("container_name: doublehop-amneziawg") &&
            exitCompose.Contains("/dev/net/tun"));

        var env = DoubleHop.Core.Config.ComposeBuilder.BuildExitEnv(project);
        Check("Compose B: .env содержит секрет MTProto", env.Contains("MT_SECRET=" + project.Services[0].Setting("secret")));
        Check("Compose B: .env содержит пароль SOCKS5", env.Contains("SOCKS_PASSWORD="));

        var entryCompose = DoubleHop.Core.Config.ComposeBuilder.BuildEntryCompose(project, project.Entry!);
        Check("Compose A: haproxy с host-сетью и конфигом",
            entryCompose.Contains("image: haproxy:3.2") &&
            entryCompose.Contains("/opt/doublehop/haproxy/haproxy.cfg"));
        Check("Compose A: root и NET_BIND_SERVICE (иначе :443 не занять)",
            entryCompose.Contains("user: \"0:0\"") && entryCompose.Contains("NET_BIND_SERVICE"));
        Check("Compose A: udp-dnat с общим volume для метки владельца",
            entryCompose.Contains("doublehop-state:/run") && entryCompose.Contains("  doublehop-state:"));
        Check("Compose A: entrypoint снимает правила только своим контейнером",
            DoubleHop.Core.Config.ComposeBuilder.NetopsEntryScript.Contains("/proc/sys/kernel/random/uuid") &&
            DoubleHop.Core.Config.ComposeBuilder.NetopsEntryScript.Contains("другой контейнер"), "");

        // Регрессия: шаг compose обязан пересоздавать udp-dnat, иначе правила не применяются,
        // а предварительное удаление таблицы оставляло хост без правил.
        var plan = DoubleHop.Core.Orchestration.DeploymentPlanner.Build(project);
        var entryStep = plan.Steps.First(s => s.Title.Contains("docker compose —"));
        Check("Шаг A: udp-dnat пересоздаётся принудительно",
            entryStep.Script.Contains("--force-recreate --no-deps udp-dnat"), entryStep.Script);
        // Порядок важен: сначала общий up, затем принудительное пересоздание udp-dnat,
        // иначе правила к текущему состоянию не применятся.
        var upIndex = entryStep.Script.IndexOf("up -d --build --remove-orphans", StringComparison.Ordinal);
        var recreateIndex = entryStep.Script.IndexOf("--force-recreate --no-deps udp-dnat", StringComparison.Ordinal);
        Check("Шаг A: пересоздание udp-dnat идёт после compose up",
            upIndex >= 0 && recreateIndex > upIndex, $"{upIndex} / {recreateIndex}");

        var socks = project.Services.First(s => s.ProtocolKey == "socks5");
        Check("Compose: socks5 считается контейнерным", DoubleHop.Core.Config.ComposeBuilder.IsDocker(socks));
        socks.Set("docker", "false");
        Check("Compose: режим native уважается", !DoubleHop.Core.Config.ComposeBuilder.IsDocker(socks));

        var awgService = project.Services.First(s => s.ProtocolKey == "amneziawg");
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

        var stripped = ProtocolRegistry.Get("amneziawg");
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
        Check("План: UDP-хоп в compose", plan.Steps.Any(s => s.Title.Contains("nftables-хоп")));
        Check("План: есть шаг подготовки хоста под AmneziaWG",
            plan.Steps.Any(s => s.Title.Contains("подготовка хоста")));
        Check("План: каждый сервис покрыт шагом",
            project.Services.Where(s => s.Enabled).All(s =>
                plan.Steps.Any(step => step.Title.Contains($":{s.TargetPort}") ||
                                       step.Title.Contains(s.ProtocolKey, StringComparison.OrdinalIgnoreCase))),
            string.Join(" | ", plan.Steps.Select(s => s.Title)));
        Check("План: есть шаг фаервола для узла B",
            plan.Steps.Any(s => s.Title.Contains("фаервол")));
        Check("План: нет предупреждений о конфликте портов", plan.Warnings.Count == 0,
            string.Join("; ", plan.Warnings));

        var previews = Core.Orchestration.DeploymentPlanner.BuildPreviewDocuments(project);
        Check("Превью: документы конфигов", previews.Count >= 4, previews.Count.ToString());
    }
}
