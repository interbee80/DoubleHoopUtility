using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace DoubleHop.Core.Security;

/// <summary>
/// Строка, которая в JSON-файле проекта лежит зашифрованной через DPAPI
/// (CryptProtectData, привязка к текущей учётной записи Windows).
/// </summary>
public sealed class ProtectedString
{
    private const string DpapiPrefix = "dpapi:";
    private const string PlainPrefix = "plain:";

    /// <summary>Зашифрованное представление. Именно оно попадает в файл проекта.</summary>
    public string Payload { get; set; } = "";

    [JsonIgnore]
    public bool IsEmpty => string.IsNullOrEmpty(Payload);

    [JsonIgnore]
    public bool IsProtected => Payload.StartsWith(DpapiPrefix, StringComparison.Ordinal);

    public static ProtectedString FromPlain(string? plain) =>
        new() { Payload = SecretBox.Protect(plain ?? "") };

    public string Reveal() => SecretBox.Unprotect(Payload);

    public ProtectedString Clone() => new() { Payload = Payload };

    public override string ToString() => IsEmpty ? "" : "********";
}

/// <summary>DPAPI-обёртка (Windows) с безопасным фолбэком base64 вне Windows.</summary>
internal static class SecretBox
{
    private const string DpapiPrefix = "dpapi:";
    private const string PlainPrefix = "plain:";
    private const int CryptProtectUiForbidden = 0x1;

    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain))
            return "";

        var bytes = Encoding.UTF8.GetBytes(plain);

        if (!OperatingSystem.IsWindows())
            return PlainPrefix + Convert.ToBase64String(bytes);

        try
        {
            var input = new DataBlob(bytes);
            try
            {
                if (!CryptProtectData(ref input.Blob, "DoubleHop", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        CryptProtectUiForbidden, out var output))
                    throw new CryptographicException(Marshal.GetLastWin32Error());

                try
                {
                    return DpapiPrefix + Convert.ToBase64String(Extract(ref output));
                }
                finally
                {
                    FreeBlob(ref output);
                }
            }
            finally
            {
                input.Dispose();
            }
        }
        catch
        {
            // Урезанное окружение (например, песочница без криптопровайдера):
            // не теряем функциональность, но помечаем данные как незащищённые.
            return PlainPrefix + Convert.ToBase64String(bytes);
        }
    }

    public static string Unprotect(string payload)
    {
        if (string.IsNullOrEmpty(payload))
            return "";

        if (payload.StartsWith(PlainPrefix, StringComparison.Ordinal))
            return Encoding.UTF8.GetString(Convert.FromBase64String(payload[PlainPrefix.Length..]));

        if (!payload.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            return payload; // значение без префикса — считаем сырым

        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DPAPI-блоб можно расшифровать только на Windows.");

        var data = Convert.FromBase64String(payload[DpapiPrefix.Length..]);
        var input = new DataBlob(data);
        try
        {
            if (!CryptUnprotectData(ref input.Blob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out var output))
                throw new CryptographicException(Marshal.GetLastWin32Error());

            try
            {
                return Encoding.UTF8.GetString(Extract(ref output));
            }
            finally
            {
                FreeBlob(ref output);
            }
        }
        finally
        {
            input.Dispose();
        }
    }

    private static byte[] Extract(ref DATA_BLOB blob)
    {
        var result = new byte[blob.cbData];
        if (blob.cbData > 0 && blob.pbData != IntPtr.Zero)
            Marshal.Copy(blob.pbData, result, 0, blob.cbData);
        return result;
    }

    private static void FreeBlob(ref DATA_BLOB blob)
    {
        if (blob.pbData == IntPtr.Zero) return;

        for (var i = 0; i < blob.cbData; i++)
            Marshal.WriteByte(blob.pbData, i, 0);

        Marshal.FreeHGlobal(blob.pbData);
        blob = default;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    private sealed class DataBlob : IDisposable
    {
        public DATA_BLOB Blob;

        public DataBlob(byte[] data)
        {
            var ptr = data.Length > 0 ? Marshal.AllocHGlobal(data.Length) : IntPtr.Zero;
            if (ptr != IntPtr.Zero) Marshal.Copy(data, 0, ptr, data.Length);
            Blob = new DATA_BLOB { cbData = data.Length, pbData = ptr };
        }

        public void Dispose()
        {
            if (Blob.pbData == IntPtr.Zero) return;

            for (var i = 0; i < Blob.cbData; i++)
                Marshal.WriteByte(Blob.pbData, i, 0);

            Marshal.FreeHGlobal(Blob.pbData);
            Blob = default;
        }
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DATA_BLOB pDataOut);
}
