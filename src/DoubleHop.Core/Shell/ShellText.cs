using System.Text;

namespace DoubleHop.Core.Shell;

/// <summary>Помощники для сборки bash-скриптов.</summary>
public static class ShellText
{
    /// <summary>Экранирование в одинарные кавычки POSIX shell.</summary>
    public static string Quote(string? value)
    {
        if (value is null) return "''";
        return "'" + value.Replace("'", "'\\''") + "'";
    }

    /// <summary>Подстановка токенов вида @@TOKEN@@ в шаблон.</summary>
    public static string Fill(string template, params (string Key, string Value)[] tokens)
    {
        var result = template;
        foreach (var (key, value) in tokens)
            result = result.Replace(key, value ?? string.Empty, StringComparison.Ordinal);
        return result;
    }

    /// <summary>Запись файла на сервере через кавычковый heredoc (без подстановок shell).</summary>
    public static string WriteFile(string path, string content, int indent = 0)
    {
        var delimiter = "DH_EOF_" + Guid.NewGuid().ToString("N")[..8];
        var pad = new string(' ', indent);
        var sb = new StringBuilder();

        sb.Append(pad).Append("cat > ").Append(path).Append(" <<'").Append(delimiter).Append('\'').Append('\n');

        var normalized = content.Replace("\r\n", "\n");
        sb.Append(normalized);
        if (!normalized.EndsWith('\n')) sb.Append('\n');

        sb.Append(pad).Append(delimiter).Append('\n');
        return sb.ToString();
    }

    /// <summary>Heredoc с запретом подстановок (переменные останутся как есть).</summary>
    public static string Heredoc(string delimiter, string content, string indent = "")
    {
        var sb = new StringBuilder();
        sb.Append("<<" ).Append('\'').Append(delimiter).Append('\'').AppendLine();
        foreach (var line in content.Replace("\r\n", "\n").Split('\n'))
        {
            sb.Append(indent).AppendLine(line);
        }
        sb.Append(indent).AppendLine(delimiter);
        return sb.ToString();
    }
}
