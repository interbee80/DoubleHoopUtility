namespace DoubleHop.Core.Ssh;

/// <summary>Каталоги данных приложения (с фолбэком, если %APPDATA% недоступен).</summary>
public static class AppPaths
{
    private static readonly Lazy<string> LazyDataDirectory = new(ResolveDataDirectory);

    public static string DataDirectory => LazyDataDirectory.Value;

    public static string StateFile => Path.Combine(DataDirectory, "project.json");

    public static string KnownHostsFile => Path.Combine(DataDirectory, "known_hosts");

    /// <summary>Журнал событий приложения (дублирует панель журнала на диск).</summary>
    public static string JournalFile => Path.Combine(DataDirectory, "journal.log");

    /// <summary>Лог необработанных исключений.</summary>
    public static string CrashLogFile => Path.Combine(DataDirectory, "crash.log");

    public static string KeysDirectory => Path.Combine(DataDirectory, "keys");

    public static string TempDirectory => Path.Combine(DataDirectory, "tmp");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(KeysDirectory);
        Directory.CreateDirectory(TempDirectory);
    }

    private static string ResolveDataDirectory()
    {
        var candidates = new List<string>();

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
            candidates.Add(Path.Combine(appData, "DoubleHop"));

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "data"));
        candidates.Add(Path.Combine(Path.GetTempPath(), "DoubleHop"));

        foreach (var candidate in candidates)
        {
            try
            {
                Directory.CreateDirectory(candidate);
                var probe = Path.Combine(candidate, ".write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return candidate;
            }
            catch
            {
                // пробуем следующий вариант
            }
        }

        return Path.GetTempPath();
    }
}
