using DoubleHop.Core.Config;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;
using DoubleHop.Core.Protocols.Providers;

namespace DoubleHop.Core.Profiles;

/// <summary>
/// Формирует то, что отдаётся клиенту: ссылки для Telegram, готовый конфиг AmneziaWG,
/// строку подключения SOCKS5. Каждый артефакт можно превратить в QR-код.
/// </summary>
public static class ShareLinks
{
    public static IReadOnlyList<ShareArtifact> Build(VpnProject project, PublishedService service)
    {
        var provider = ProtocolRegistry.TryGet(service.ProtocolKey);
        if (provider is null)
            return Array.Empty<ShareArtifact>();

        var context = ProtocolRegistry.CreateContext(project, service);

        var artifacts = service.ProtocolKey switch
        {
            ProtocolType.mtproto => MtProto(context),
            ProtocolType.tgwebproxy => TgWebProxy(context),
            ProtocolType.vless => Vless(context),
            ProtocolType.amneziawg => AmneziaWg(context),
            ProtocolType.socks5 => Socks5(context),
            _ => Fallback(context, provider)
        };

        // та же конфигурация одной строкой: vpn://<base64 профиля>
        artifacts.Add(VpnLinkArtifact(provider.Definition.ShortName,
            StripComments(provider.BuildClientProfile(context))));

        return artifacts;
    }

    /// <summary>
    /// Артефакты AmneziaWG по пирам: у каждого устройства свой конфиг и свои реквизиты.
    /// Возвращает пары «пир → артефакты», чтобы UI и CLI могли выгрузить QR на каждого.
    /// </summary>
    public static IReadOnlyList<(AwgPeer Peer, IReadOnlyList<ShareArtifact> Artifacts)> BuildPeers(
        VpnProject project, PublishedService service)
    {
        if (service.ProtocolKey != ProtocolType.amneziawg)
            return Array.Empty<(AwgPeer, IReadOnlyList<ShareArtifact>)>();

        var provider = ProtocolRegistry.Get(service.ProtocolKey);
        var context = ProtocolRegistry.CreateContext(project, service);
        var awg = (AmneziaWgProvider)provider;

        return awg.ActivePeersList(service)
            .Select(peer => (peer, (IReadOnlyList<ShareArtifact>)PeerArtifacts(context, awg, peer)))
            .ToList();
    }

    private static List<ShareArtifact> PeerArtifacts(
        ProtocolContext context, AmneziaWgProvider provider, AwgPeer peer)
    {
        var conf = StripComments(provider.BuildClientProfile(context, peer));

        var details = $"""
            Пир:      {peer.Name}
            Endpoint: {context.EntryHost}:{context.PublicPort}
            Address:  {peer.Address}
            MTU:      {context.I("mtu", 1420)}
            DNS:      {context.S("dns")}
            Jc/S1/S2: {context.I("jc", 5)}/{context.I("s1", 30)}/{context.I("s2", 50)}
            H1..H4:   {context.S("h1")}, {context.S("h2")}, {context.S("h3")}, {context.S("h4")}
            PublicKey сервера: {context.S("server_public_key")}
            """;

        return new List<ShareArtifact>
        {
            new($"AmneziaWG · {peer.Name}", ShareArtifactKind.Config, conf,
                $"Профиль устройства «{peer.Name}». Импорт в AmneziaWG файлом или по QR."),
            VpnLinkArtifact($"AmneziaWG · {peer.Name}", conf),
            new($"AmneziaWG · {peer.Name}: реквизиты", ShareArtifactKind.Note, details,
                "Параметры для ручного ввода.")
        };
    }

    /// <summary>
    /// Артефакт со ссылкой <c>vpn://&lt;base64&gt;</c>: тот же профиль одной строкой.
    /// Нужен, чтобы отдать конфигурацию текстом — в мессенджер, в буфер обмена или QR-кодом.
    /// </summary>
    private static ShareArtifact VpnLinkArtifact(string title, string profile) => new(
        $"{title}: ссылка vpn://",
        ShareArtifactKind.Link,
        Core.Profiles.VpnLink.FromProfile(profile),
        "Та же конфигурация, закодированная в base64: одна строка вместо файла. " +
        "Внутри — обычный текстовый профиль (раскодировать: base64 -d), поэтому ссылка " +
        "годится и для QR, и для пересылки в мессенджере.");

    public static IReadOnlyList<ShareArtifact> BuildAll(VpnProject project) =>
        project.Services
            .Where(s => s.Enabled)
            .SelectMany(s => Build(project, s))
            .ToList();

    /// <summary>
    /// Артефакты туннеля A ↔ B: конфиги обеих сторон и реквизиты. Туннель не отдают
    /// клиенту — им пользуются утилиты и админ, чтобы поднять или сверить сторону
    /// вручную (импорт в AmneziaWG файлом либо по QR).
    /// </summary>
    public static IReadOnlyList<ShareArtifact> BuildTunnel(VpnProject project, TunnelConfig tunnel)
    {
        var name = string.IsNullOrWhiteSpace(tunnel.Name) ? "Туннель" : tunnel.Name;
        var iface = TunnelBuilder.InterfaceOf(tunnel);

        var entry = StripComments(TunnelBuilder.EntryConfig(project, tunnel));
        var exit = StripComments(TunnelBuilder.ExitConfig(project, tunnel));

        var details = $"""
            Туннель:  {name} ({iface})
            Порт на B: {tunnel.ListenPort}
            Адрес A:  {tunnel.PeerA.Address}
            Адрес B:  {tunnel.PeerB.Address}
            Подсеть:  {TunnelMath.Subnet(tunnel.PeerB.Address)}
            MTU:      {tunnel.Mtu}
            Jc/S1/S2: {tunnel.Jc}/{tunnel.S1}/{tunnel.S2}
            Публичный ключ A: {tunnel.PeerA.PublicKey}
            Публичный ключ B: {tunnel.PeerB.PublicKey}
            """;

        return new List<ShareArtifact>
        {
            new($"{name} · сторона A", ShareArtifactKind.Config, entry,
                "Узел A — клиент туннеля. Развёртывание ставит этот же конфиг само; файл нужен " +
                "для ручного подъёма стороны A или сверки с сервером."),
            VpnLinkArtifact($"{name} · сторона A", entry),
            new($"{name} · сторона B", ShareArtifactKind.Config, exit,
                "Узел B — сервер туннеля: слушает порт и ждёт узел A."),
            new($"{name}: реквизиты", ShareArtifactKind.Note, details,
                "Параметры туннеля для ручной сверки: адреса, подсеть, порт и публичные ключи.")
        };
    }

    /// <summary>
    /// Самая короткая полезная нагрузка QR среди артефактов — её кодирует мини-иконка
    /// в списке схемы: чем короче ссылка, тем крупнее получаются модули рисунка.
    /// </summary>
    public static string ShortestQrPayload(IEnumerable<ShareArtifact> artifacts) =>
        artifacts
            .Where(a => a.HasQr)
            .Select(a => a.QrPayload!)
            .OrderBy(p => p.Length)
            .FirstOrDefault() ?? "";

    private static List<ShareArtifact> MtProto(ProtocolContext context)
    {
        var secret = context.S("secret");
        var secretArg = context.B("fake_tls", true) ? "dd" + secret : secret;
        var host = context.EntryHost;
        var port = context.PublicPort;

        var tg = $"tg://proxy?server={host}&port={port}&secret={secretArg}";
        var web = $"https://t.me/proxy?server={host}&port={port}&secret={secretArg}";

        return new List<ShareArtifact>
        {
            new("MTProto (tg://)", ShareArtifactKind.Link, tg,
                "Открывается в Telegram: сканируйте QR телефоном или отправьте ссылку в чат «Избранное»."),
            new("MTProto (t.me)", ShareArtifactKind.Link, web,
                "Веб-ссылка на тот же прокси — удобно пересылать."),
            new("MTProto: реквизиты", ShareArtifactKind.Note,
                $"Сервер: {host}\nПорт: {port}\nСекрет: {secretArg}",
                "Для ручного ввода в Telegram Desktop.")
        };
    }

    /// <summary>
    /// Telegram Web Proxy подключается по домену (на него выпускается сертификат),
    /// поэтому в ссылках стоит домен, а не IP узла A.
    /// </summary>
    private static List<ShareArtifact> TgWebProxy(ProtocolContext context)
    {
        var host = DoubleHop.Core.Protocols.Providers.TgWebProxyProvider.ClientHost(context);
        var secret = DoubleHop.Core.Protocols.Providers.TgWebProxyProvider.SecretArg(context);
        var domain = context.S("domain").Trim();

        // ровно такую ссылку печатает сам контейнер: Telegram открывает её и настраивает
        // прокси в режиме WEB
        var link = $"https://t.me/webproxy?secret={secret}&server={host}";

        var details = $"""
            Домен:    {(domain.Length > 0 ? domain : "не задан")}
            Адрес A:  {context.Entry.PublicAddress}
            Порт:     {context.PublicPort} (плюс :80 для ACME)
            Секрет:   {secret}
            Внутри:   {context.Exit.Name}:{context.TargetPort}

            Telegram Desktop → Settings → Advanced → Connection type → Add proxy → WEB
              Web proxy hostname: {host}
              Port:               {context.PublicPort}
              Secret:             {secret}
            """;

        return new List<ShareArtifact>
        {
            new("Web Proxy (t.me)", ShareArtifactKind.Link, link,
                "Открывается в Telegram и настраивает прокси в режиме WEB. Подключение идёт " +
                "к домену, поэтому A-запись домена должна указывать на узел A."),
            new("Web Proxy: реквизиты", ShareArtifactKind.Note, details,
                "Для ручного ввода в Telegram Desktop (тип прокси — WEB).")
        };
    }

    private static List<ShareArtifact> AmneziaWg(ProtocolContext context)    {
        var conf = StripComments(context.ProviderBuildClientProfile());

        var details = $"""
            Endpoint: {context.EntryHost}:{context.PublicPort}
            Address:  {context.S("client_address")}
            MTU:      {context.I("mtu", 1420)}
            DNS:      {context.S("dns")}
            Jc/S1/S2: {context.I("jc", 5)}/{context.I("s1", 30)}/{context.I("s2", 50)}
            H1..H4:   {context.S("h1")}, {context.S("h2")}, {context.S("h3")}, {context.S("h4")}
            PublicKey сервера: {context.S("server_public_key")}
            """;

        return new List<ShareArtifact>
        {
            new("AmneziaWG", ShareArtifactKind.Config, conf,
                "Импорт в AmneziaWG / WireGuard: файл .conf или QR (сканируется как конфигурация туннеля)."),
            new("AmneziaWG: реквизиты", ShareArtifactKind.Note, details,
                "Параметры для ручного ввода: адрес, ключ сервера и обфускация.")
        };
    }

    /// <summary>Ссылка VLESS Reality: подходит для импорта в Xray/v2rayNG/Nekobox и QR.</summary>
    private static List<ShareArtifact> Vless(ProtocolContext context)
    {
        var profile = context.ProviderBuildClientProfile();
        var url = profile
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith("vless://", StringComparison.OrdinalIgnoreCase)) ?? "";

        var details = $"""
            Протокол: VLESS + Reality (Xray)
            Адрес:    {context.EntryHost}
            Порт:     {context.PublicPort}
            UUID:     {context.S("uuid")}
            SNI:      {context.S("server_names")}
            Public key: {context.S("public_key")}
            Short id: {context.S("short_id")}
            Flow:     {(string.IsNullOrWhiteSpace(context.S("flow")) ? "нет" : context.S("flow"))}
            Fingerprint: {context.S("fingerprint")}
            """;

        return new List<ShareArtifact>
        {
            new("VLESS Reality", ShareArtifactKind.Link, url,
                "Ссылка vless:// для импорта в v2rayNG, Nekobox, Xray. Сканируется как QR."),
            new("VLESS Reality: реквизиты", ShareArtifactKind.Note, details,
                "Параметры для ручного ввода в клиент.")
        };
    }
    private static List<ShareArtifact> Socks5(ProtocolContext context)
    {
        var url = $"socks5://{context.S("user")}:{context.S("password")}@{context.EntryHost}:{context.PublicPort}";

        return new List<ShareArtifact>
        {
            new("SOCKS5", ShareArtifactKind.Link, url,
                "Строка подключения с логином и паролем; подходит для браузера, Telegram и curl.")
        };
    }

    private static List<ShareArtifact> Fallback(ProtocolContext context, IProtocolProvider provider) => new()
    {
        new($"{provider.Definition.ShortName}: профиль", ShareArtifactKind.Config,
            StripComments(provider.BuildClientProfile(context)),
            "Универсальный профиль протокола.")
    };

    private static string StripComments(string text) =>
        string.Join("\n", text.Replace("\r\n", "\n").Split('\n')
            .Where(line => !line.TrimStart().StartsWith('#'))
            .Select(line => line.TrimEnd()))
            .Trim();
}

internal static class ProtocolContextExtensions
{
    /// <summary>Сырой клиентский профиль из провайдера без обращения к регистру протоколов.</summary>
    public static string ProviderBuildClientProfile(this ProtocolContext context) =>
        ProtocolRegistry.Get(context.Service.ProtocolKey).BuildClientProfile(context);
}
