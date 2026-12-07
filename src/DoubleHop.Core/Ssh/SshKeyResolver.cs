using DoubleHop.Core.Models;

namespace DoubleHop.Core.Ssh;

/// <summary>
/// Поиск приватного ключа узла. Ключ мог быть создан в другом каталоге данных
/// (например, CLI и GUI живут в разных папках), поэтому при отсутствии файла
/// по сохранённому пути пробуем стандартный каталог приложения.
/// </summary>
public static class SshKeyResolver
{
    public const string DefaultKeyName = "id_doublehop_ed25519";

    public static string? Resolve(VpsNode node, bool updateNode = true)
    {
        var configured = node.Ssh.PrivateKeyPath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;

        var fallback = Path.Combine(AppPaths.KeysDirectory, DefaultKeyName);
        if (!File.Exists(fallback)) return null;

        if (updateNode) node.Ssh.PrivateKeyPath = fallback;
        return fallback;
    }

    public static bool HasKey(VpsNode node) => Resolve(node, updateNode: false) is not null;
}
