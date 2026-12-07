using DoubleHop.Core.Models;

namespace DoubleHop.Core.Ssh;

/// <summary>
/// Транспорт через OpenSSH (ssh.exe/scp.exe) — основной для аутентификации по ключу.
/// Хост-ключи хранятся в собственном known_hosts с политикой accept-new (TOFU).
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

        var args = BuildCommonArgs(node, useUpperPort: false);
        args.Add("-l");
        args.Add(node.Ssh.User);
        args.Add(node.SshHost);
        args.Add("--");
        args.Add(command);

        var outcome = await ProcessRunner.RunAsync(ssh, args, timeout: timeout, cancellationToken: ct);
        return SshResult.From(outcome);
    }

    public async Task<SshResult> UploadFileAsync(VpsNode node, string localPath, string remotePath, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var scp = ToolLocator.Scp;
        if (scp is null)
            return SshResult.Fail("scp.exe не найден (компонент OpenSSH Client не установлен).");

        var args = BuildCommonArgs(node, useUpperPort: true, includeAuthOptions: true);
        args.Add(localPath);
        args.Add($"{node.Ssh.User}@{node.SshHost}:{remotePath}");

        var outcome = await ProcessRunner.RunAsync(scp, args, timeout: timeout, cancellationToken: ct);
        return SshResult.From(outcome);
    }

    private static List<string> BuildCommonArgs(VpsNode node, bool useUpperPort, bool includeAuthOptions = true)
    {
        AppPaths.EnsureCreated();

        var args = new List<string>
        {
            useUpperPort ? "-P" : "-p", node.Ssh.Port.ToString(),
            "-o", "BatchMode=yes",
            "-o", $"UserKnownHostsFile={AppPaths.KnownHostsFile}",
            "-o", node.Ssh.AllowUnknownHostKey ? "StrictHostKeyChecking=no" : "StrictHostKeyChecking=accept-new",
            "-o", "ConnectTimeout=10",
            "-o", "ServerAliveInterval=15",
            "-o", "LogLevel=ERROR"
        };

        if (includeAuthOptions && !string.IsNullOrWhiteSpace(node.Ssh.PrivateKeyPath) && File.Exists(node.Ssh.PrivateKeyPath))
            args.AddRange(new[] { "-i", node.Ssh.PrivateKeyPath });

        return args;
    }
}
