using DoubleHop.Core.Models;

namespace DoubleHop.Core.Ssh;

/// <summary>
/// Транспорт через OpenSSH (ssh.exe/scp.exe) — основной и для ключа, и для пароля.
/// Хост-ключи хранятся в собственном known_hosts с политикой accept-new (TOFU).
///
/// Пароль передаётся через SSH_ASKPASS (см. <see cref="AskPassScript"/>): ssh.exe читает
/// его из вспомогательной программы, поэтому неинтерактивный вход по паролю не требует
/// PuTTY — присутствие plink больше не обязательно.
/// </summary>
public sealed class OpenSshTransport : ISshTransport
{
    public SshBackend Backend => SshBackend.OpenSsh;

    public bool IsAvailable => ToolLocator.OpenSshAvailable;

    public async Task<SshResult> RunCommandAsync(VpsNode node, string command, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var ssh = ToolLocator.Ssh;
        if (ssh is null)
            return SshResult.Fail("ssh.exe не найден (компонент OpenSSH Client не установлен).");

        using var askpass = AskPassScript.For(node);

        var args = BuildCommonArgs(node, useUpperPort: false, includeAuthOptions: true,
            passwordAuth: askpass is not null);
        args.Add("-l");
        args.Add(node.Ssh.User);
        args.Add(node.SshHost);
        args.Add("--");
        args.Add(command);

        var outcome = await ProcessRunner.RunAsync(ssh, args, timeout: timeout, cancellationToken: ct,
            environment: askpass?.Environment);

        return SshResult.From(outcome);
    }

    public async Task<SshResult> UploadFileAsync(VpsNode node, string localPath, string remotePath, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var scp = ToolLocator.Scp;
        if (scp is null)
            return SshResult.Fail("scp.exe не найден (компонент OpenSSH Client не установлен).");

        using var askpass = AskPassScript.For(node);

        var args = BuildCommonArgs(node, useUpperPort: true, includeAuthOptions: true, passwordAuth: askpass is not null);
        args.Add(localPath);
        args.Add($"{node.Ssh.User}@{node.SshHost}:{remotePath}");

        var outcome = await ProcessRunner.RunAsync(scp, args, timeout: timeout, cancellationToken: ct,
            environment: askpass?.Environment);

        return SshResult.From(outcome);
    }

    private static List<string> BuildCommonArgs(
        VpsNode node, bool useUpperPort, bool includeAuthOptions = true, bool passwordAuth = false)
    {
        AppPaths.EnsureCreated();

        var args = new List<string>
        {
            useUpperPort ? "-P" : "-p", node.Ssh.Port.ToString(),
            // в режиме askpass BatchMode пришлось бы выключить: он запрещает любые запросы
            "-o", passwordAuth ? "BatchMode=no" : "BatchMode=yes",
            "-o", $"UserKnownHostsFile={AppPaths.KnownHostsFile}",
            "-o", node.Ssh.AllowUnknownHostKey ? "StrictHostKeyChecking=no" : "StrictHostKeyChecking=accept-new",
            "-o", "ConnectTimeout=10",
            "-o", "ServerAliveInterval=15",
            "-o", "LogLevel=ERROR"
        };

        if (passwordAuth)
        {
            // строго пароль: иначе ssh сперва попробует ключи и вернёт «Permission denied (publickey)»,
            // хотя пароль в порядке
            args.AddRange(new[]
            {
                "-o", "PreferredAuthentications=password,keyboard-interactive",
                "-o", "PubkeyAuthentication=no",
                "-o", "NumberOfPasswordPrompts=1"
            });
        }

        if (includeAuthOptions && !string.IsNullOrWhiteSpace(node.Ssh.PrivateKeyPath) && File.Exists(node.Ssh.PrivateKeyPath))
            args.AddRange(new[] { "-i", node.Ssh.PrivateKeyPath });

        return args;
    }
}
