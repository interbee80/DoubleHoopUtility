namespace DoubleHop.Core.Qr;

/// <summary>Выбор параметров QR под длину полезной нагрузки.</summary>
public static class QrPresets
{
    /// <summary>
    /// Короткие ссылки кодируем с коррекцией M (устойчивее к бликам),
    /// длинные конфиги — с L, иначе матрица получается слишком плотной для экрана.
    /// </summary>
    public static QrEcc EccFor(string payload) => payload.Length switch
    {
        <= 150 => QrEcc.Medium,
        <= 400 => QrEcc.Low,
        _ => QrEcc.Low
    };

    /// <summary>Минимальный размер модуля в пикселях для комфортного сканирования с экрана.</summary>
    public static int ScaleFor(int modules, int targetPixels = 720)
    {
        var scale = targetPixels / Math.Max(modules + 6, 21);
        return Math.Clamp(scale, 4, 16);
    }

    public static QrMatrix Encode(string payload) => QrEncoder.EncodeText(payload, EccFor(payload));
}
