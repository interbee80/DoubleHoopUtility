using System.Net;
using System.Net.Sockets;

namespace DoubleHop.Core.Protocols.Providers;

/// <summary>Мелкая арифметика по IPv4-адресам вида 10.100.0.1/24.</summary>
public static class TunnelMath
{
    /// <summary>Подсеть адреса: 10.100.0.1/24 → 10.100.0.0/24.</summary>
    public static string Subnet(string address)
    {
        var parts = address.Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[1], out var prefix))
            return address;

        if (!IPAddress.TryParse(parts[0], out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            return address;

        var bytes = ip.GetAddressBytes();

        switch (prefix)
        {
            case >= 24:
                return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.0/24";
            case >= 16:
                return $"{bytes[0]}.{bytes[1]}.0.0/16";
            case >= 8:
                return $"{bytes[0]}.0.0.0/8";
            default:
                return address;
        }
    }

    /// <summary>Адрес без маски: 10.100.0.1/24 → 10.100.0.1.</summary>
    public static string Host(string address)
    {
        var slash = address.IndexOf('/');
        return slash > 0 ? address[..slash] : address;
    }

    /// <summary>Совпадают ли адреса по подсети.</summary>
    public static bool SameSubnet(string left, string right) =>
        Subnet(left).Equals(Subnet(right), StringComparison.OrdinalIgnoreCase);
}
