namespace DoubleHop.Core.Models;

/// <summary>Описание поля настройки протокола (для динамического редактора в UI).</summary>
public sealed record SettingField(
    string Key,
    string Label,
    SettingFieldKind Kind,
    string DefaultValue = "",
    bool IsGenerated = false,
    string Hint = "",
    IReadOnlyList<string>? Choices = null,
    string? DerivedFrom = null)
{
    /// <summary>Поле вычисляется из другого (публичный ключ из приватного) — руками не правится.</summary>
    public bool IsDerived => !string.IsNullOrWhiteSpace(DerivedFrom);

    public bool IsReadOnly => Kind == SettingFieldKind.PublicKey;
}

/// <summary>Статическое описание протокола в каталоге.</summary>
public sealed record ProtocolDefinition
{
    public required ProtocolType Key { get; init; }
    public required string DisplayName { get; init; }
    public required string ShortName { get; init; }
    public required ProtocolTransport Transport { get; init; }
    public required int DefaultTargetPort { get; init; }
    public required int DefaultPublicPort { get; init; }

    /// <summary>Акцентный цвет на карте (hex).</summary>
    public required string Accent { get; init; }

    public required string Summary { get; init; }

    /// <summary>Короткая пометка о том, как устроен хоп (для карты).</summary>
    public required string HopKind { get; init; }

    public IReadOnlyList<SettingField> Fields { get; init; } = Array.Empty<SettingField>();

    /// <summary>Разворачивать ли протокол в Docker по умолчанию (иначе — нативно).</summary>
    public bool DockerByDefault { get; init; } = true;

    /// <summary>
    /// Управляется ли контейнер общим docker-compose узла.
    /// false — протокол сам создаёт контейнер (нужны cap_add, entrypoint, монтирование модулей).
    /// </summary>
    public bool ComposeManaged { get; init; } = true;

    public bool IsUdp => Transport == ProtocolTransport.Udp;
}

/// <summary>Контекст генерации конфигов: проект + конкретный сервис + узлы A/B.</summary>
public sealed class ProtocolContext
{
    public required VpnProject Project { get; init; }
    public required PublishedService Service { get; init; }
    public required VpsNode Entry { get; init; }
    public required VpsNode Exit { get; init; }
    public required ProtocolDefinition Definition { get; init; }

    /// <summary>Адрес, куда подключается клиент.</summary>
    public string EntryHost => Entry.PublicAddress;

    /// <summary>
    /// Адрес B, куда узел A пересылает трафик. При включённом туннеле A↔B это адрес
    /// стороны B внутри туннеля, иначе — публичный адрес узла B.
    /// </summary>
    public string ExitHost =>
        Tunnel is { Enabled: true } tunnel
            ? DoubleHop.Core.Protocols.Providers.TunnelMath.Host(tunnel.PeerB.Address)
            : Exit.HopAddress;

    /// <summary>Туннель, через который идёт этот протокол.</summary>
    public TunnelConfig? Tunnel =>
        Project.FindTunnel(Service.TunnelId) is { } tunnel && tunnel.Enabled ? tunnel : null;

    public int PublicPort => Service.PublicPort;

    public int TargetPort => Service.TargetPort;

    public string S(string key)
    {
        if (Service.Settings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            return value;

        return Definition.Fields.FirstOrDefault(f => f.Key == key)?.DefaultValue ?? "";
    }

    public int I(string key, int fallback) =>
        int.TryParse(S(key), out var value) ? value : fallback;

    public bool B(string key, bool fallback) =>
        bool.TryParse(S(key), out var value) ? value : fallback;
}
