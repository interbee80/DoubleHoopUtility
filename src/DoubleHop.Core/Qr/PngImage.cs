using System.IO.Compression;

namespace DoubleHop.Core.Qr;

/// <summary>
/// Минимальный PNG-энкодер без внешних зависимостей: 8-битный grayscale/RGBA через zlib.
/// Нужен, чтобы QR можно было сохранить картинкой и без WPF (CLI).
/// </summary>
public static class PngImage
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Рендерит QR-матрицу в PNG (чёрные модули на белом фоне с полем вокруг).</summary>
    public static byte[] RenderQr(QrMatrix matrix, int scale = 8, int margin = 4)
    {
        var size = (matrix.Size + margin * 2) * scale;
        var pixels = new byte[size * size];

        // белый фон
        Array.Fill(pixels, (byte)255);

        for (var my = 0; my < matrix.Size; my++)
        {
            for (var mx = 0; mx < matrix.Size; mx++)
            {
                if (!matrix[mx, my]) continue;

                var startX = (mx + margin) * scale;
                var startY = (my + margin) * scale;

                for (var y = 0; y < scale; y++)
                {
                    var offset = (startY + y) * size + startX;
                    for (var x = 0; x < scale; x++)
                        pixels[offset + x] = 0;
                }
            }
        }

        return EncodeGrayscale(pixels, size, size);
    }

    /// <summary>PNG в оттенках серого (8 бит на пиксель).</summary>
    public static byte[] EncodeGrayscale(byte[] pixels, int width, int height)
    {
        using var output = new MemoryStream();

        // сигнатура PNG
        output.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

        // IHDR
        var ihdr = new byte[13];
        WriteBigEndian(ihdr, 0, width);
        WriteBigEndian(ihdr, 4, height);
        ihdr[8] = 8;  // бит на канал
        ihdr[9] = 0;  // grayscale
        ihdr[10] = 0; // deflate
        ihdr[11] = 0; // adaptive filtering
        ihdr[12] = 0; // no interlace
        WriteChunk(output, "IHDR", ihdr);

        // IDAT: каждая строка начинается с байта фильтра 0
        using var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            raw.Write(pixels, y * width, width);
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(zlib);
        }

        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", Array.Empty<byte>());

        return output.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBigEndian(length, 0, data.Length);
        stream.Write(length);

        var typeBytes = new[] { (byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3] };
        stream.Write(typeBytes);
        stream.Write(data);

        var crc = Crc32(typeBytes, data);
        var crcBytes = new byte[4];
        WriteBigEndian(crcBytes, 0, (int)crc);
        stream.Write(crcBytes);
    }

    private static void WriteBigEndian(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static uint Crc32(byte[] type, byte[] data)
    {
        var crc = 0xFFFFFFFFu;

        foreach (var b in type)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);

        foreach (var b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);

        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];

        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }

        return table;
    }
}
