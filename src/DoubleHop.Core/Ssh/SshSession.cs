using DoubleHop.Core.Models;
using DoubleHop.Core.Shell;

namespace DoubleHop.Core.Ssh;

/// <summary>
/// Высокоуровневые операции SSH: проверка связи, выполнение многострочных скриптов
/// (через временный файл на узле) и установка публичного ключа доступа.
/// </summary>
public static class SshSession
{
    public static ISshTransport TransportFor(VpsNode node) => SshTransportFactory.Create(node);

    public static Task<SshResult> RunCommandAsync(
        VpsNode node,
        string command,
        TimeSpan? timeout = null,
        CancellationToken ct = default) =>
        TransportFor(node).RunCommandAsync(node, command, timeout, ct);

    /// <summary>Проверка доступности SSH: вернёт строку вида "DOUBLECHECK_OK ...".</summary>
    public static async Task<SshResult> TestAsync(VpsNode node, CancellationToken ct = default)
    {
        var result = await RunCommandAsync(node,
            "echo DOUBLECHECK_OK; (uname -sr 2>/dev/null || true); (uptime -p 2>/dev/null || true)",
            TimeSpan.FromSeconds(25), ct);

        // Удачное подключение — повод запинить host key, если он ещё не сохранён.
        if (result.Success && string.IsNullOrWhiteSpace(node.Ssh.HostKeyFingerprint))
            await HostKeyService.EnsureAsync(node, ct);

        return result;
    }

    /// <summary>
    /// Выполняет многострочный bash-скрипт на узле: загружает во /tmp, запускает,
    /// удаляет временный файл. Такой путь надёжнее, чем передача скрипта аргументом.
    /// </summary>
    public static async Task<SshResult> RunScriptAsync(
        VpsNode node,
        string script,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var transport = TransportFor(node);
        if (!transport.IsAvailable)
            return SshResult.Fail("Нет доступного SSH-транспорта: не найдены ни ssh.exe, ни plink.exe.");

        AppPaths.EnsureCreated();

        var name = $"doublehop-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}".Substring(0, 40) + ".sh";
        var localPath = Path.Combine(AppPaths.TempDirectory, name);
        var remotePath = $"/tmp/{name}";

        var normalized = script.Replace("\r\n", "\n");
        if (!normalized.StartsWith("#!")) normalized = "#!/usr/bin/env bash\n" + normalized;
        if (!normalized.EndsWith('\n')) normalized += "\n";

        try
        {
            await File.WriteAllTextAsync(localPath, normalized, new System.Text.UTF8Encoding(false), ct);

            var upload = await transport.UploadFileAsync(node, localPath, remotePath, TimeSpan.FromMinutes(2), ct);
            if (!upload.Success)
                return upload with { StdErr = "Не удалось загрузить скрипт: " + upload.Combined };

            var command = $"chmod +x {remotePath} && bash {remotePath}; rc=$?; rm -f {remotePath}; exit $rc";
            return await transport.RunCommandAsync(node, command, timeout ?? TimeSpan.FromMinutes(15), ct);
        }
        finally
        {
            try
            {
                File.Delete(localPath);
            }
            catch
            {
                // не критично
            }
        }
    }

    /// <summary>Создаёт (при необходимости) локальную пару ключей для доступа к узлам.</summary>
    public static async Task<(string? KeyPath, string? PublicKey, string? Error)> EnsureLocalKeyPairAsync(
        CancellationToken ct = default)
    {
        AppPaths.EnsureCreated();

        var keyPath = Path.Combine(AppPaths.KeysDirectory, "id_doublehop_ed25519");
        var pubPath = keyPath + ".pub";

        var keygen = ToolLocator.SshKeygen;
        if (keygen is null)
            return (null, null, "ssh-keygen.exe не найден.");

        if (!File.Exists(keyPath) || new FileInfo(keyPath).Length == 0)
        {
            var outcome = await ProcessRunner.RunAsync(keygen, new[]
            {
                "-t", "ed25519",
                "-N", "",
                "-C", "doublehop",
                "-f", keyPath
            }, timeout: TimeSpan.FromSeconds(40), cancellationToken: ct);

            // Windows-версия ssh-keygen нередко падает на записи .pub ("Bad file descriptor"),
            // хотя приватный ключ создаётся корректно — это не повод для ошибки.
            if (!File.Exists(keyPath) || new FileInfo(keyPath).Length == 0)
                return (null, null, "ssh-keygen: " + outcome.Combined);
        }

        string? publicKey = null;

        if (File.Exists(pubPath) && new FileInfo(pubPath).Length > 0)
        {
            var text = (await File.ReadAllTextAsync(pubPath, ct)).Trim();
            if (text.Length > 0) publicKey = text;
        }

        if (publicKey is null)
        {
            // Публичный ключ выводим сами: ssh-keygen -y -f <priv>
            var derive = await ProcessRunner.RunAsync(keygen, new[] { "-y", "-f", keyPath },
                timeout: TimeSpan.FromSeconds(30), cancellationToken: ct);

            publicKey = derive.StdOut.Trim();
            if (publicKey.Length == 0)
                return (keyPath, null, "не удалось получить публичный ключ: " + derive.Combined);

            // Перезаписываем .pub: Windows-версия ssh-keygen оставляет его пустым
            try
            {
                File.WriteAllText(pubPath, publicKey + "\n");
            }
            catch
            {
                // файл не критичен — ключ уже в памяти
            }
        }

        return (keyPath, publicKey, null);
    }

    /// <summary>Добавляет публичный ключ в authorized_keys узла (через текущий способ входа).</summary>
    public static async Task<SshResult> InstallPublicKeyAsync(VpsNode node, string publicKey, CancellationToken ct = default)
    {
        var command =
            "umask 077; mkdir -p ~/.ssh && chmod 700 ~/.ssh; " +
            $"grep -qxF {ShellText.Quote(publicKey)} ~/.ssh/authorized_keys 2>/dev/null || " +
            $"echo {ShellText.Quote(publicKey)} >> ~/.ssh/authorized_keys; " +
            "chmod 600 ~/.ssh/authorized_keys; echo KEY_INSTALLED";

        return await RunCommandAsync(node, command, TimeSpan.FromSeconds(45), ct);
    }
}
