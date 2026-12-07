namespace DoubleHop.Core.Profiles;

/// <summary>Тип артефакта для передачи клиенту.</summary>
public enum ShareArtifactKind
{
    /// <summary>Ссылка (tg://, socks5:// и т.п.) — удобно отдать QR-кодом.</summary>
    Link = 0,

    /// <summary>Текстовый конфигурационный файл (.conf).</summary>
    Config = 1,

    /// <summary>Инструкция/заметка без полезной нагрузки для QR.</summary>
    Note = 2
}

/// <summary>Готовый к передаче артефакт: ссылка, конфиг или заметка.</summary>
public sealed record ShareArtifact(
    string Title,
    ShareArtifactKind Kind,
    string Content,
    string Description)
{
    /// <summary>Данные, которые нужно закодировать в QR (null — QR не имеет смысла).</summary>
    public string? QrPayload => Kind switch
    {
        ShareArtifactKind.Link => Content.Trim(),
        ShareArtifactKind.Config => Content.Trim(),
        _ => null
    };

    public bool HasQr => QrPayload is { Length: > 0 };

    /// <summary>Имя файла для сохранения.</summary>
    public string FileName
    {
        get
        {
            var safe = string.Concat(Title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            return Kind == ShareArtifactKind.Link ? safe + ".txt" : safe + ".conf";
        }
    }
}
