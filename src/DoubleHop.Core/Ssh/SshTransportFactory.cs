using DoubleHop.Core.Models;

namespace DoubleHop.Core.Ssh;

/// <summary>
/// Выбор транспорта под параметры узла.
/// Главное правило: выбранный пользователем способ входа (пароль или ключ) имеет приоритет,
/// второй способ используется только как резерв и это видно в журнале.
/// </summary>
public static class SshTransportFactory
{
    public static ISshTransport Create(VpsNode node)
    {
        var requested = node.Ssh.Backend;

        if (requested == SshBackend.Plink)
            return Prefer(new PlinkTransport(), new OpenSshTransport());

        if (requested == SshBackend.OpenSsh)
            return Prefer(new OpenSshTransport(), new PlinkTransport());

        var keyPath = SshKeyResolver.Resolve(node, updateNode: false);
        var hasKey = keyPath is not null;

        if (node.Ssh.AuthMethod == SshAuthMethod.PrivateKey)
        {
            if (hasKey)
                return KeyTransport(keyPath!);

            // ключ выбран, но файла нет — пробуем пароль, если он сохранён
            return PasswordTransport();
        }

        // вход по паролю (по умолчанию): ключ не навязываем
        if (node.Ssh.HasPassword || node.Ssh.AuthMethod == SshAuthMethod.Password)
            return PasswordTransport();

        // пароля нет — единственный шанс это ключ
        return hasKey ? KeyTransport(keyPath!) : Prefer(new PlinkTransport(), new OpenSshTransport());
    }

    /// <summary>
    /// Вход по паролю: OpenSSH, который берёт пароль через SSH_ASKPASS
    /// (см. <see cref="AskPassScript"/>). plink нужен только как резерв, если ssh.exe нет, —
    /// раньше он был единственным способом, и без установленного PuTTY пароль не работал.
    /// </summary>
    private static ISshTransport PasswordTransport() =>
        Prefer(new OpenSshTransport(), new PlinkTransport());

    private static ISshTransport KeyTransport(string keyPath) =>
        keyPath.EndsWith(".ppk", StringComparison.OrdinalIgnoreCase)
            ? Prefer(new PlinkTransport(), new OpenSshTransport())
            : Prefer(new OpenSshTransport(), new PlinkTransport());

    private static ISshTransport Prefer(ISshTransport primary, ISshTransport fallback) =>
        primary.IsAvailable ? primary : fallback;

    /// <summary>Человекочитаемое описание того, как именно будет выполнено подключение.</summary>
    public static string Describe(VpsNode node)
    {
        var transport = Create(node);
        var tool = transport.Backend == SshBackend.Plink ? "plink" : "OpenSSH (askpass)";
        var keyPath = SshKeyResolver.Resolve(node, updateNode: false);

        if (node.Ssh.Backend is SshBackend.Plink or SshBackend.OpenSsh)
            return $"метод: {tool} (задан вручную)";

        if (node.Ssh.AuthMethod == SshAuthMethod.PrivateKey)
        {
            if (keyPath is not null)
                return $"метод: ключ через {tool} ({keyPath})";

            return node.Ssh.HasPassword
                ? $"метод: пароль через {tool} (ключ выбран, но файл не найден)"
                : $"метод: ключ через {tool} (файл ключа не найден)";
        }

        if (node.Ssh.HasPassword)
            return $"метод: пароль через {tool} (вход по ключу не используется)";

        return keyPath is not null
            ? $"метод: ключ через {tool} (пароль не задан)"
            : $"метод: не настроен ни пароль, ни ключ — подключение через {tool}";
    }

    public static string DescribeEnvironment()
    {
        var plink = ToolLocator.Plink is null ? "нет" : "есть";
        var openssh = ToolLocator.Ssh is null ? "нет" : "есть";
        return $"OpenSSH: {openssh} · plink: {plink}";
    }
}
