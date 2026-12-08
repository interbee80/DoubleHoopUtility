using DoubleHop.Core.Models;
using DoubleHop.Core.Shell;

namespace DoubleHop.Core.Protocols.Providers;

/// <summary>Telegram MTProto Proxy (официальный образ telegrammessenger/proxy) в Docker.</summary>
public sealed class MtProtoProvider : IProtocolProvider
{
    public ProtocolDefinition Definition { get; } = new()
    {
        Key = ProtocolType.mtproto,
        DisplayName = "MTProto Proxy",
        ShortName = "MTProto",
        Transport = ProtocolTransport.Tcp,
        DefaultTargetPort = 443,
        DefaultPublicPort = 443,
        Accent = "#2AABEE",
        HopKind = "HAProxy TCP (L4)",
        Summary = "Telegram MTProto proxy в Docker с fake-TLS секретом; трафик идёт через L4-хоп HAProxy на узле A.",
        Fields = new[]
        {
            new SettingField("secret", "Секрет MTProto", SettingFieldKind.Secret, IsGenerated: true,
                Hint: "32 hex-символа; в ссылке используется с префиксом dd (fake-TLS)"),
            new SettingField("workers", "Воркеры", SettingFieldKind.Number, "4"),
            new SettingField("tag", "Тег прокси", SettingFieldKind.Text, "",
                Hint: "Тег от @MTProxybot, необязательно"),
            new SettingField("fake_tls", "Fake-TLS (префикс dd)", SettingFieldKind.Boolean, "true"),
            new SettingField("image", "Docker-образ", SettingFieldKind.Text, DefaultImage),
            new SettingField("container", "Имя контейнера", SettingFieldKind.Text, DefaultContainer)
        }
    };

    public const string DefaultImage = "telegrammessenger/proxy:latest";
    public const string DefaultContainer = "doublehop-mtproto";

    public void EnsureSecrets(PublishedService service)
    {
        if (string.IsNullOrWhiteSpace(service.Setting("secret")) || service.Setting("secret").Length != 32)
            service.Set("secret", Security.SecretGen.Hex(16));
    }

    public string BuildServerSetupScript(ProtocolContext context)
    {
        var script = """
            set -euo pipefail

            # --- MTProto proxy на узле B (%EXIT_NAME%) ---
            export DEBIAN_FRONTEND=noninteractive

            if ! command -v docker >/dev/null 2>&1; then
              echo ">> установка docker"
              apt-get update -y
              apt-get install -y ca-certificates curl
              curl -fsSL https://get.docker.com | sh
            fi
            systemctl enable --now docker >/dev/null 2>&1 || true

            echo ">> пересоздание контейнера %CONTAINER% (network host: чтобы работал ufw)"
            docker rm -f %CONTAINER% >/dev/null 2>&1 || true
            docker pull %IMAGE% >/dev/null 2>&1 || true

            # Без -p: с --network host порт слушает сам контейнер на хосте,
            # и правила ufw продолжают действовать (Docker их иначе обходит).
            docker run -d --name %CONTAINER% --restart unless-stopped --network host \
              -e SECRET=%SECRET% \
              -e WORKERS=%WORKERS% \
              -e TAG=%TAG% \
              %IMAGE%

            # Фаервол: пускаем только с узла A, если он известен
            if command -v ufw >/dev/null 2>&1; then
              ufw allow from %ENTRY_IP% to any port %TARGET_PORT% proto tcp >/dev/null 2>&1 || true
            fi

            for _ in $(seq 1 20); do
              if ss -lnt | grep -q ":%TARGET_PORT% "; then
                echo "OK: MTProto (контейнер %CONTAINER%) слушает %TARGET_PORT%"
                exit 0
              fi
              sleep 1
            done

            echo "ОШИБКА: порт %TARGET_PORT% не слушается" >&2
            docker logs --tail 40 %CONTAINER% >&2 || true
            exit 1
            """;

        return ShellText.Fill(script,
            ("%EXIT_NAME%", context.Exit.Name),
            ("%SECRET%", ShellText.Quote(context.S("secret"))),
            ("%WORKERS%", context.I("workers", 4).ToString()),
            ("%TAG%", ShellText.Quote(context.S("tag"))),
            ("%TARGET_PORT%", context.TargetPort.ToString()),
            ("%ENTRY_IP%", context.Entry.PublicAddress),
            ("%CONTAINER%", Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)),
            ("%IMAGE%", string.IsNullOrWhiteSpace(context.S("image")) ? DefaultImage : context.S("image")));
    }

    public string BuildClientProfile(ProtocolContext context)
    {
        var secret = context.S("secret");
        var secretArg = context.B("fake_tls", true) ? "dd" + secret : secret;

        return $"""
            # MTProto через double hop (клиент -> {context.EntryHost} -> {context.ExitHost})
            # Сервер: {context.EntryHost}:{context.PublicPort}  (внутри: {context.Exit.Name}:{context.TargetPort})

            tg://proxy?server={context.EntryHost}&port={context.PublicPort}&secret={secretArg}

            https://t.me/proxy?server={context.EntryHost}&port={context.PublicPort}&secret={secretArg}

            # для ручного ввода в Telegram Desktop:
            #   Server: {context.EntryHost}
            #   Port:   {context.PublicPort}
            #   Secret: {secretArg}
            """;
    }

    public string BuildVerificationCommand(ProtocolContext context) =>
        $"docker inspect -f '{{{{.State.Status}}}}' {Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)} 2>/dev/null; ss -lntH 'sport = :{context.TargetPort}'";

    public string? BuildComposeService(ProtocolContext context) => $$"""
          # ---- {{Definition.DisplayName}} ----
          mtproto:
            image: {{(string.IsNullOrWhiteSpace(context.S("image")) ? DefaultImage : context.S("image"))}}
            container_name: {{Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)}}
            restart: unless-stopped
            network_mode: host
            environment:
              SECRET: ${MT_SECRET}
              WORKERS: ${MT_WORKERS}
              TAG: ${MT_TAG}
        """;

    public string? BuildHostPreparationScript(ProtocolContext context) => null;

    public IReadOnlyList<string> Characteristics(ProtocolContext context) => new[]
    {
        $"транспорт: TCP",
        $"публичный порт A: {context.PublicPort}",
        $"порт сервиса B: {context.TargetPort}",
        $"secret: {(context.B("fake_tls", true) ? "dd" : "")}{Mask(context.S("secret"))}",
        $"воркеров: {context.I("workers", 4)}",
        context.S("tag") is { Length: > 0 } tag ? $"tag: {tag}" : "tag: нет",
        $"docker: {Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)} ({context.S("image")})"
    };

    private static string Mask(string value) =>
        value.Length <= 8 ? "••••" : value[..4] + "••••" + value[^4..];
}
