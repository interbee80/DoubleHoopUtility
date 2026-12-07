using DoubleHop.Core.Models;

namespace DoubleHop.Core.Ssh;

/// <summary>
/// Транспорт через PuTTY (plink/pscp). Единственный способ неинтерактивной
/// аутентификации по паролю на Windows без сторонних пакетов.
/// Хост-ключ пиннится через -hostkey (SHA256-отпечаток).
/// </summary>
public sealed class PlinkTransport : ISshTransport
{
    public SshBackend Backend => SshBackend.Plink;

    public bool IsAvailable => ToolLocator.PlinkAvailable;

    public async Task<SshResult> RunCommandAsync(VpsNode node, string command, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var plink = ToolLocator.Plink;
        if (plink is null)
            return SshResult.Fail("plink.exe не найден (установите PuTTY).");

        var fingerprint = await HostKeyService.EnsureAsync(node, ct);
        if (string.IsNullOrWhiteSpace(fingerprint))
            return SshResult.Fail("Не удалось получить host key узла — подключение отклонено (TOFU не пройден).");

        // plink не поддерживает разделитель "--" (в отличие от OpenSSH), поэтому
        // хост и команда передаются позиционными аргументами.
        var args = BuildAuthArgs(node, fingerprint);
        args.Add(node.SshHost);
        args.Add(command);

        var outcome = await ProcessRunner.RunAsync(plink, args, timeout: timeout, cancellationToken: ct);
        return SshResult.From(outcome);
    }

    public async Task<SshResult> UploadFileAsync(VpsNode node, string localPath, string remotePath, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var pscp = ToolLocator.Pscp;
        if (pscp is null)
            return SshResult.Fail("pscp.exe не найден (установите PuTTY).");

        var fingerprint = await HostKeyService.EnsureAsync(node, ct);
        if (string.IsNullOrWhiteSpace(fingerprint))
            return SshResult.Fail("Не удалось получить host key узла — передача файла отклонена.");

        var args = BuildAuthArgs(node, fingerprint, includeUserFlag: true);
        args.Add(localPath);
        args.Add($"{node.Ssh.User}@{node.SshHost}:{remotePath}");

        var outcome = await ProcessRunner.RunAsync(pscp, args, timeout: timeout, cancellationToken: ct);
        return SshResult.From(outcome);
    }

    private static List<string> BuildAuthArgs(VpsNode node, string fingerprint, bool includeUserFlag = false)
    {
        var args = new List<string> { "-batch", "-P", node.Ssh.Port.ToString() };

        if (includeUserFlag || !node.Ssh.User.Contains('@'))
            args.AddRange(new[] { "-l", node.Ssh.User });

        var password = TryReveal(node);
        if (!string.IsNullOrEmpty(password))
            args.AddRange(new[] { "-pw", password });

        // Ключ передаём только если он реально нужен и понятен plink:
        //  - пользователь выбрал вход по ключу (иначе plink сперва пробует ключ
        //    и сыплет «Unable to use key file», хотя вход должен быть по паролю);
        //  - формат ключа — PuTTY (.ppk). Новый OpenSSH-формат plink не читает.
        var keyPath = node.Ssh.PrivateKeyPath;
        if (node.Ssh.AuthMethod == SshAuthMethod.PrivateKey &&
            !string.IsNullOrWhiteSpace(keyPath) &&
            keyPath.EndsWith(".ppk", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(keyPath))
        {
            args.AddRange(new[] { "-i", keyPath });
        }

        args.AddRange(new[] { "-hostkey", fingerprint });
        return args;
    }

    private static string? TryReveal(VpsNode node)
    {
        try
        {
            var value = node.Ssh.Password.Reveal();
            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }
}
