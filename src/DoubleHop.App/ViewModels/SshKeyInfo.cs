using System.Diagnostics;
using System.IO;
using DoubleHop.Core.Ssh;

namespace DoubleHop.App.ViewModels;

/// <summary>
/// Публичная часть локального SSH-ключа. Вводить её руками не нужно и нельзя —
/// она всегда выводится из файла приватного ключа (ssh-keygen -y).
/// </summary>
public static class SshKeyInfo
{
    private static readonly Dictionary<string, (DateTime Stamp, string PublicKey)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Публичный ключ для файла приватного ключа или пустая строка.</summary>
    public static string PublicKeyOf(string? privateKeyPath)
    {
        if (string.IsNullOrWhiteSpace(privateKeyPath) || !File.Exists(privateKeyPath))
            return "";

        try
        {
            var info = new FileInfo(privateKeyPath);
            if (Cache.TryGetValue(privateKeyPath, out var cached) && cached.Stamp == info.LastWriteTimeUtc)
                return cached.PublicKey;

            var publicKey = Derive(privateKeyPath);
            Cache[privateKeyPath] = (info.LastWriteTimeUtc, publicKey);
            return publicKey;
        }
        catch
        {
            return "";
        }
    }

    private static string Derive(string privateKeyPath)
    {
        var keygen = ToolLocator.SshKeygen;
        if (keygen is null) return "";

        // .pub рядом с ключом, если он непустой и совпадает с ключом
        var pubPath = privateKeyPath + ".pub";
        if (File.Exists(pubPath))
        {
            try
            {
                var text = File.ReadAllText(pubPath).Trim();
                if (text.Length > 0) return text;
            }
            catch
            {
                // читаем через ssh-keygen
            }
        }

        try
        {
            var startInfo = new ProcessStartInfo(keygen, $"-y -f \"{privateKeyPath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(startInfo);
            if (process is null) return "";

            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(10_000);
            return output;
        }
        catch
        {
            return "";
        }
    }
}
