using System.Text;
using DoubleHop.Core.Models;
using DoubleHop.Core.Security;
using DoubleHop.Core.Shell;

namespace DoubleHop.Core.Protocols.Providers;

/// <summary>
/// VLESS + Reality на Xray-core в Docker. Reality не требует домена и сертификата:
/// сервер притворяется настоящим сайтом (dest), а ключи выдаются заранее.
/// Трафик клиента идёт через L4-хоп HAProxy на узле A и туннель A ↔ B на узел B.
/// </summary>
public sealed class VlessRealityProvider : IProtocolProvider
{
    public ProtocolDefinition Definition { get; } = new()
    {
        Key = ProtocolType.vless,
        DisplayName = "VLESS Reality (Xray)",
        ShortName = "VLESS",
        Transport = ProtocolTransport.Tcp,
        DefaultTargetPort = 8443,
        DefaultPublicPort = 8443,
        Accent = "#A78BFA",
        HopKind = "HAProxy TCP (L4)",
        Summary = "VLESS + Reality (Xray-core) в Docker: маскировка под реальный сайт, без домена и сертификата. " +
                  "Порт по умолчанию 8443/tcp, чтобы не занимать 443 у MTProto.",
        DockerByDefault = true,
        ComposeManaged = true,
        Fields = new[]
        {
            new SettingField("uuid", "UUID пользователя", SettingFieldKind.Secret, IsGenerated: true,
                Hint: "Идентификатор клиента VLESS; генерируется автоматически"),
            new SettingField("flow", "Flow", SettingFieldKind.Text, "xtls-rprx-vision",
                Hint: "Пусто — без flow. Для Reality обычно xtls-rprx-vision"),
            new SettingField("dest", "Маскируемый сайт (dest)", SettingFieldKind.Text, "www.microsoft.com:443",
                Hint: "Куда Xray ходит за настоящим TLS-ответом: домен:443 без https://"),
            new SettingField("server_names", "SNI (serverNames)", SettingFieldKind.Text, "www.microsoft.com",
                Hint: "Домены через запятую; клиент должен использовать один из них"),
            new SettingField("short_id", "Short ID", SettingFieldKind.Secret, IsGenerated: true,
                Hint: "8 hex-символов, может быть пустым; генерируется автоматически"),
            new SettingField("private_key", "Приватный ключ Reality", SettingFieldKind.PrivateKey, IsGenerated: true,
                Hint: "X25519 в base64url; публичный ключ вычисляется из него"),
            new SettingField("public_key", "Публичный ключ Reality", SettingFieldKind.PublicKey,
                Hint: "Попадает в клиентскую ссылку как pbk"),
            new SettingField("fingerprint", "Отпечаток TLS (fp)", SettingFieldKind.Text, "chrome",
                Hint: "chrome, firefox, safari, ios, android, edge, 360, qq, random"),
            new SettingField("image", "Docker-образ", SettingFieldKind.Text, DefaultImage),
            new SettingField("container", "Имя контейнера", SettingFieldKind.Text, DefaultContainer)
        }
    };

    public const string DefaultImage = "teddysun/xray:latest";
    public const string DefaultContainer = "doublehop-vless";
    public const string Directory = "/opt/doublehop/vless";
    public const string ConfigPath = Directory + "/config.json";

    public void EnsureSecrets(PublishedService service)
    {
        if (!IsUuid(service.Setting("uuid")))
            service.Set("uuid", Guid.NewGuid().ToString());

        if (string.IsNullOrWhiteSpace(service.Setting("short_id")))
            service.Set("short_id", SecretGen.Hex(4));

        if (string.IsNullOrWhiteSpace(service.Setting("private_key")))
        {
            var privateKey = X25519.GeneratePrivateKey();
            service.Set("private_key", Base64Url(privateKey));
        }

        // публичный ключ Reality считается из приватного (X25519, base64url)
        service.Set("public_key", PublicKeyOf(service.Setting("private_key")));
    }

    /// <summary>Публичный ключ Reality в base64url (как в xray x25519).</summary>
    public static string PublicKeyOf(string privateKeyBase64Url)
    {
        try
        {
            var raw = FromBase64Url(privateKeyBase64Url);
            return raw.Length == 32 ? Base64Url(X25519.PublicFromPrivate(raw)) : "";
        }
        catch
        {
            return "";
        }
    }

    // ---------- серверный конфиг Xray ----------

    /// <summary>Конфиг Xray: один inbound VLESS + Reality, freedom на выход.</summary>
    public static string BuildConfig(ProtocolContext context)
    {
        var serverNames = context.S("server_names")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (serverNames.Length == 0)
            serverNames = new[] { "www.microsoft.com" };

        var names = string.Join(", ", serverNames.Select(n => $"\"{n}\""));
        var flow = context.S("flow");
        var flowLine = string.IsNullOrWhiteSpace(flow) ? "" : $", \"flow\": \"{flow}\"";
        var shortId = context.S("short_id");

        return $$"""
            {
              "log": { "loglevel": "warning" },
              "inbounds": [
                {
                  "listen": "0.0.0.0",
                  "port": {{context.TargetPort}},
                  "protocol": "vless",
                  "settings": {
                    "clients": [
                      { "id": "{{context.S("uuid")}}"{{flowLine}} }
                    ],
                    "decryption": "none"
                  },
                  "streamSettings": {
                    "network": "tcp",
                    "security": "reality",
                    "realitySettings": {
                      "show": false,
                      "dest": "{{context.S("dest")}}",
                      "xver": 0,
                      "serverNames": [ {{names}} ],
                      "privateKey": "{{context.S("private_key")}}",
                      "shortIds": [ "{{shortId}}" ]
                    }
                  },
                  "sniffing": { "enabled": true, "destOverride": [ "http", "tls", "quic" ] }
                }
              ],
              "outbounds": [ { "protocol": "freedom", "tag": "direct" } ]
            }
            """;
    }

    public string? BuildHostPreparationScript(ProtocolContext context)
    {
        var config = BuildConfig(context);

        return $"""
            set -euo pipefail

            echo "== {Definition.DisplayName}: конфиг Xray на узле B =="
            install -d -m 700 {Directory}
            umask 077

            {ShellText.WriteFile(ConfigPath, config)}
            chmod 600 {ConfigPath}

            echo "OK: конфиг Xray готов ({ConfigPath}, порт {context.TargetPort})"
            """;
    }

    public string? BuildComposeService(ProtocolContext context) => $$"""
          # ---- {{Definition.DisplayName}} ----
          vless:
            image: {{(string.IsNullOrWhiteSpace(context.S("image")) ? DefaultImage : context.S("image"))}}
            container_name: {{Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)}}
            restart: unless-stopped
            network_mode: host
            volumes:
              - ./vless:/etc/xray:ro
        """;

    /// <summary>Нативный режим не поддерживаем: Xray ставится контейнером.</summary>
    public string BuildServerSetupScript(ProtocolContext context) => BuildHostPreparationScript(context) ?? "";

    // ---------- клиентская часть ----------

    public string BuildClientProfile(ProtocolContext context)
    {
        var flow = context.S("flow");
        var serverName = context.S("server_names").Split(',')[0].Trim();
        var label = string.IsNullOrWhiteSpace(context.Service.Label)
            ? $"{Definition.ShortName} {context.EntryHost}"
            : context.Service.Label;

        var parameters = new List<string>
        {
            "encryption=none",
            "security=reality",
            "sni=" + serverName,
            "fp=" + (string.IsNullOrWhiteSpace(context.S("fingerprint")) ? "chrome" : context.S("fingerprint")),
            "pbk=" + context.S("public_key"),
            "type=tcp",
            "headerType=none"
        };

        if (!string.IsNullOrWhiteSpace(context.S("short_id")))
            parameters.Add("sid=" + context.S("short_id"));

        if (!string.IsNullOrWhiteSpace(flow))
            parameters.Add("flow=" + flow);

        var url = $"vless://{context.S("uuid")}@{context.EntryHost}:{context.PublicPort}?" +
                  string.Join("&", parameters) +
                  "#" + Uri.EscapeDataString(label);

        return $"""
            # VLESS Reality через double hop (клиент -> {context.EntryHost} -> {context.Exit.Name})
            {url}
            """;
    }

    public string BuildVerificationCommand(ProtocolContext context) =>
        $"docker inspect -f '{{{{.State.Status}}}}' {Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)} 2>/dev/null; " +
        $"ss -lntH 'sport = :{context.TargetPort}'";

    public IReadOnlyList<string> Characteristics(ProtocolContext context) => new[]
    {
        "транспорт: TCP (Reality, без домена и сертификата)",
        $"публичный порт A: {context.PublicPort}",
        $"порт сервиса B: {context.TargetPort}",
        $"маскировка: {context.S("dest")}",
        $"SNI: {context.S("server_names")}",
        $"flow: {(string.IsNullOrWhiteSpace(context.S("flow")) ? "нет" : context.S("flow"))}",
        $"UUID: {Mask(context.S("uuid"))}",
        $"public key: {context.S("public_key")}",
        $"short id: {(string.IsNullOrWhiteSpace(context.S("short_id")) ? "нет" : context.S("short_id"))}",
        $"docker: {Socks5Provider.SanitizeName(context.S("container"), DefaultContainer)} ({context.S("image")})"
    };

    // ---------- утилиты ----------

    private static bool IsUuid(string value) =>
        Guid.TryParse(value, out _) && value.Length >= 32;

    private static string Mask(string value) =>
        value.Length <= 12 ? "••••" : value[..8] + "••••" + value[^4..];

    /// <summary>base64url без паддинга — так Xray хранит ключи Reality.</summary>
    public static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string value)
    {
        var text = value.Trim().Replace('-', '+').Replace('_', '/');

        return Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
    }
}
