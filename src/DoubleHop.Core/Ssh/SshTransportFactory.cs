using DoubleHop.Core.Models;

namespace DoubleHop.Core.Ssh;

/// <summary>Выбор транспорта под параметры узла с фолбэком на доступный CLI.</summary>
public static class SshTransportFactory
{
    public static ISshTransport Create(VpsNode node)
    {
        var requested = node.Ssh.Backend;

        if (requested == SshBackend.Plink)
            return Prefer(new PlinkTransport(), new OpenSshTransport());

        if (requested == SshBackend.OpenSsh)
            return Prefer(new OpenSshTransport(), new PlinkTransport());

        // Auto:
        // 1) если есть ключ — он главнее сохранённого пароля
        //    (после «Установить ключ» пароль остаётся в проекте для отката);
        // 2) .ppk читает только PuTTY, OpenSSH-ключи — ssh.exe;
        // 3) иначе вход по паролю умеет только plink.
        var keyPath = SshKeyResolver.Resolve(node);
        if (keyPath is not null)
        {
            return keyPath.EndsWith(".ppk", StringComparison.OrdinalIgnoreCase)
                ? Prefer(new PlinkTransport(), new OpenSshTransport())
                : Prefer(new OpenSshTransport(), new PlinkTransport());
        }

        if (node.Ssh.AuthMethod == SshAuthMethod.Password || node.Ssh.HasPassword)
            return Prefer(new PlinkTransport(), new OpenSshTransport());

        return Prefer(new OpenSshTransport(), new PlinkTransport());
    }

    private static ISshTransport Prefer(ISshTransport primary, ISshTransport fallback) =>
        primary.IsAvailable ? primary : fallback;

    public static string DescribeEnvironment()
    {
        var plink = ToolLocator.Plink is null ? "нет" : "есть";
        var openssh = ToolLocator.Ssh is null ? "нет" : "есть";
        return $"OpenSSH: {openssh} · plink: {plink}";
    }
}
