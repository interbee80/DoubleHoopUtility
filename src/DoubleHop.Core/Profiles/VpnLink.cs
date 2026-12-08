using System.Text;

namespace DoubleHop.Core.Profiles;

/// <summary>
/// Ссылка вида <c>vpn://&lt;base64&gt;</c>: в одной строке лежит тот же клиентский профиль,
/// что и в файле. Удобно переслать в мессенджере, вставить в буфер обмена и отдать QR-кодом.
///
/// Формат нарочно простой: после префикса — обычный base64 от текста профиля
/// (UTF-8, переводы строк приведены к <c>\n</c>). Раскодировать можно чем угодно:
/// <c>base64 -d</c>, PowerShell, любой онлайн-декодер.
/// </summary>
public static class VpnLink
{
    public const string Prefix = "vpn://";

    /// <summary>Ссылка с профилем внутри: <c>vpn://</c> + base64 профиля.</summary>
    public static string FromProfile(string profile) => Prefix + Encode(profile);

    /// <summary>Только base64-часть (без префикса).</summary>
    public static string Encode(string profile) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(Normalize(profile)));

    /// <summary>Похоже ли значение на ссылку vpn://.</summary>
    public static bool LooksLikeLink(string? text) =>
        text is not null && text.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Обратное преобразование: из ссылки достаём текст профиля.</summary>
    public static bool TryDecode(string? link, out string profile)
    {
        profile = "";

        if (!LooksLikeLink(link)) return false;

        var payload = link!.Trim()[Prefix.Length..];

        // в base64 мог попасть перенос строк (например, при копировании из редактора)
        payload = string.Concat(payload.Where(c => !char.IsWhiteSpace(c)));

        // поддерживаем и url-safe вариант без выравнивания
        payload = payload.Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');

        try
        {
            profile = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            return profile.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Профиль как есть: переводы строк — <c>\n</c>, в конце ровно один.</summary>
    private static string Normalize(string profile)
    {
        var text = (profile ?? "").Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();

        return text + "\n";
    }
}
