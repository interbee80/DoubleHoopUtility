using System.Text.Json.Serialization;

namespace DoubleHop.Core.Models;

/// <summary>
/// Опубликованный сервис: протокол, работающий на узле B и проброшенный через узел A.
/// </summary>
public sealed class PublishedService
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Ключ протокола из <c>ProtocolRegistry</c>: amneziawg | mtproto | socks5.</summary>
    public ProtocolType ProtocolKey { get; set; } = ProtocolType.mtproto;

    public Guid EntryNodeId { get; set; }

    public Guid ExitNodeId { get; set; }

    /// <summary>Порт, открытый на узле A (сюда подключается клиент).</summary>
    public int PublicPort { get; set; }

    /// <summary>Порт сервиса на узле B.</summary>
    public int TargetPort { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Через какой туннель A ↔ B идёт протокол (пусто — первый туннель).</summary>
    public Guid? TunnelId { get; set; }

    /// <summary>Пользовательская метка (необязательно).</summary>
    public string Label { get; set; } = "";

    /// <summary>Протокол-специфичные настройки (секреты, ключи, параметры обфускации).</summary>
    public Dictionary<string, string> Settings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Пиры интерфейса AmneziaWG (только для этого протокола): каждое устройство
    /// со своим адресом и ключами. Интерфейс один, пиров — сколько нужно.
    /// </summary>
    public List<AwgPeer> Peers { get; set; } = new();

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Label) ? ProtocolKey.ToString() : Label;

    public string Setting(string key) => Settings.TryGetValue(key, out var v) ? v : "";

    public void Set(string key, string value) => Settings[key] = value;

    public PublishedService Clone() => new()
    {
        Id = Id,
        ProtocolKey = ProtocolKey,
        EntryNodeId = EntryNodeId,
        ExitNodeId = ExitNodeId,
        PublicPort = PublicPort,
        TargetPort = TargetPort,
        Enabled = Enabled,
        Label = Label,
        Settings = new Dictionary<string, string>(Settings, StringComparer.OrdinalIgnoreCase)
    };
}
