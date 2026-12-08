using DoubleHop.Core.Models;
using DoubleHop.Core.Shell;

namespace DoubleHop.Core.Protocols.Providers;

/// <summary>
/// Telegram Web Proxy (образ powernic/tgwebproxy): контейнер сам получает сертификат
/// Let's Encrypt на домен и принимает клиентов как обычный сайт <c>https://домен:443</c>.
///
/// Два следствия, из-за которых протокол отличается от MTProto:
/// * клиент подключается по домену, поэтому домен обязателен, а его A-запись должна
///   указывать на узел A (иначе сертификат не выпустится и клиент не войдёт);
/// * для ACME нужен входящий TCP :80 — узел A пробрасывает его в туннель
///   (<see cref="ExtraPortForwards"/>), хотя наружу сервис смотрит только по :443.
/// </summary>
public sealed class TgWebProxyProvider : IProtocolProvider
{
    public const string DefaultImage = "powernic/tgwebproxy:latest";
    public const string DefaultContainer = "doublehop-tgwebproxy";
    public const string DefaultCertDirectory = "/opt/doublehop/tgwebproxy/certs";
    public const string DefaultSiteDirectory = "/opt/doublehop/tgwebproxy/site";

    /// <summary>Порт ACME-челленджа: его обязан пробросить узел A, иначе сертификата не будет.</summary>
    public const int AcmePort = 80;

    public ProtocolDefinition Definition { get; } = new()
    {
        Key = ProtocolType.tgwebproxy,
        DisplayName = "Telegram Web Proxy",
        ShortName = "WebProxy",
        Transport = ProtocolTransport.Tcp,
        DefaultTargetPort = 443,
        DefaultPublicPort = 443,
        Accent = "#38BDF8",
        HopKind = "HAProxy TCP (L4) + ACME через :80",
        Summary = "Telegram Web Proxy в Docker: домен и сертификат Let's Encrypt, клиент подключается " +
                  "как к обычному сайту https://домен. Трафик идёт через туннель A ↔ B.",
        Fields = new[]
        {
            new SettingField("domain", "Домен прокси", SettingFieldKind.Text, "",
                Hint: "Например proxy.example.com. A-запись домена должна указывать на узел A — " +
                      "на этот домен выпускается сертификат Let's Encrypt"),
            new SettingField("secret", "Секрет прокси", SettingFieldKind.Secret, IsGenerated: true,
                Hint: "32 hex-символа (openssl rand -hex 16)"),
            new SettingField("secret_mode", "Префикс секрета в ссылке", SettingFieldKind.Text, "plain",
                Hint: "plain — как есть, dd — fake-TLS, ee — рандомизация TLS. Должно совпадать с тем, " +
                      "что ждёт клиент"),
            new SettingField("acme_email", "E-mail для Let's Encrypt", SettingFieldKind.Text, "",
                Hint: "Необязательно: контакт для писем об истечении сертификата"),
            new SettingField("image", "Docker-образ", SettingFieldKind.Text, DefaultImage),
            new SettingField("container", "Имя контейнера", SettingFieldKind.Text, DefaultContainer),
            new SettingField("cert_directory", "Каталог сертификатов на узле B", SettingFieldKind.Text,
                DefaultCertDirectory,
                Hint: "Сертификаты Let's Encrypt переживают пересоздание контейнера"),
            new SettingField("site_directory", "Каталог сайта-призрака на узле B", SettingFieldKind.Text,
                DefaultSiteDirectory,
                Hint: "Прокси отдаёт как обычный сайт содержимое этого каталога (index.html и файлы). " +
                      "Пусто — встроенная страница-заглушка образа «Service status»")
        }
    };

    public void EnsureSecrets(PublishedService service)
    {
        if (string.IsNullOrWhiteSpace(service.Setting("secret")) || service.Setting("secret").Length != 32)
            service.Set("secret", Security.SecretGen.Hex(16));
    }

    /// <summary>
    /// :80 нужен только ACME: Let's Encrypt стучится в домен, домен указывает на узел A,
    /// поэтому A обязан пробрасывать этот порт на контейнер.
    /// </summary>
    public IReadOnlyList<PortForward> ExtraPortForwards(ProtocolContext context) =>
        new[] { new PortForward(AcmePort, AcmePort) };

    /// <summary>Домен, по которому подключается клиент (пусто — домен не задан).</summary>
    public static string ClientHost(ProtocolContext context)
    {
        var domain = context.S("domain").Trim();

        return domain.Length > 0 ? domain : context.EntryHost;
    }

    /// <summary>Секрет в том виде, в каком он попадает в ссылку (с префиксом, если задан).</summary>
    public static string SecretArg(ProtocolContext context)
    {
        var secret = context.S("secret");
        var mode = context.S("secret_mode").Trim().ToLowerInvariant();

        return mode is "dd" or "ee" ? mode + secret : secret;
    }

    public static string DirectoryOf(ProtocolContext context) =>
        string.IsNullOrWhiteSpace(context.S("cert_directory")) ? DefaultCertDirectory : context.S("cert_directory");

    /// <summary>
    /// Каталог сайта-призрака на узле B. Пустое значение — прокси отдаёт встроенную
    /// страницу-заглушку образа (в бинарь она вкомпилирована, файла в файловой системе нет).
    /// Читаем настройку напрямую: через <c>context.S</c> пустое значение подменилось бы
    /// значением по умолчанию, и выключить свой сайт было бы нельзя.
    /// </summary>
    public static string SiteDirectoryOf(ProtocolContext context) =>
        context.Service.Settings.TryGetValue("site_directory", out var value)
            ? (value ?? "").Trim()
            : DefaultSiteDirectory;

    public static bool HasCustomSite(ProtocolContext context) => SiteDirectoryOf(context).Length > 0;

    public static string ContainerOf(ProtocolContext context) =>
        Socks5Provider.SanitizeName(context.S("container"), DefaultContainer);

    public static string ImageOf(ProtocolContext context) =>
        string.IsNullOrWhiteSpace(context.S("image")) ? DefaultImage : context.S("image");

    public string BuildServerSetupScript(ProtocolContext context)
    {
        var script = """
            set -euo pipefail
            export DEBIAN_FRONTEND=noninteractive

            # --- Telegram Web Proxy на узле B (%EXIT_NAME%) ---
            if [ -z %DOMAIN% ]; then
              echo "ОШИБКА: не задан домен прокси — клиенту некуда подключаться, сертификат не выпустить" >&2
              exit 1
            fi

            if ! command -v docker >/dev/null 2>&1; then
              echo ">> установка docker"
              apt-get update -y
              apt-get install -y ca-certificates curl
              curl -fsSL https://get.docker.com | sh
            fi
            systemctl enable --now docker >/dev/null 2>&1 || true

            install -d -m 700 %CERT_DIR%

            echo ">> пересоздание контейнера %CONTAINER% (network host: чтобы работал ufw)"
            docker rm -f %CONTAINER% >/dev/null 2>&1 || true
            docker pull %IMAGE% >/dev/null 2>&1 || true

            # --user 0:0 обязателен: образ работает под своим пользователем (relay),
            # а каталог сертификатов принадлежит root — иначе acme/autocert не сохранит
            # сертификат, и TLS-рукопожатие падает с «internal error».
            docker run -d --name %CONTAINER% --restart unless-stopped --network host \
              --user 0:0 \
              -v %CERT_DIR%:/certs \
              -e TGWP_DOMAIN=%DOMAIN% \
              -e TGWP_SECRET=%SECRET% \
              %EMAIL_ENV%\
              %SITE_ARGS%\
              %IMAGE%

            # ACME приходит на :80 от узла A, клиенты — на :443 от узла A
            if command -v ufw >/dev/null 2>&1; then
              ufw allow from %ENTRY_IP% to any port %TARGET_PORT% proto tcp >/dev/null 2>&1 || true
              ufw allow from %ENTRY_IP% to any port 80 proto tcp >/dev/null 2>&1 || true
            fi

            for _ in $(seq 1 30); do
              if ss -lnt | grep -q ":%TARGET_PORT% "; then
                echo "OK: Web Proxy (%CONTAINER%) слушает %TARGET_PORT%, сертификат выпустится при первом обращении"
                exit 0
              fi
              sleep 1
            done

            echo "ОШИБКА: порт %TARGET_PORT% не слушается" >&2
            docker logs --tail 40 %CONTAINER% >&2 || true
            exit 1
            """;

        var email = context.S("acme_email").Trim();
        var site = SiteDirectoryOf(context);

        // сайт-призрак: каталог с index.html монтируется в контейнер, TGWP_SITE указывает на него
        var siteArgs = site.Length > 0
            ? $"-v {ShellText.Quote(site)}:/site:ro \\\n  -e TGWP_SITE=/site \\"
            : "";

        return ShellText.Fill(script,
            ("%EXIT_NAME%", context.Exit.Name),
            ("%DOMAIN%", ShellText.Quote(context.S("domain").Trim())),
            ("%SECRET%", ShellText.Quote(context.S("secret"))),
            ("%EMAIL_ENV%", email.Length > 0 ? $"-e TGWP_EMAIL={ShellText.Quote(email)} \\\n  " : ""),
            ("%SITE_ARGS%", siteArgs.Length > 0 ? siteArgs + "\n  " : ""),
            ("%CERT_DIR%", ShellText.Quote(DirectoryOf(context))),
            ("%TARGET_PORT%", context.TargetPort.ToString()),
            ("%ENTRY_IP%", context.Entry.PublicAddress),
            ("%CONTAINER%", ContainerOf(context)),
            ("%IMAGE%", ImageOf(context)));
    }

    public string BuildClientProfile(ProtocolContext context)
    {
        var host = ClientHost(context);
        var secret = SecretArg(context);

        return $"""
            # Telegram Web Proxy через двойной хоп (клиент -> {host} -> A -> туннель -> B)
            # Сервер: {host}:{context.PublicPort}  (внутри: {context.Exit.Name}:{context.TargetPort})
            # Домен должен указывать A-записью на узел A: {context.Entry.PublicAddress}

            https://t.me/webproxy?secret={secret}&server={host}

            # в Telegram Desktop: Settings -> Advanced -> Connection type -> Add proxy -> WEB
            #   Web proxy hostname: {host}
            #   Port:               {context.PublicPort}
            #   Secret:             {secret}
            """;
    }

    public string BuildVerificationCommand(ProtocolContext context) =>
        $"docker inspect -f '{{{{.State.Status}}}}' {ContainerOf(context)} 2>/dev/null; " +
        $"ss -lntH 'sport = :{context.TargetPort}'; ss -lntH 'sport = :{AcmePort}'";

    public string? BuildComposeService(ProtocolContext context)
    {
        var sb = new System.Text.StringBuilder();

        sb.AppendLine($"  # ---- {Definition.DisplayName} ----");
        sb.AppendLine("  tgwebproxy:");
        sb.AppendLine($"    image: {ImageOf(context)}");
        sb.AppendLine($"    container_name: {ContainerOf(context)}");
        sb.AppendLine("    restart: unless-stopped");
        sb.AppendLine("    network_mode: host");
        sb.AppendLine("    # образ работает под пользователем relay, а каталог сертификатов принадлежит root:");
        sb.AppendLine("    # без root acme/autocert не сохранит сертификат и TLS упадёт с «internal error»");
        sb.AppendLine("    user: \"0:0\"");
        sb.AppendLine("    volumes:");
        sb.AppendLine($"      - {DirectoryOf(context)}:/certs");

        if (HasCustomSite(context))
            sb.AppendLine($"      - {SiteDirectoryOf(context)}:/site:ro");

        sb.AppendLine("    environment:");
        sb.AppendLine("      TGWP_DOMAIN: ${TGWP_DOMAIN}");
        sb.AppendLine("      TGWP_SECRET: ${TGWP_SECRET}");
        sb.AppendLine("      TGWP_EMAIL: ${TGWP_EMAIL}");

        if (HasCustomSite(context))
            sb.AppendLine("      TGWP_SITE: /site");

        return sb.ToString().TrimEnd();
    }

    public string? BuildHostPreparationScript(ProtocolContext context)
    {
        var sb = new System.Text.StringBuilder();

        sb.AppendLine("# каталог сертификатов должен существовать до старта контейнера");
        sb.AppendLine($"install -d -m 700 {ShellText.Quote(DirectoryOf(context))}");

        var site = SiteDirectoryOf(context);

        if (site.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("# сайт-призрак: каталог с index.html монтируется в контейнер (TGWP_SITE)");
            sb.AppendLine($"install -d -m 755 {ShellText.Quote(site)}");
            sb.AppendLine($"if [ ! -f {ShellText.Quote(site)}/index.html ]; then");
            sb.AppendLine("  cat > " + ShellText.Quote(site) + "/index.html <<'HTML'");
            sb.AppendLine(PlaceholderPage(context));
            sb.AppendLine("HTML");
            sb.AppendLine("fi");

            // файлы сайта кладут руками; владелец — root, контейнер читает их как root
            sb.AppendLine($"echo \"сайт-призрак: {site} (index.html и остальные файлы)\"");
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Заготовка страницы, чтобы сайт не отдавал 404 сразу после развёртывания.</summary>
    private static string PlaceholderPage(ProtocolContext context) => $$"""
        <!doctype html>
        <html lang="ru">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1">
        <title>{{ClientHost(context)}}</title>
        <style>
        body{font:16px/1.6 system-ui,sans-serif;margin:0;min-height:100vh;display:flex;
        align-items:center;justify-content:center;background:#f7f8fa;color:#15181c}
        main{max-width:34rem;padding:2rem}
        h1{font-size:1.4rem;margin:0 0 .5rem}
        p{margin:0;color:#5b6472}
        </style>
        </head>
        <body><main>
        <h1>{{ClientHost(context)}}</h1>
        <p>Заглушка сайта-призрака. Замените index.html в каталоге сайта на содержимое,
        которое будет выглядеть правдоподобно для этого домена.</p>
        </main></body>
        </html>
        """;

    public IReadOnlyList<string> Characteristics(ProtocolContext context) => new[]
    {
        "транспорт: TCP (TLS)",
        context.S("domain").Trim() is { Length: > 0 } domain
            ? $"домен: {domain} (A-запись → {context.Entry.PublicAddress})"
            : "домен: не задан — клиент не подключится, сертификат не выпустится",
        $"публичный порт A: {context.PublicPort} (+ :{AcmePort} для ACME)",
        $"порт сервиса B: {context.TargetPort}",
        $"secret: {Mask(SecretArg(context))}",
        $"сертификаты: {DirectoryOf(context)}",
        HasCustomSite(context)
            ? $"сайт-призрак: {SiteDirectoryOf(context)} (index.html и файлы)"
            : "сайт-призрак: встроенная страница-заглушка образа «Service status»",
        $"docker: {ContainerOf(context)} ({ImageOf(context)})"
    };

    private static string Mask(string value) =>
        value.Length <= 8 ? "••••" : value[..4] + "••••" + value[^4..];
}
