using System.Text.Json.Serialization;

namespace DoubleHop.Core.Models;

/// <summary>VPS-узел схемы (A — вход, B — выход).</summary>
public sealed class VpsNode
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "node";

    public NodeRole Role { get; set; } = NodeRole.Exit;

    /// <summary>Публичный адрес (IP или DDNS): на него смотрят клиенты (A) или промежуточный узел (B).</summary>
    public string PublicAddress { get; set; } = "";

    /// <summary>Приватный/внутренний адрес (например, по WireGuard-линку A↔B). Необязателен.</summary>
    public string PrivateAddress { get; set; } = "";

    /// <summary>Внешний интерфейс для MASQUERADE, обычно eth0.</summary>
    public string PublicInterface { get; set; } = "eth0";

    public string Notes { get; set; } = "";

    public SshAccess Ssh { get; set; } = new();

    /// <summary>Адрес, по которому до узла дотягивается предыдущий хоп.</summary>
    [JsonIgnore]
    public string HopAddress => string.IsNullOrWhiteSpace(PrivateAddress) ? PublicAddress : PrivateAddress;

    [JsonIgnore]
    public string SshHost => string.IsNullOrWhiteSpace(Ssh.Host) ? PublicAddress : Ssh.Host;

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(PublicAddress) ? Name : $"{Name} · {PublicAddress}";

    public VpsNode Clone() => new()
    {
        Id = Id,
        Name = Name,
        Role = Role,
        PublicAddress = PublicAddress,
        PrivateAddress = PrivateAddress,
        PublicInterface = PublicInterface,
        Notes = Notes,
        Ssh = Ssh.Clone()
    };
}
