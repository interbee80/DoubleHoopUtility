using System.Runtime.Serialization;

namespace DoubleHop.Core.Models;

/// <summary>Роль узла в схеме DOUBLE_HOP: A — точка входа (публичная), B — выход.</summary>
public enum NodeRole
{
    Entry = 0,
    Exit = 1
}

public enum SshAuthMethod
{
    Password = 0,
    PrivateKey = 1
}

/// <summary>Какой CLI-транспорт использовать: plink/pscp (PuTTY) или OpenSSH.</summary>
public enum SshBackend
{
    Auto = 0,
    Plink = 1,
    OpenSsh = 2
}

public enum ProtocolTransport
{
    Tcp = 0,
    Udp = 1
}

/// <summary>Состояние доступности элемента топологии.</summary>
public enum HealthState
{
    Unknown = 0,
    Online = 1,
    Degraded = 2,
    Offline = 3
}

public enum SettingFieldKind
{
    Text = 0,
    Number = 1,
    Secret = 2,
    Boolean = 3,
    Choice = 4,

    /// <summary>Приватный ключ: можно сгенерировать, если поле пустое.</summary>
    PrivateKey = 5,

    /// <summary>Публичный ключ: только чтение, вычисляется из приватного.</summary>
    PublicKey = 6
}

public enum ProtocolType
{
    [EnumMember(Value ="Telegram MTProto")]
    mtproto,
    [EnumMember(Value ="Telegram WebProxy")]
    tgwebproxy,
    [EnumMember(Value ="V-LESS")]
    vless,
    [EnumMember(Value ="Amnezia WG")]
    amneziawg,
    [EnumMember(Value ="SOCK 5")]
    socks5,
}
