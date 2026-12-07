using DoubleHop.Core.Models;
using DoubleHop.Core.Security;

namespace DoubleHop.Core.Protocols;

/// <summary>
/// Вычисляемые поля протокола: сейчас это публичные ключи, которые всегда выводятся
/// из приватных. Так их нельзя ввести руками и невозможно рассогласовать с приватным.
/// </summary>
public static class DerivedSettings
{
    /// <summary>Пересчитывает все вычисляемые поля сервиса по его текущим настройкам.</summary>
    public static void Apply(PublishedService service, ProtocolDefinition definition)
    {
        foreach (var field in definition.Fields.Where(f => f.IsDerived))
        {
            var source = service.Setting(field.DerivedFrom!);
            var value = Derive(field, source);

            if (service.Setting(field.Key) != value)
                service.Set(field.Key, value);
        }
    }

    /// <summary>Значение вычисляемого поля по значению источника.</summary>
    public static string Derive(SettingField field, string sourceValue)
    {
        if (string.IsNullOrWhiteSpace(sourceValue)) return "";

        // X25519 (WireGuard/AmneziaWG): публичный ключ из приватного
        try
        {
            return WireGuardKeyPair.PublicFromPrivateBase64(sourceValue.Trim());
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Совпадает ли рассчитанное значение с сохранённым (для диагностики).</summary>
    public static bool IsConsistent(PublishedService service, SettingField field) =>
        !field.IsDerived ||
        service.Setting(field.Key) == Derive(field, service.Setting(field.DerivedFrom!));
}
