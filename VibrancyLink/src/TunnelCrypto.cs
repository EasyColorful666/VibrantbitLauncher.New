using System.Security.Cryptography;
using System.Text;

namespace VibrancyLink;

/// <summary>
/// 隧道握手：双方用联机码派生的 PSK 互相证明「持码」，再从 PSK + 双方随机数派生会话密钥。
///
/// <para>
/// 流程（全部明文帧，紧跟着切换加密）：
/// </para>
/// <list type="number">
/// <item>双方各发 HELLO（魔数 + 16 字节随机 nonce）；</item>
/// <item>双方各自算 <c>AUTH = HMAC-SHA256(PSK, "vlink-auth" ‖ nonceA ‖ nonceB)</c> 发给对方，校验不过就是码不对；</item>
/// <item>会话密钥 = <c>HKDF(PSK, nonceA ‖ nonceB)</c> → [盐A 4B | 盐B 4B | 会话密钥 32B]。</item>
/// </list>
///
/// <para>
/// 角色约定：A = 房主，B = 房客。双方共用同一把会话密钥，靠 4 字节方向盐区分
/// A→B 与 B→A 的 GCM nonce（不会重复）。收发必须能解开对方的包，绝不能给两侧配不同密钥。
/// </para>
/// </summary>
internal static class TunnelHandshake
{
    /// <summary>明文帧魔数：收到的数据报以它开头就是握手包，否则当加密数据。</summary>
    public const string Magic = "VBLK1";

    private const int NonceLength = 16;

    public static byte[] NewNonce() => RandomNumberGenerator.GetBytes(NonceLength);

    public static byte[] BuildHello(byte[] nonce)
    {
        var magic = Encoding.ASCII.GetBytes(Magic);
        var packet = new byte[magic.Length + nonce.Length];
        magic.CopyTo(packet, 0);
        nonce.CopyTo(packet, magic.Length);
        return packet;
    }

    public static bool TryReadHello(ReadOnlySpan<byte> data, out byte[] nonce)
    {
        nonce = Array.Empty<byte>();

        var magicLength = Encoding.ASCII.GetByteCount(Magic);

        if (data.Length != magicLength + NonceLength)
            return false;

        if (!Encoding.ASCII.GetString(data[..magicLength]).Equals(Magic, StringComparison.Ordinal))
            return false;

        nonce = data[magicLength..].ToArray();
        return true;
    }

    private static byte[] AuthBytes(byte[] nonceA, byte[] nonceB)
    {
        var label = "vlink-auth"u8.ToArray();
        var input = new byte[label.Length + nonceA.Length + nonceB.Length];
        label.CopyTo(input, 0);
        nonceA.CopyTo(input, label.Length);
        nonceB.CopyTo(input, label.Length + nonceA.Length);
        return input;
    }

    public static byte[] BuildAuth(byte[] psk, byte[] nonceA, byte[] nonceB)
    {
        using var hmac = new HMACSHA256(psk);
        return hmac.ComputeHash(AuthBytes(nonceA, nonceB));
    }

    public static bool VerifyAuth(byte[] psk, byte[] nonceA, byte[] nonceB, ReadOnlySpan<byte> auth)
    {
        using var hmac = new HMACSHA256(psk);
        return CryptographicOperations.FixedTimeEquals(auth, hmac.ComputeHash(AuthBytes(nonceA, nonceB)));
    }

    public static TunnelKeys DeriveKeys(byte[] psk, byte[] nonceA, byte[] nonceB)
    {
        var transcript = new byte[nonceA.Length + nonceB.Length];
        nonceA.CopyTo(transcript, 0);
        nonceB.CopyTo(transcript, nonceA.Length);

        var okm = Hkdf.DeriveKey(psk, transcript, "vlink-keys"u8, 4 + 4 + 32);

        return new TunnelKeys(
            okm.AsSpan(0, 4).ToArray(),          // A→B 方向盐
            okm.AsSpan(4, 4).ToArray(),          // B→A 方向盐
            okm.AsSpan(8, 32).ToArray());        // 双方共用的会话密钥
    }
}

/// <summary>会话密钥集合：A = 房主方向，B = 房客方向。</summary>
internal sealed record TunnelKeys(byte[] SaltA, byte[] SaltB, byte[] SessionKey)
{
    public byte[] SaltFor(bool isHost) => isHost ? SaltA : SaltB;

    public byte[] SaltForPeer(bool isHost) => isHost ? SaltB : SaltA;
}

/// <summary>
/// 逐包 AES-256-GCM 加解密。
///
/// <para>
/// 线上格式：[8 字节计数器 LE][密文][16 字节 tag]。
/// GCM nonce = 4 字节方向盐 + 8 字节计数器（单调递增，防重放：收到的计数器小于已见最大值就丢）。
/// </para>
/// </summary>
internal sealed class TunnelCrypto : IDisposable
{
    private const int TagSize = 16;
    private const int CounterSize = 8;

    private readonly AesGcm _aes;
    private readonly byte[] _sendSalt;
    private readonly byte[] _recvSalt;
    private ulong _sendCounter;
    private ulong _recvHighest;

    public TunnelCrypto(byte[] key, byte[] sendSalt, byte[] recvSalt)
    {
        _aes = new AesGcm(key, TagSize);
        _sendSalt = sendSalt;
        _recvSalt = recvSalt;
    }

    /// <summary>type + payload 一起加密，返回可直接上线的字节。</summary>
    public byte[] Encrypt(byte type, ReadOnlySpan<byte> payload)
    {
        var counter = ++_sendCounter;
        var plain = new byte[1 + payload.Length];
        plain[0] = type;
        payload.CopyTo(plain.AsSpan(1));

        var output = new byte[CounterSize + plain.Length + TagSize];
        WriteCounter(output, counter);

        Span<byte> nonce = stackalloc byte[12];
        BuildNonce(nonce, _sendSalt, counter);

        _aes.Encrypt(
            nonce,
            plain,
            output.AsSpan(CounterSize, plain.Length),
            output.AsSpan(^TagSize));

        CryptographicOperations.ZeroMemory(plain);
        return output;
    }

    /// <summary>解一个线上包；失败（篡改/重放/截断）返回 false。</summary>
    public bool TryDecrypt(ReadOnlySpan<byte> wire, out byte type, out byte[] payload)
    {
        type = 0;
        payload = Array.Empty<byte>();

        if (wire.Length < CounterSize + 1 + TagSize)
            return false;

        var counter = ReadCounter(wire);
        if (counter == 0 || counter <= _recvHighest)
            return false;   // 0 号留给未用；回退/重放的包直接丢

        Span<byte> nonce = stackalloc byte[12];
        BuildNonce(nonce, _recvSalt, counter);

        var plainLength = wire.Length - CounterSize - TagSize;
        var plain = new byte[plainLength];

        try
        {
            _aes.Decrypt(
                nonce,
                wire[CounterSize..^TagSize],
                wire[^TagSize..],
                plain);
        }
        catch (AuthenticationTagMismatchException)
        {
            return false;
        }

        _recvHighest = counter;
        type = plain[0];
        payload = plain[1..];
        return true;
    }

    private static void BuildNonce(Span<byte> nonce, byte[] salt, ulong counter)
    {
        salt.CopyTo(nonce);
        WriteCounter(nonce[4..], counter);
    }

    private static void WriteCounter(Span<byte> target, ulong value)
    {
        for (var i = 0; i < 8; i++)
            target[i] = (byte)(value >> (i * 8));
    }

    private static ulong ReadCounter(ReadOnlySpan<byte> source)
    {
        ulong value = 0;
        for (var i = 0; i < 8; i++)
            value |= (ulong)source[i] << (i * 8);

        return value;
    }

    public void Dispose() => _aes.Dispose();
}
