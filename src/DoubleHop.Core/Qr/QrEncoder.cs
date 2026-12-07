using System.Text;

namespace DoubleHop.Core.Qr;

public enum QrEcc
{
    Low = 0,
    Medium = 1,
    Quartile = 2,
    High = 3
}

/// <summary>Готовая матрица QR-кода (модули true = тёмный).</summary>
public sealed class QrMatrix
{
    private readonly bool[,] _modules;

    internal QrMatrix(int version, int mask, bool[,] modules)
    {
        Version = version;
        Mask = mask;
        _modules = modules;
        Size = modules.GetLength(0);
    }

    public int Size { get; }
    public int Version { get; }
    public int Mask { get; }

    public bool this[int x, int y] => _modules[x, y];

    /// <summary>Матрица в виде строк "1"/"0" (для тестов и отладки).</summary>
    public string[] ToRows()
    {
        var rows = new string[Size];
        for (var y = 0; y < Size; y++)
        {
            var chars = new char[Size];
            for (var x = 0; x < Size; x++)
                chars[x] = _modules[x, y] ? '1' : '0';
            rows[y] = new string(chars);
        }

        return rows;
    }
}

/// <summary>
/// Кодировщик QR (байтовый режим, версии 1..40, уровни коррекции L/M/Q/H).
/// Алгоритм повторяет эталонную реализацию nayuki/QR-Code-generator — это проверено
/// сравнением матриц на тестовых векторах.
/// </summary>
public static class QrEncoder
{
    // Таблицы из спецификации QR: [уровень][версия], версия 0 не используется.
    private static readonly int[][] EccCodewordsPerBlock =
    {
        new[] { -1, 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
        new[] { -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28 },
        new[] { -1, 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30, 28, 30, 30, 30, 30, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
        new[] { -1, 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28, 30, 24, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 }
    };

    private static readonly int[][] NumEccBlocks =
    {
        new[] { -1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8, 8, 9, 9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 24, 25 },
        new[] { -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49 },
        new[] { -1, 1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20, 23, 23, 25, 27, 29, 34, 34, 35, 38, 40, 43, 45, 48, 51, 53, 59, 62, 65, 68, 68 },
        new[] { -1, 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25, 25, 34, 30, 32, 35, 37, 40, 42, 45, 48, 51, 54, 57, 60, 63, 66, 70, 74, 77, 81 }
    };

    public static QrMatrix EncodeText(string text, QrEcc ecc = QrEcc.Medium)
    {
        var data = Encoding.UTF8.GetBytes(text);

        var version = ChooseVersion(data.Length, ecc);
        var capacityBits = GetNumDataCodewords(version, ecc) * 8;

        var bits = new BitBuffer();
        bits.Append(0b0100, 4); // байтовый режим
        bits.Append(data.Length, version <= 9 ? 8 : 16);
        foreach (var b in data)
            bits.Append(b, 8);

        // терминатор и выравнивание до байта
        var terminator = Math.Min(4, capacityBits - bits.Length);
        bits.Append(0, terminator);
        bits.Append(0, (8 - bits.Length % 8) % 8);

        // добивка чередующимися байтами 0xEC / 0x11
        for (var pad = 0xEC; bits.Length < capacityBits; pad ^= 0xEC ^ 0x11)
            bits.Append(pad, 8);

        var dataCodewords = bits.ToBytes();
        var allCodewords = AddEccAndInterleave(dataCodewords, version, ecc);

        var size = version * 4 + 17;
        var modules = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFunctionPatterns(modules, isFunction, version);
        DrawCodewords(modules, isFunction, allCodewords, size);

        var mask = ApplyBestMask(modules, isFunction, size, ecc);

        return new QrMatrix(version, mask, modules);
    }

    private static int ChooseVersion(int dataLength, QrEcc ecc)
    {
        for (var version = 1; version <= 40; version++)
        {
            var capacityBits = GetNumDataCodewords(version, ecc) * 8;
            var neededBits = 4 + (version <= 9 ? 8 : 16) + dataLength * 8;
            if (neededBits <= capacityBits) return version;
        }

        throw new ArgumentException($"Слишком длинные данные для QR-кода: {dataLength} байт.", nameof(dataLength));
    }

    private static int GetNumRawDataModules(int version)
    {
        var result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var numAlign = version / 7 + 2;
            result -= (25 * numAlign - 10) * numAlign - 55;
            if (version >= 7) result -= 36;
        }

        return result;
    }

    private static int GetNumDataCodewords(int version, QrEcc ecc) =>
        GetNumRawDataModules(version) / 8
        - EccCodewordsPerBlock[(int)ecc][version] * NumEccBlocks[(int)ecc][version];

    private static byte[] AddEccAndInterleave(byte[] data, int version, QrEcc ecc)
    {
        var numBlocks = NumEccBlocks[(int)ecc][version];
        var blockEccLen = EccCodewordsPerBlock[(int)ecc][version];
        var rawCodewords = GetNumRawDataModules(version) / 8;
        var numShortBlocks = numBlocks - rawCodewords % numBlocks;
        var blockLen = rawCodewords / numBlocks;
        var shortBlockDataLen = blockLen - blockEccLen;

        var divisor = ReedSolomonComputeDivisor(blockEccLen);
        var datas = new List<byte[]>(numBlocks);
        var eccs = new List<byte[]>(numBlocks);

        var offset = 0;
        for (var i = 0; i < numBlocks; i++)
        {
            var datLen = shortBlockDataLen + (i < numShortBlocks ? 0 : 1);
            var dat = new byte[datLen];
            Array.Copy(data, offset, dat, 0, datLen);
            offset += datLen;

            datas.Add(dat);
            eccs.Add(ReedSolomonComputeRemainder(dat, divisor));
        }

        // Сначала чередуем байты данных по столбцам блоков, затем байты коррекции.
        var result = new byte[rawCodewords];
        var index = 0;

        for (var i = 0; i <= shortBlockDataLen; i++)
        {
            foreach (var dat in datas)
            {
                if (i < dat.Length)
                    result[index++] = dat[i];
            }
        }

        for (var i = 0; i < blockEccLen; i++)
        {
            foreach (var eccBlock in eccs)
                result[index++] = eccBlock[i];
        }

        return result;
    }

    private static byte[] ReedSolomonComputeDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;

        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < result.Length; j++)
            {
                result[j] = (byte)ReedSolomonMultiply(result[j], root);
                if (j + 1 < result.Length)
                    result[j] ^= result[j + 1];
            }

            root = (byte)ReedSolomonMultiply(root, 0x02);
        }

        return result;
    }

    private static byte[] ReedSolomonComputeRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];

        foreach (var b in data)
        {
            var factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;

            for (var i = 0; i < result.Length; i++)
                result[i] ^= (byte)ReedSolomonMultiply(divisor[i], factor);
        }

        return result;
    }

    private static int ReedSolomonMultiply(int x, int y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }

        return z & 0xFF;
    }

    private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, int version)
    {
        var size = modules.GetLength(0);

        // синхропоследовательность
        for (var i = 0; i < size; i++)
        {
            SetFunctionModule(modules, isFunction, 6, i, i % 2 == 0);
            SetFunctionModule(modules, isFunction, i, 6, i % 2 == 0);
        }

        // угловые маркеры + разделители
        DrawFinderPattern(modules, isFunction, 3, 3);
        DrawFinderPattern(modules, isFunction, size - 4, 3);
        DrawFinderPattern(modules, isFunction, 3, size - 4);

        // выравнивающие узоры
        var alignPositions = GetAlignmentPatternPositions(version);
        var numAlign = alignPositions.Length;
        for (var i = 0; i < numAlign; i++)
        {
            for (var j = 0; j < numAlign; j++)
            {
                var corner = (i == 0 && j == 0) || (i == 0 && j == numAlign - 1) || (i == numAlign - 1 && j == 0);
                if (!corner)
                    DrawAlignmentPattern(modules, isFunction, alignPositions[i], alignPositions[j]);
            }
        }

        // зарезервированные области под формат/версию
        DrawFormatBits(modules, isFunction, QrEcc.Low, 0, reserveOnly: true);
        DrawVersion(modules, isFunction, version);
    }

    private static int[] GetAlignmentPatternPositions(int version)
    {
        if (version == 1) return Array.Empty<int>();

        var numAlign = version / 7 + 2;
        var step = version == 32 ? 26 : (version * 4 + numAlign * 2 + 1) / (numAlign * 2 - 2) * 2;
        var result = new int[numAlign];
        result[0] = 6;

        for (int i = numAlign - 1, pos = version * 4 + 10; i >= 1; i--, pos -= step)
            result[i] = pos;

        return result;
    }

    private static void DrawFormatBits(bool[,] modules, bool[,] isFunction, QrEcc ecc, int mask, bool reserveOnly = false)
    {
        var size = modules.GetLength(0);
        var eccBits = ecc switch
        {
            QrEcc.Low => 1,
            QrEcc.Medium => 0,
            QrEcc.Quartile => 3,
            _ => 2
        };

        var data = eccBits << 3 | mask;
        var rem = data;

        for (var i = 0; i < 10; i++)
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);

        var bits = (data << 10 | rem) ^ 0x5412;

        // копия 1 (вокруг верхнего левого маркера)
        for (var i = 0; i <= 5; i++) SetFunctionModule(modules, isFunction, 8, i, GetBit(bits, i), reserveOnly);
        SetFunctionModule(modules, isFunction, 8, 7, GetBit(bits, 6), reserveOnly);
        SetFunctionModule(modules, isFunction, 8, 8, GetBit(bits, 7), reserveOnly);
        SetFunctionModule(modules, isFunction, 7, 8, GetBit(bits, 8), reserveOnly);
        for (var i = 9; i < 15; i++) SetFunctionModule(modules, isFunction, 14 - i, 8, GetBit(bits, i), reserveOnly);

        // копия 2 (верхний правый + нижний левый)
        for (var i = 0; i < 8; i++) SetFunctionModule(modules, isFunction, size - 1 - i, 8, GetBit(bits, i), reserveOnly);
        for (var i = 8; i < 15; i++) SetFunctionModule(modules, isFunction, 8, size - 15 + i, GetBit(bits, i), reserveOnly);

        // тёмный модуль
        SetFunctionModule(modules, isFunction, 8, size - 8, true, reserveOnly);
    }

    private static void DrawVersion(bool[,] modules, bool[,] isFunction, int version)
    {
        if (version < 7) return;

        var rem = version;
        for (var i = 0; i < 12; i++)
            rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);

        var bits = version << 12 | rem;
        var size = modules.GetLength(0);

        for (var i = 0; i < 18; i++)
        {
            var bit = GetBit(bits, i);
            var a = size - 11 + i % 3;
            var b = i / 3;
            SetFunctionModule(modules, isFunction, a, b, bit);
            SetFunctionModule(modules, isFunction, b, a, bit);
        }
    }

    private static bool GetBit(int x, int i) => ((x >> i) & 1) != 0;

    private static void SetFunctionModule(bool[,] modules, bool[,] isFunction, int x, int y, bool isDark, bool reserveOnly = false)
    {
        if (x < 0 || y < 0 || x >= modules.GetLength(0) || y >= modules.GetLength(1)) return;

        if (!reserveOnly)
            modules[x, y] = isDark;

        isFunction[x, y] = true;
    }

    private static void DrawFinderPattern(bool[,] modules, bool[,] isFunction, int x, int y)
    {
        var size = modules.GetLength(0);

        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                var xx = x + dx;
                var yy = y + dy;

                if (xx < 0 || yy < 0 || xx >= size || yy >= size) continue;

                modules[xx, yy] = dist != 2 && dist != 4;
                isFunction[xx, yy] = true;
            }
        }
    }

    private static void DrawAlignmentPattern(bool[,] modules, bool[,] isFunction, int x, int y)
    {
        var size = modules.GetLength(0);

        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                var xx = x + dx;
                var yy = y + dy;
                if (xx < 0 || yy < 0 || xx >= size || yy >= size) continue;

                modules[xx, yy] = Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1;
                isFunction[xx, yy] = true;
            }
        }
    }

    private static void DrawCodewords(bool[,] modules, bool[,] isFunction, byte[] data, int size)
    {
        var i = 0;

        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;

            for (var vert = 0; vert < size; vert++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;

                    if (isFunction[x, y] || i >= data.Length * 8) continue;

                    modules[x, y] = GetBit(data[i >> 3], 7 - (i & 7));
                    i++;
                }
            }
        }
    }

    private static int ApplyBestMask(bool[,] modules, bool[,] isFunction, int size, QrEcc ecc)
    {
        var bestMask = 0;
        long minPenalty = long.MaxValue;

        for (var mask = 0; mask < 8; mask++)
        {
            ApplyMask(modules, isFunction, size, mask);
            DrawFormatBits(modules, isFunction, ecc, mask);

            var penalty = GetPenaltyScore(modules, size);
            if (penalty < minPenalty)
            {
                minPenalty = penalty;
                bestMask = mask;
            }

            ApplyMask(modules, isFunction, size, mask); // XOR повторно снимает маску
        }

        ApplyMask(modules, isFunction, size, bestMask);
        DrawFormatBits(modules, isFunction, ecc, bestMask);

        return bestMask;
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int size, int mask)
    {
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (isFunction[x, y]) continue;

                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0
                };

                if (invert) modules[x, y] ^= true;
            }
        }
    }

    private static long GetPenaltyScore(bool[,] modules, int size)
    {
        long result = 0;

        // правило 1: серии одинаковых модулей
        for (var y = 0; y < size; y++)
        {
            var runColor = modules[0, y];
            var run = 1;
            for (var x = 1; x < size; x++)
            {
                if (modules[x, y] == runColor)
                {
                    run++;
                    if (run == 5) result += 3;
                    else if (run > 5) result += 1;
                }
                else
                {
                    runColor = modules[x, y];
                    run = 1;
                }
            }
        }

        for (var x = 0; x < size; x++)
        {
            var runColor = modules[x, 0];
            var run = 1;
            for (var y = 1; y < size; y++)
            {
                if (modules[x, y] == runColor)
                {
                    run++;
                    if (run == 5) result += 3;
                    else if (run > 5) result += 1;
                }
                else
                {
                    runColor = modules[x, y];
                    run = 1;
                }
            }
        }

        // правило 2: блоки 2x2
        for (var y = 0; y < size - 1; y++)
        {
            for (var x = 0; x < size - 1; x++)
            {
                var c = modules[x, y];
                if (c == modules[x + 1, y] && c == modules[x, y + 1] && c == modules[x + 1, y + 1])
                    result += 3;
            }
        }

        // правило 3: узоры, похожие на угловые маркеры
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                result += FinderPenalty(modules, size, x, y, 1, 0);
                result += FinderPenalty(modules, size, x, y, 0, 1);
            }
        }

        // правило 4: баланс тёмных и светлых
        var dark = 0;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                if (modules[x, y]) dark++;

        var total = size * size;
        var k = Math.Abs(dark * 20 - total * 10) / total;
        result += k * 10;

        return result;
    }

    /// <summary>Узор 1:1:3:1:1 с четырьмя светлыми модулями с одной стороны.</summary>
    private static long FinderPenalty(bool[,] modules, int size, int x, int y, int dx, int dy)
    {
        var pattern = new[] { true, false, true, true, true, false, true };
        var light = new[] { false, false, false, false };

        // проверяем pattern[0..6], затем 4 светлых до или после него
        for (var variant = 0; variant < 2; variant++)
        {
            var ok = true;

            for (var i = 0; i < 7 && ok; i++)
            {
                var xx = x + dx * i;
                var yy = y + dy * i;
                if (xx < 0 || yy < 0 || xx >= size || yy >= size) { ok = false; break; }
                if (modules[xx, yy] != pattern[i]) ok = false;
            }

            if (!ok) continue;

            // светлые модули после узора
            var afterOk = true;
            for (var i = 0; i < 4 && afterOk; i++)
            {
                var xx = x + dx * (7 + i);
                var yy = y + dy * (7 + i);
                if (xx < 0 || yy < 0 || xx >= size || yy >= size) { afterOk = false; break; }
                if (modules[xx, yy] != light[i]) afterOk = false;
            }

            // светлые модули до узора
            var beforeOk = true;
            for (var i = 0; i < 4 && beforeOk; i++)
            {
                var xx = x - dx * (i + 1);
                var yy = y - dy * (i + 1);
                if (xx < 0 || yy < 0 || xx >= size || yy >= size) { beforeOk = false; break; }
                if (modules[xx, yy] != light[i]) beforeOk = false;
            }

            if (afterOk || beforeOk) return 40;
        }

        return 0;
    }

    private sealed class BitBuffer
    {
        private readonly List<byte> _bytes = new();
        private int _bitLength;

        public int Length => _bitLength;

        public void Append(int value, int length)
        {
            for (var i = length - 1; i >= 0; i--)
            {
                var bit = (value >> i) & 1;
                if (_bitLength % 8 == 0) _bytes.Add(0);
                if (bit != 0) _bytes[^1] = (byte)(_bytes[^1] | (1 << (7 - _bitLength % 8)));
                _bitLength++;
            }
        }

        public byte[] ToBytes() => _bytes.ToArray();
    }
}
