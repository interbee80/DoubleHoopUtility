using System.Text.RegularExpressions;
using DoubleHop.Core.Models;

namespace DoubleHop.Core.Ssh;

/// <summary>
/// TOFU-пиннинг host key: получаем SHA256-отпечаток через ssh-keyscan + ssh-keygen
/// и запоминаем его в проекте. Дальше plink получает -hostkey, а OpenSSH — known_hosts.
/// </summary>
public static partial class HostKeyService
{
    [GeneratedRegex("SHA256:[A-Za-z0-9+/=]+")]
    private static partial Regex FingerprintRegex();

    public static async Task<string?> FetchFingerprintAsync(string host, int port, CancellationToken ct = default)
    {
        var keyscan = ToolLocator.SshKeyscan;
        var keygen = ToolLocator.SshKeygen;
        if (keyscan is null || keygen is null) return null;

        var scan = await ProcessRunner.RunAsync(keyscan, new[]
        {
            "-T", "5",
            "-p", port.ToString(),
            "-t", "ed25519,ecdsa,rsa",
            host
        }, timeout: TimeSpan.FromSeconds(20), cancellationToken: ct);

        if (string.IsNullOrWhiteSpace(scan.StdOut)) return null;

        var tempFile = Path.Combine(Path.GetTempPath(), $"dh-hostkey-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(tempFile, scan.StdOut, ct);

            var print = await ProcessRunner.RunAsync(keygen, new[] { "-lf", tempFile },
                timeout: TimeSpan.FromSeconds(20), cancellationToken: ct);

            // plink сверяет отпечаток с ключом, который выбрал сам (обычно ed25519),
            // поэтому из списка берём именно ED25519, а не первый попавшийся.
            var lines = print.Combined.Replace("\r\n", "\n").Split('\n');
            var preferred = lines.FirstOrDefault(l => l.Contains("ED25519", StringComparison.OrdinalIgnoreCase));
            var source = preferred ?? print.Combined;

            var match = FingerprintRegex().Match(source);
            return match.Success ? match.Value : null;
        }
        finally
        {
            try
            {
                File.Delete(tempFile);
            }
            catch
            {
                // не критично
            }
        }
    }

    /// <summary>Возвращает отпечаток узла, запрашивая его при необходимости.</summary>
    public static async Task<string?> EnsureAsync(VpsNode node, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(node.Ssh.HostKeyFingerprint))
            return node.Ssh.HostKeyFingerprint;

        var fingerprint = await FetchFingerprintAsync(node.SshHost, node.Ssh.Port, ct);

        // Fallback 1: ssh-keyscan не умеет некоторые современные KEX (например, sntrup761x25519).
        // В этом случае отпечаток достаём из диагностики plink — она печатается до аутентификации.
        fingerprint ??= await FetchFingerprintViaPlinkAsync(node, ct);

        // Fallback 2: ключ уже лежит в нашем known_hosts (так работает OpenSSH-транспорт,
        // который сам ничего не запрашивает) — читаем отпечаток оттуда.
        fingerprint ??= await FetchFingerprintFromKnownHostsAsync(node, ct);

        if (!string.IsNullOrWhiteSpace(fingerprint))
            node.Ssh.HostKeyFingerprint = fingerprint;

        return fingerprint;
    }

    /// <summary>Отпечаток из локального known_hosts (его ведёт OpenSSH-транспорт).</summary>
    public static async Task<string?> FetchFingerprintFromKnownHostsAsync(VpsNode node, CancellationToken ct = default)
    {
        var keygen = ToolLocator.SshKeygen;
        var knownHosts = AppPaths.KnownHostsFile;

        if (keygen is null || !File.Exists(knownHosts)) return null;

        var target = node.Ssh.Port == 22 ? node.SshHost : $"[{node.SshHost}]:{node.Ssh.Port}";

        var found = await ProcessRunner.RunAsync(keygen,
            new[] { "-F", target, "-f", knownHosts },
            timeout: TimeSpan.FromSeconds(15), cancellationToken: ct);

        var lines = found.StdOut.Replace("\r\n", "\n").Split('\n')
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();

        if (lines.Count == 0) return null;

        var temp = Path.Combine(Path.GetTempPath(), $"dh-known-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(temp, string.Join("\n", lines), ct);

            var print = await ProcessRunner.RunAsync(keygen, new[] { "-lf", temp },
                timeout: TimeSpan.FromSeconds(15), cancellationToken: ct);

            var output = print.Combined.Replace("\r\n", "\n");
            var preferred = output.Split('\n').FirstOrDefault(l => l.Contains("ED25519", StringComparison.OrdinalIgnoreCase));

            var match = FingerprintRegex().Match(preferred ?? output);
            return match.Success ? match.Value : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch
            {
                // не критично
            }
        }
    }

    /// <summary>
    /// Сбрасывает запинненный отпечаток: чистит поле в проекте и удаляет запись хоста
    /// из локального known_hosts (его ведёт OpenSSH-транспорт), иначе после переустановки
    /// узла подключение упадёт с «REMOTE HOST IDENTIFICATION HAS CHANGED».
    /// </summary>
    public static async Task<bool> ResetAsync(VpsNode node, CancellationToken ct = default)
    {
        node.Ssh.HostKeyFingerprint = "";

        var keygen = ToolLocator.SshKeygen;
        if (keygen is null) return false;

        AppPaths.EnsureCreated();
        var knownHosts = AppPaths.KnownHostsFile;
        if (!File.Exists(knownHosts)) return false;

        var removed = false;

        // ssh-keygen -R умеет и «host», и «[host]:port» — пробуем оба варианта
        foreach (var target in new[] { node.SshHost, $"[{node.SshHost}]:{node.Ssh.Port}" })
        {
            var outcome = await ProcessRunner.RunAsync(keygen,
                new[] { "-R", target, "-f", knownHosts },
                timeout: TimeSpan.FromSeconds(20), cancellationToken: ct);

            if (outcome.Success) removed = true;
        }

        // пустой файл known_hosts оставлять не нужно
        try
        {
            if (File.Exists(knownHosts) && new FileInfo(knownHosts).Length == 0)
                File.Delete(knownHosts);
            else if (File.Exists(knownHosts + ".old"))
                File.Delete(knownHosts + ".old");
        }
        catch
        {
            // не критично
        }

        return removed;
    }

    /// <summary>Отпечаток через plink: он печатает SHA256-ключ при неизвестном host key.</summary>
    public static async Task<string?> FetchFingerprintViaPlinkAsync(VpsNode node, CancellationToken ct = default)
    {
        var plink = ToolLocator.Plink;
        if (plink is null) return null;

        var args = new List<string>
        {
            "-batch",
            "-P", node.Ssh.Port.ToString(),
            "-l", node.Ssh.User
        };

        try
        {
            var password = node.Ssh.Password.Reveal();
            if (!string.IsNullOrEmpty(password))
                args.AddRange(new[] { "-pw", password });
        }
        catch
        {
            // без пароля plink всё равно напечатает отпечаток
        }

        args.Add(node.SshHost);
        args.Add("echo doublehop-probe");

        var outcome = await ProcessRunner.RunAsync(plink, args,
            timeout: TimeSpan.FromSeconds(20), cancellationToken: ct);

        var match = FingerprintRegex().Match(outcome.Combined);
        return match.Success ? match.Value : null;
    }
}
