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

        // Fallback: ssh-keyscan не умеет некоторые современные KEX (например, sntrup761x25519).
        // В этом случае отпечаток достаём из диагностики plink — она печатается до аутентификации.
        fingerprint ??= await FetchFingerprintViaPlinkAsync(node, ct);

        if (!string.IsNullOrWhiteSpace(fingerprint))
            node.Ssh.HostKeyFingerprint = fingerprint;

        return fingerprint;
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
