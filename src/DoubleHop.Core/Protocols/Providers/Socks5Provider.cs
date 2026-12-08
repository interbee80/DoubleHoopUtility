using DoubleHop.Core.Models;
using DoubleHop.Core.Security;
using DoubleHop.Core.Shell;

namespace DoubleHop.Core.Protocols.Providers;

/// <summary>
/// SOCKS5 с обязательной аутентификацией.
/// По умолчанию разворачивается в Docker (go-socks5-proxy), альтернативно — нативно в 3proxy.
/// </summary>
public sealed class Socks5Provider : IProtocolProvider
{
    public const string DefaultImage = "serjs/go-socks5-proxy:latest";
    public const string DefaultContainer = "doublehop-socks5";

    public ProtocolDefinition Definition { get; } = new()
    {
        Key = ProtocolType.socks5,
        DisplayName = "SOCKS5",
        ShortName = "SOCKS5",
        Transport = ProtocolTransport.Tcp,
        DefaultTargetPort = 1080,
        DefaultPublicPort = 1080,
        Accent = "#9B8CFF",
        HopKind = "HAProxy TCP (L4)",
        Summary = "SOCKS5-прокси с логином и паролем; в Docker (go-socks5-proxy) или нативно (3proxy). Публикуется через L4-хоп HAProxy на узле A.",
        Fields = new[]
        {
            new SettingField("user", "Пользователь", SettingFieldKind.Text, IsGenerated: true),
            new SettingField("password", "Пароль", SettingFieldKind.Secret, IsGenerated: true),
            new SettingField("maxconn", "Лимит соединений (3proxy)", SettingFieldKind.Number, "512"),
            new SettingField("docker", "Развёртывание в Docker", SettingFieldKind.Boolean, "true",
                Hint: "снимите галочку, чтобы поставить 3proxy пакетом"),
            new SettingField("image", "Docker-образ", SettingFieldKind.Text, DefaultImage),
            new SettingField("container", "Имя контейнера", SettingFieldKind.Text, DefaultContainer)
        }
    };

    public void EnsureSecrets(PublishedService service)
    {
        if (string.IsNullOrWhiteSpace(service.Setting("user")))
            service.Set("user", "dh_" + SecretGen.AlphaNum(6).ToLowerInvariant());

        if (string.IsNullOrWhiteSpace(service.Setting("password")) || service.Setting("password").Length < 12)
            service.Set("password", SecretGen.AlphaNum(18));
    }

    public string BuildServerSetupScript(ProtocolContext context) =>
        context.B("docker", true) ? BuildDockerScript(context) : BuildNativeScript(context);

    private static string BuildDockerScript(ProtocolContext context)
    {
        var script = """
            set -euo pipefail

            # --- SOCKS5 (Docker) на узле B (%EXIT_NAME%) ---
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

            # --network host обязателен: при публикации через -p Docker вставляет свои
            # правила iptables в обход ufw, и порт становится доступен из интернета.
            docker run -d --name %CONTAINER% --restart unless-stopped --network host \
              -e PROXY_USER=%USER% \
              -e PROXY_PASSWORD=%PASSWORD% \
              -e PROXY_PORT=%TARGET_PORT% \
              %IMAGE%

            if command -v ufw >/dev/null 2>&1; then
              ufw allow from %ENTRY_IP% to any port %TARGET_PORT% proto tcp >/dev/null 2>&1 || true
            fi

            for _ in $(seq 1 20); do
              if ss -lnt | grep -q ":%TARGET_PORT% "; then
                echo "OK: SOCKS5 (контейнер %CONTAINER%) слушает %TARGET_PORT%"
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
            ("%CONTAINER%", SanitizeName(context.S("container"), DefaultContainer)),
            ("%IMAGE%", string.IsNullOrWhiteSpace(context.S("image")) ? DefaultImage : context.S("image")),
            ("%USER%", ShellText.Quote(context.S("user"))),
            ("%PASSWORD%", ShellText.Quote(context.S("password"))),
            ("%TARGET_PORT%", context.TargetPort.ToString()),
            ("%ENTRY_IP%", context.Entry.PublicAddress));
    }

    private static string BuildNativeScript(ProtocolContext context)
    {
        var config = $"""
            daemon
            pidfile /run/3proxy.pid
            nscache 65536
            nserver 1.1.1.1
            nserver 8.8.8.8
            timeouts 1 5 30 60 180 1800 15 60
            maxconn {context.I("maxconn", 512)}
            auth strong
            users {context.S("user")}:CL:{context.S("password")}
            allow {context.S("user")}
            socks -p{context.TargetPort} -n -a
            """;

        var script = """
            set -euo pipefail

            # --- SOCKS5 (3proxy, нативно) на узле B (%EXIT_NAME%) ---
            export DEBIAN_FRONTEND=noninteractive

            if ! command -v 3proxy >/dev/null 2>&1; then
              echo ">> установка 3proxy"
              apt-get update -y
              apt-get install -y 3proxy
            fi

            install -d -m 755 /etc/3proxy
            printf '%s\n' "@@CONFIG@@" > /etc/3proxy/3proxy.cfg
            chmod 600 /etc/3proxy/3proxy.cfg

            if systemctl list-unit-files 2>/dev/null | grep -qE '^3proxy\.service'; then
              systemctl enable 3proxy >/dev/null 2>&1 || true
              systemctl restart 3proxy
            else
              pkill -f '3proxy /etc/3proxy/3proxy.cfg' >/dev/null 2>&1 || true
              nohup 3proxy /etc/3proxy/3proxy.cfg >/var/log/3proxy.log 2>&1 &
            fi

            if command -v ufw >/dev/null 2>&1; then
              ufw allow from %ENTRY_IP% to any port %TARGET_PORT% proto tcp >/dev/null 2>&1 || true
            fi

            sleep 1
            ss -lntp | grep -q ":%TARGET_PORT% " && echo "OK: SOCKS5 слушает %TARGET_PORT%" || {
              echo "ОШИБКА: 3proxy не слушает %TARGET_PORT%" >&2
              tail -n 40 /var/log/3proxy.log 2>/dev/null >&2 || true
              exit 1
            }
            """;

        // printf принимает список аргументов, разделённых пробелами: каждый элемент — отдельная строка
        var printfPayload = string.Join(" ", config.Replace("\r\n", "\n").Split('\n')
            .Where(l => l.Length > 0)
            .Select(ShellText.Quote));

        script = script.Replace("@@CONFIG@@", printfPayload, StringComparison.Ordinal);

        return ShellText.Fill(script,
            ("%EXIT_NAME%", context.Exit.Name),
            ("%ENTRY_IP%", context.Entry.PublicAddress),
            ("%TARGET_PORT%", context.TargetPort.ToString()));
    }

    public string? BuildComposeService(ProtocolContext context) => $$"""
          # ---- SOCKS5 ----
          socks5:
            image: {{(string.IsNullOrWhiteSpace(context.S("image")) ? DefaultImage : context.S("image"))}}
            container_name: {{SanitizeName(context.S("container"), DefaultContainer)}}
            restart: unless-stopped
            network_mode: host
            environment:
              PROXY_USER: ${SOCKS_USER}
              PROXY_PASSWORD: ${SOCKS_PASSWORD}
              PROXY_PORT: ${SOCKS_PORT}
        """;

    public string? BuildHostPreparationScript(ProtocolContext context) => null;

    public string BuildClientProfile(ProtocolContext context) => $"""
        # SOCKS5 через double hop (клиент -> {context.EntryHost}:{context.PublicPort} -> {context.Exit.Name})

        socks5://{context.S("user")}:{context.S("password")}@{context.EntryHost}:{context.PublicPort}

        # Проверка:
        #   curl --socks5-hostname {context.EntryHost}:{context.PublicPort} \
        #        --proxy-user {context.S("user")}:{context.S("password")} https://api.ipify.org
        """;

    public string BuildVerificationCommand(ProtocolContext context) =>
        context.B("docker", true)
            ? $"docker inspect -f '{{{{.State.Status}}}}' {SanitizeName(context.S("container"), DefaultContainer)} 2>/dev/null; ss -lntH 'sport = :{context.TargetPort}'"
            : $"ss -lntH 'sport = :{context.TargetPort}'; pgrep -a 3proxy | head -n 3";

    public IReadOnlyList<string> Characteristics(ProtocolContext context) => new[]
    {
        "транспорт: TCP",
        $"публичный порт A: {context.PublicPort}",
        $"порт сервиса B: {context.TargetPort}",
        $"логин: {context.S("user")}",
        "аутентификация: обязательная",
        context.B("docker", true)
            ? $"docker: {SanitizeName(context.S("container"), DefaultContainer)} ({context.S("image")})"
            : $"нативно: 3proxy, лимит соединений {context.I("maxconn", 512)}"
    };

    internal static string SanitizeName(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var cleaned = new string(value.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray());
        return cleaned.Trim('-') is { Length: > 0 } result ? result : fallback;
    }
}
