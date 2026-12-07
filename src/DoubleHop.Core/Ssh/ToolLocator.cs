namespace DoubleHop.Core.Ssh;

/// <summary>Поиск CLI-инструментов SSH/PuTTY в системе.</summary>
public static class ToolLocator
{
    private static readonly Lazy<string?> SshPath = new(() => Resolve("ssh.exe",
        @"C:\Windows\System32\OpenSSH\ssh.exe"));

    private static readonly Lazy<string?> ScpPath = new(() => Resolve("scp.exe",
        @"C:\Windows\System32\OpenSSH\scp.exe"));

    private static readonly Lazy<string?> KeyscanPath = new(() => Resolve("ssh-keyscan.exe",
        @"C:\Windows\System32\OpenSSH\ssh-keyscan.exe"));

    private static readonly Lazy<string?> KeygenPath = new(() => Resolve("ssh-keygen.exe",
        @"C:\Windows\System32\OpenSSH\ssh-keygen.exe"));

    private static readonly Lazy<string?> PlinkPath = new(() => Resolve("plink.exe",
        @"C:\Program Files\PuTTY\plink.exe",
        @"C:\Program Files (x86)\PuTTY\plink.exe"));

    private static readonly Lazy<string?> PscpPath = new(() => Resolve("pscp.exe",
        @"C:\Program Files\PuTTY\pscp.exe",
        @"C:\Program Files (x86)\PuTTY\pscp.exe"));

    public static string? Ssh => SshPath.Value;
    public static string? Scp => ScpPath.Value;
    public static string? SshKeyscan => KeyscanPath.Value;
    public static string? SshKeygen => KeygenPath.Value;
    public static string? Plink => PlinkPath.Value;
    public static string? Pscp => PscpPath.Value;

    public static bool OpenSshAvailable => Ssh is not null && Scp is not null;
    public static bool PlinkAvailable => Plink is not null && Pscp is not null;

    private static string? Resolve(string executable, params string[] knownLocations)
    {
        foreach (var candidate in knownLocations)
        {
            if (File.Exists(candidate)) return candidate;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var part in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(part.Trim(), executable);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // мусор в PATH
            }
        }

        return null;
    }
}
