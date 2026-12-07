using System.Numerics;
using System.Security.Cryptography;

namespace DoubleHop.Core.Security;

/// <summary>
/// X25519 (RFC 7748) на BigInteger — нужен для локальной генерации ключей
/// WireGuard/AmneziaWG, чтобы не ходить на сервер за каждой парой ключей.
/// Не является constant-time: генератор ключей офлайн, для TLS не используется.
/// </summary>
public static class X25519
{
    private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    private static readonly BigInteger A24 = 121665;
    private static readonly BigInteger BaseU = 9;

    public static byte[] BasePoint => Encode(BaseU);

    /// <summary>Скалярное умножение k*P по кривой Curve25519.</summary>
    public static byte[] ScalarMult(byte[] scalar, byte[] point)
    {
        if (scalar.Length != 32) throw new ArgumentException("scalar must be 32 bytes", nameof(scalar));
        if (point.Length != 32) throw new ArgumentException("point must be 32 bytes", nameof(point));

        var k = Clamp((byte[])scalar.Clone());
        var uBytes = (byte[])point.Clone();
        uBytes[31] &= 0x7F; // маскируем старший (sign) бит

        var kInt = Decode(k);
        var x1 = Decode(uBytes);

        BigInteger x2 = 1, z2 = 0, x3 = x1, z3 = 1;
        var swap = BigInteger.Zero;

        for (var t = 254; t >= 0; t--)
        {
            var kt = (kInt >> t) & BigInteger.One;
            swap ^= kt;
            if (!swap.IsZero)
            {
                (x2, x3) = (x3, x2);
                (z2, z3) = (z3, z2);
            }

            swap = kt;

            var a = Mod(x2 + z2);
            var aa = Mod(a * a);
            var b = Mod(x2 - z2);
            var bb = Mod(b * b);
            var e = Mod(aa - bb);
            var c = Mod(x3 + z3);
            var d = Mod(x3 - z3);
            var da = Mod(d * a);
            var cb = Mod(c * b);
            x3 = Mod((da + cb) * (da + cb));
            z3 = Mod(x1 * Mod((da - cb) * (da - cb)));
            x2 = Mod(aa * bb);
            z2 = Mod(e * Mod(aa + A24 * e));
        }

        if (!swap.IsZero)
        {
            (x2, x3) = (x3, x2);
            (z2, z3) = (z3, z2);
        }

        var result = Mod(x2 * BigInteger.ModPow(z2, P - 2, P));
        return Encode(result);
    }

    /// <summary>Приватный ключ X25519 (32 байта) с корректным clamping, как у <c>wg genkey</c>.</summary>
    public static byte[] GeneratePrivateKey() => Clamp(RandomNumberGenerator.GetBytes(32));

    public static byte[] PublicFromPrivate(byte[] privateKey) => ScalarMult(privateKey, BasePoint);

    private static byte[] Clamp(byte[] k)
    {
        k[0] &= 248;
        k[31] &= 127;
        k[31] |= 64;
        return k;
    }

    private static BigInteger Mod(BigInteger value)
    {
        var r = value % P;
        return r.Sign < 0 ? r + P : r;
    }

    private static BigInteger Decode(byte[] littleEndian)
    {
        // ВАЖНО: у BigInteger(byte[], isUnsigned) параметр isBigEndian по умолчанию false,
        // поэтому его нужно указывать явно — иначе число читается в обратном порядке.
        var be = new byte[littleEndian.Length + 1];
        for (var i = 0; i < littleEndian.Length; i++)
            be[littleEndian.Length - i] = littleEndian[i];
        return new BigInteger(be, isUnsigned: true, isBigEndian: true);
    }

    private static byte[] Encode(BigInteger value)
    {
        var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
        var little = new byte[32];
        for (var i = 0; i < bytes.Length && i < 32; i++)
            little[i] = bytes[bytes.Length - 1 - i];
        return little;
    }
}

/// <summary>Пара ключей WireGuard в base64 (как их ждут awg/wg).</summary>
public readonly record struct WireGuardKeyPair(string PrivateKey, string PublicKey)
{
    public static WireGuardKeyPair Generate()
    {
        var priv = X25519.GeneratePrivateKey();
        var pub = X25519.PublicFromPrivate(priv);
        return new WireGuardKeyPair(Convert.ToBase64String(priv), Convert.ToBase64String(pub));
    }

    public static string PublicFromPrivateBase64(string privateKeyBase64)
    {
        var priv = Convert.FromBase64String(privateKeyBase64);
        return Convert.ToBase64String(X25519.PublicFromPrivate(priv));
    }
}
