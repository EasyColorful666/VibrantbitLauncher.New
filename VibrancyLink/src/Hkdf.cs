using System.Security.Cryptography;

namespace VibrancyLink;

/// <summary>
/// HKDF-SHA256（RFC 5869）的最小实现：Extract + Expand 两步。
/// .NET 自带 <c>HMACSHA256</c>，十几行就够了，不引第三方依赖。
/// </summary>
internal static class Hkdf
{
    public static byte[] DeriveKey(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, int length)
    {
        if (length <= 0)
            throw new ArgumentOutOfRangeException(nameof(length));

        // ===== Extract：PRK = HMAC(salt, IKM) =====
        var prk = new byte[32];

        if (salt.IsEmpty)
        {
            salt = new byte[32];   // 没给盐就补全零盐，RFC 允许
        }

        using (var extract = new HMACSHA256(salt.ToArray()))
        {
            prk = extract.ComputeHash(ikm.ToArray());
        }

        // ===== Expand：OKM = T(1) || T(2) || … 截到指定长度 =====
        var okm = new byte[length];
        var counter = 1;
        var offset = 0;
        var previous = Array.Empty<byte>();

        using var expand = new HMACSHA256(prk);

        while (offset < length)
        {
            var input = new byte[previous.Length + info.Length + 1];
            previous.CopyTo(input, 0);
            info.ToArray().CopyTo(input, previous.Length);
            input[^1] = (byte)counter++;

            previous = expand.ComputeHash(input);

            var take = Math.Min(previous.Length, length - offset);
            previous.AsSpan(0, take).CopyTo(okm.AsSpan(offset));
            offset += take;
        }

        CryptographicOperations.ZeroMemory(prk);
        return okm;
    }
}
