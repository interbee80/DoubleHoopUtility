using DoubleHop.Core.Security;

namespace DoubleHop.Core.Models;

/// <summary>
/// Пир (клиент) интерфейса AmneziaWG на узле A: у каждого свой адрес в туннеле
/// и своя пара ключей. Интерфейс один, пиров — сколько нужно.
/// </summary>
public sealed class AwgPeer
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Имя устройства или человека (для списка и имени файла профиля).</summary>
    public string Name { get; set; } = "клиент";

    public bool Enabled { get; set; } = true;

    /// <summary>Адрес пира в подсети интерфейса, например 10.20.20.2/32.</summary>
    public string Address { get; set; } = "";

    public string PrivateKey { get; set; } = "";

    /// <summary>Вычисляется из приватного ключа, руками не правится.</summary>
    public string PublicKey { get; set; } = "";

    /// <summary>Гарантирует ключи и адрес; публичный ключ всегда выводится из приватного.</summary>
    public void EnsureSecrets(string? fallbackAddress = null)
    {
        if (string.IsNullOrWhiteSpace(PrivateKey))
            PrivateKey = WireGuardKeyPair.Generate().PrivateKey;

        SyncPublicKey();

        if (string.IsNullOrWhiteSpace(Address) && !string.IsNullOrWhiteSpace(fallbackAddress))
            Address = fallbackAddress;
    }

    public void SyncPublicKey()
    {
        if (string.IsNullOrWhiteSpace(PrivateKey))
        {
            PublicKey = "";
            return;
        }

        try
        {
            PublicKey = WireGuardKeyPair.PublicFromPrivateBase64(PrivateKey.Trim());
        }
        catch
        {
            PublicKey = "";
        }
    }

    public AwgPeer Clone() => new()
    {
        Id = Guid.NewGuid(),
        Name = Name,
        Enabled = Enabled,
        Address = Address,
        PrivateKey = PrivateKey,
        PublicKey = PublicKey
    };
}
