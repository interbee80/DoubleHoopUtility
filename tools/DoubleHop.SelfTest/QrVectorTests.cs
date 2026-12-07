using System.Text;
using DoubleHop.Core.Qr;

namespace DoubleHop.SelfTest;

/// <summary>
/// Сверка собственного QR-энкодера с эталонными матрицами (nayuki/QR-Code-generator,
/// байтовый режим, уровень M). Эталон снят с узла в artifacts/qr-reference.txt.
/// </summary>
internal static class QrVectorTests
{
    private static readonly (string Name, string Text, QrEcc Ecc)[] Vectors =
    {
        // векторы синтетические: реальные секреты в репозиторий не попадают
        ("mtproto", "tg://proxy?server=203.0.113.10&port=443&secret=dd00112233445566778899aabbccddeeff", QrEcc.Medium),
        ("socks5", "socks5://demo_user:demo_password@203.0.113.10:8443", QrEcc.Medium),
        ("long200", new string('A', 190) + "0123456789", QrEcc.Medium)
    };

    public static void Run(Action<string, bool, string?> check)
    {
        var referencePath = FindReference();
        if (referencePath is null)
        {
            check("QR: эталонный файл найден", false, "artifacts/qr-reference.txt отсутствует");
            return;
        }

        var reference = Parse(File.ReadAllLines(referencePath));
        check("QR: эталон прочитан", reference.Count >= 3, reference.Count.ToString());

        foreach (var (name, text, ecc) in Vectors)
        {
            if (!reference.TryGetValue(name, out var expected))
            {
                check($"QR: вектор {name} в эталоне", false, null);
                continue;
            }

            var matrix = QrEncoder.EncodeText(text, ecc);
            var rows = matrix.ToRows();
            var actual = string.Join("\n", rows);

            check($"QR {name}: версия {expected.Version}", matrix.Version == expected.Version,
                $"получено {matrix.Version}");
            check($"QR {name}: маска {expected.Mask}", matrix.Mask == expected.Mask,
                $"получено {matrix.Mask}");
            check($"QR {name}: матрица совпадает с эталоном", actual == expected.Rows,
                FirstDifference(actual, expected.Rows));
        }
    }

    private sealed record Reference(int Version, int Mask, string Rows);

    private static string? FirstDifference(string actual, string expected)
    {
        var a = actual.Split('\n');
        var e = expected.Split('\n');

        if (a.Length != e.Length)
            return $"строк {a.Length}, ожидалось {e.Length}";

        for (var y = 0; y < a.Length; y++)
        {
            if (a[y] == e[y]) continue;

            for (var x = 0; x < Math.Min(a[y].Length, e[y].Length); x++)
            {
                if (a[y][x] != e[y][x])
                    return $"первое расхождение в ({x},{y}): {a[y][x]} vs {e[y][x]}";
            }

            return $"строка {y} разной длины";
        }

        return "различий нет";
    }

    private static Dictionary<string, Reference> Parse(string[] lines)
    {
        var result = new Dictionary<string, Reference>(StringComparer.OrdinalIgnoreCase);
        string? name = null;
        var version = 0;
        var mask = 0;
        var rows = new List<string>();

        foreach (var line in lines)
        {
            if (line.StartsWith("NAME:", StringComparison.Ordinal))
            {
                var parts = line.Split(' ');
                name = parts[0]["NAME:".Length..];
                version = int.Parse(parts.First(p => p.StartsWith("VERSION:")).Split(':')[1]);
                mask = int.Parse(parts.First(p => p.StartsWith("MASK:")).Split(':')[1]);
                rows = new List<string>();
                continue;
            }

            if (line.Trim() == "END")
            {
                if (name is not null)
                    result[name] = new Reference(version, mask, string.Join("\n", rows));
                name = null;
                continue;
            }

            if (name is not null && line.Length > 0 && line.All(c => c is '0' or '1'))
                rows.Add(line.Trim());
        }

        return result;
    }

    private static string? FindReference()
    {
        // эталон лежит рядом со сборкой (копируется из Fixtures)
        var local = Path.Combine(AppContext.BaseDirectory, "Fixtures", "qr-reference.txt");
        if (File.Exists(local)) return local;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "Fixtures", "qr-reference.txt");
            if (File.Exists(candidate)) return candidate;

            var artifacts = Path.Combine(dir.FullName, "artifacts", "qr-reference.txt");
            if (File.Exists(artifacts)) return artifacts;

            dir = dir.Parent;
        }

        return null;
    }
}
