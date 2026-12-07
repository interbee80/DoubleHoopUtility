using DoubleHop.Core.Security;

namespace DoubleHop.Core.Models;

/// <summary>
/// Туннель между узлом A (вход) и узлом B (выход) на AmneziaWG.
/// Параметры обфускации и MTU общие для туннеля, у каждой стороны свои ключи и адрес.
/// Через этот туннель идут все протоколы: и клиентский VPN, и MTProto.
/// </summary>
public sealed class TunnelConfig
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Имя туннеля для списка и карты.</summary>
    public string Name { get; set; } = "";

    public bool Enabled { get; set; } = true;

    /// <summary>Порт туннеля на узле B (слушает только узел A, наружу не публикуется).</summary>
    public int ListenPort { get; set; } = 51820;

    /// <summary>Имя VPN-интерфейса туннеля на обоих узлах (dhtun, dhtun2…).</summary>
    public string Interface { get; set; } = "";

    /// <summary>Публичный порт туннеля: клиентский VPN на A и туннель на B не должны совпадать.</summary>
    public int Port => ListenPort;

    public int Mtu { get; set; } = 1380;

    // --- обфускация (общая для обеих сторон) ---
    public int Jc { get; set; } = 5;
    public int Jmin { get; set; } = 10;
    public int Jmax { get; set; } = 50;
    public int S1 { get; set; } = 30;
    public int S2 { get; set; } = 50;
    public int S3 { get; set; }
    public int S4 { get; set; }

    public string H1 { get; set; } = "";
    public string H2 { get; set; } = "";
    public string H3 { get; set; } = "";
    public string H4 { get; set; } = "";

    /// <summary>Сторона A: клиент туннеля (подключается к B).</summary>
    public TunnelPeer PeerA { get; set; } = new() { Address = "10.100.0.2/24" };

    /// <summary>Сторона B: сервер туннеля.</summary>
    public TunnelPeer PeerB { get; set; } = new() { Address = "10.100.0.1/24" };

    /// <summary>Подсеть туннеля (10.100.0.0/24) — для маршрутов и NAT.</summary>
    public string Subnet => DoubleHop.Core.Protocols.Providers.TunnelMath.Subnet(PeerB.Address);

    public string PeerBHost => DoubleHop.Core.Protocols.Providers.TunnelMath.Host(PeerB.Address);

    /// <summary>Гарантирует ключи и H-значения; публичные части выводятся из приватных.</summary>
    public void EnsureSecrets()
    {
        if (string.IsNullOrWhiteSpace(PeerA.PrivateKey))
            PeerA.PrivateKey = WireGuardKeyPair.Generate().PrivateKey;

        if (string.IsNullOrWhiteSpace(PeerB.PrivateKey))
            PeerB.PrivateKey = WireGuardKeyPair.Generate().PrivateKey;

        SyncPublicKeys();

        if (string.IsNullOrWhiteSpace(H1)) H1 = SecretGen.Range(5, 2_147_483_647).ToString();
        if (string.IsNullOrWhiteSpace(H2)) H2 = SecretGen.Range(5, 2_147_483_647).ToString();
        if (string.IsNullOrWhiteSpace(H3)) H3 = SecretGen.Range(5, 2_147_483_647).ToString();
        if (string.IsNullOrWhiteSpace(H4)) H4 = SecretGen.Range(5, 2_147_483_647).ToString();

        Normalize();
    }

    /// <summary>Публичные ключи всегда считаются из приватных.</summary>
    public void SyncPublicKeys()
    {
        PeerA.PublicKey = PublicOf(PeerA.PrivateKey);
        PeerB.PublicKey = PublicOf(PeerB.PrivateKey);
    }

    private static string PublicOf(string privateKey)
    {
        if (string.IsNullOrWhiteSpace(privateKey)) return "";

        try
        {
            return WireGuardKeyPair.PublicFromPrivateBase64(privateKey.Trim());
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Приводит параметры к допустимым значениям (иначе setconf отвергнет конфиг).</summary>
    public void Normalize()
    {
        Mtu = Math.Clamp(Mtu, 576, 1500);
        ListenPort = ListenPort is > 0 and < 65536 ? ListenPort : 51820;

        Jc = Math.Clamp(Jc, 0, 128);
        Jmin = Math.Clamp(Jmin, 0, 1280);
        Jmax = Math.Clamp(Math.Max(Jmax, Jmin), 0, 1280);

        S1 = Math.Clamp(S1, 0, 1280);
        S2 = Math.Clamp(S2, 0, 1280);
        S3 = Math.Clamp(S3, 0, 1280);
        S4 = Math.Clamp(S4, 0, 1280);
    }

    public TunnelConfig Clone() => new()
    {
        Id = Guid.NewGuid(),
        Name = Name,
        Interface = Interface,
        Enabled = Enabled,
        ListenPort = ListenPort,
        Mtu = Mtu,
        Jc = Jc,
        Jmin = Jmin,
        Jmax = Jmax,
        S1 = S1,
        S2 = S2,
        S3 = S3,
        S4 = S4,
        H1 = H1,
        H2 = H2,
        H3 = H3,
        H4 = H4,
        PeerA = PeerA.Clone(),
        PeerB = PeerB.Clone()
    };
}

/// <summary>Сторона туннеля: адрес в туннельной сети и ключи.</summary>
public sealed class TunnelPeer
{
    public string Address { get; set; } = "";
    public string PrivateKey { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string Name { get; set; } = "";

    public TunnelPeer Clone() => new()
    {
        Address = Address,
        PrivateKey = PrivateKey,
        PublicKey = PublicKey,
        Name = Name
    };
}
