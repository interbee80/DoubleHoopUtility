using System.Text.Json.Serialization;
using DoubleHop.Core.Security;

namespace DoubleHop.Core.Models;

/// <summary>Параметры SSH-доступа к узлу. Пароль хранится как DPAPI-блоб.</summary>
public sealed class SshAccess
{
    /// <summary>Адрес SSH. Если пусто — берётся PublicAddress узла.</summary>
    public string Host { get; set; } = "";

    public int Port { get; set; } = 22;

    public string User { get; set; } = "root";

    public SshAuthMethod AuthMethod { get; set; } = SshAuthMethod.Password;

    /// <summary>Путь к приватному ключу (OpenSSH/PuTTY .ppk).</summary>
    public string PrivateKeyPath { get; set; } = "";

    /// <summary>Пароль (или парольная фраза ключа), зашифрованный DPAPI.</summary>
    public ProtectedString Password { get; set; } = new();

    public SshBackend Backend { get; set; } = SshBackend.Auto;

    /// <summary>Пиннинг host key: SHA256:... полученный при первом подключении.</summary>
    public string HostKeyFingerprint { get; set; } = "";

    /// <summary>Не проверять host key (для лабораторных стендов).</summary>
    public bool AllowUnknownHostKey { get; set; }

    [JsonIgnore]
    public bool HasPassword => !Password.IsEmpty;

    public SshAccess Clone() => new()
    {
        Host = Host,
        Port = Port,
        User = User,
        AuthMethod = AuthMethod,
        PrivateKeyPath = PrivateKeyPath,
        Password = Password.Clone(),
        Backend = Backend,
        HostKeyFingerprint = HostKeyFingerprint,
        AllowUnknownHostKey = AllowUnknownHostKey
    };
}
