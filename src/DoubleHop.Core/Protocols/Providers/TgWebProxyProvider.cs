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
                Hint: "Сертификаты Let's Encrypt переживают пересоздание контейнера")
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

            docker run -d --name %CONTAINER% --restart unless-stopped --network host \
              -v %CERT_DIR%:/certs \
              -e TGWP_DOMAIN=%DOMAIN% \
              -e TGWP_SECRET=%SECRET% \
              %EMAIL_ENV%\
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

        return ShellText.Fill(script,
            ("%EXIT_NAME%", context.Exit.Name),
            ("%DOMAIN%", ShellText.Quote(context.S("domain").Trim())),
            ("%SECRET%", ShellText.Quote(context.S("secret"))),
            ("%EMAIL_ENV%", email.Length > 0 ? $"-e TGWP_EMAIL={ShellText.Quote(email)} \\\n  " : ""),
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

            tg://proxy?server={host}&port={context.PublicPort}&secret={secret}

            https://t.me/proxy?server={host}&port={context.PublicPort}&secret={secret}

            # для ручного ввода в Telegram Desktop:
            #   Server: {host}
            #   Port:   {context.PublicPort}
            #   Secret: {secret}
            """;
    }

    public string BuildVerificationCommand(ProtocolContext context) =>
        $"docker inspect -f '{{{{.State.Status}}}}' {ContainerOf(context)} 2>/dev/null; " +
        $"ss -lntH 'sport = :{context.TargetPort}'; ss -lntH 'sport = :{AcmePort}'";

    public string? BuildComposeService(ProtocolContext context) => $$"""
          # ---- {{Definition.DisplayName}} ----
          tgwebproxy:
            image: {{ImageOf(context)}}
            container_name: {{ContainerOf(context)}}
            restart: unless-stopped
            network_mode: host
            volumes:
              - {{DirectoryOf(context)}}:/certs
            environment:
              TGWP_DOMAIN: ${TGWP_DOMAIN}
              TGWP_SECRET: ${TGWP_SECRET}
              TGWP_EMAIL: ${TGWP_EMAIL}
        """;

    public string? BuildHostPreparationScript(ProtocolContext context) =>
        $"""
        # каталог сертификатов должен существовать до старта контейнера
        install -d -m 700 {ShellText.Quote(DirectoryOf(context))}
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
        $"docker: {ContainerOf(context)} ({ImageOf(context)})"
    };

    private static string Mask(string value) =>
        value.Length <= 8 ? "••••" : value[..4] + "••••" + value[^4..];
}
