using System.Security.Cryptography;
using System.Text;

namespace VibrancyLink;

/// <summary>
/// 联机码：<c>V/ABCD-EFGH-JKLM-NPQR</c>。
///
/// <para>
/// 与启动器 EasyTier 的 <c>U/</c> 码同一套「base-34 + 整除 7 校验」算法（字符集 0-9A-Z 去掉 I/O、
/// 16 位、4-4-4-4 分组），但前缀不同、凭据派生不同 —— 两种房间互不通用，不会互相串网。
/// </para>
///
/// <para>
/// 凭据派生：128 位数值做 HKDF-SHA256 的输入材料，展开出
/// 房间 ID（16 字节，信令服务器用）与 PSK（32 字节，隧道加密用）。
/// 服务器只接触房间 ID 与 token，永远见不到 PSK 本身。
/// </para>
///
/// <para>
/// 解析器对输入很宽容：整句粘贴、夹带空白、漏连字符、把 I/O 看成 1/0 都能纠正；
/// 校验位不过就明确报「可能抄错了一位」。
/// </para>
/// </summary>
public sealed record VRoomCode
{
    /// <summary>字符集：0-9 + A-Z，去掉 I 与 O（手抄时最容易混）。</summary>
    public const string Alphabet = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    private const int DigitCount = 16;
    private const int Radix = 34;
    private const int ChecksumDivisor = 7;

    /// <summary>34^16 超过 ulong 上限，只能用 UInt128。</summary>
    private static readonly UInt128 Space = ComputeSpace();

    private VRoomCode(string code, UInt128 value, byte[] roomToken, byte[] psk)
    {
        Code = code;
        Value = value;
        RoomToken = roomToken;
        Psk = psk;
    }

    /// <summary>规范化后的联机码（大写、带连字符），可以直接发给别人。</summary>
    public string Code { get; }

    /// <summary>联机码背后的原始数值（日志排查用，输出前应掩码）。</summary>
    public UInt128 Value { get; }

    /// <summary>房间标识（16 字节）；信令服务器的房间表以此为键。</summary>
    public byte[] RoomToken { get; }

    /// <summary>房间口令（32 字节）；隧道加密与信令 token 都由它派生。</summary>
    public byte[] Psk { get; }

    /// <summary>信令服务器上的房间 ID（房间 token 的十六进制大写）。</summary>
    public string RoomId => Convert.ToHexString(RoomToken);

    /// <summary>信令鉴权 token：<c>HMAC-SHA256(PSK, "vlink-token")</c>。服务器见得到它，见不到 PSK。</summary>
    public string AuthToken
    {
        get
        {
            using var hmac = new HMACSHA256(Psk);
            return Convert.ToHexString(hmac.ComputeHash("vlink-token"u8.ToArray()));
        }
    }

    /// <summary>适合日志/界面显示的掩码（前后各 4 位，中间打码）。</summary>
    public string Masked => Code.Length < 10 ? Code : string.Concat(Code.AsSpan(0, 4), "…", Code.AsSpan(^4));

    // ===== 生成 =====

    /// <summary>随机造一个新联机码（先折进可表示空间，再抹掉余数满足整除校验）。</summary>
    public static VRoomCode Generate()
    {
        Span<byte> buffer = stackalloc byte[16];
        RandomNumberGenerator.Fill(buffer);

        UInt128 value = 0;
        foreach (var b in buffer)
            value = (value << 8) | b;

        value %= Space;
        value -= value % ChecksumDivisor;

        return FromValue(value);
    }

    // ===== 解析 =====

    /// <summary>
    /// 从任意文本解析联机码：转大写、纠正 I→1 / O→0、去掉空白后在文本里滑动找
    /// <c>V/</code> 开头的 16 位；连字符可有可无。
    /// </summary>
    public static bool TryParse(string? text, out VRoomCode? code, out string? error)
    {
        code = null;
        error = null;

        var normalized = Normalize(text);
        if (normalized.Length < 2 + DigitCount)
        {
            error = "联机码太短了。完整格式是 V/ 加 16 位字符，例如 V/ABCD-EFGH-JKLM-NPQR。";
            return false;
        }

        var compact = normalized.Replace("-", string.Empty);

        for (var start = 0; start + 2 + DigitCount <= compact.Length; start++)
        {
            if (compact[start] != 'V' || compact[start + 1] != '/')
                continue;

            if (TryReadDigits(compact.AsSpan(start + 2, DigitCount), out var value))
            {
                code = FromValue(value);
                return true;
            }

            error = "联机码核对不通过，可能抄错了一位。请让对方重新发一次，或直接从聊天记录里复制。";
            return false;
        }

        error = "没找到联机码（应当以 V/ 开头）。VibrancyLink 的房间码与 EasyTier 的 U/ 码不通用，请确认对方发的是哪一种。";
        return false;
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var builder = new StringBuilder(text.Length);
        foreach (var raw in text.Trim())
        {
            if (char.IsWhiteSpace(raw))
                continue;

            var c = char.ToUpperInvariant(raw);

            if (c == 'I')
                c = '1';
            else if (c == 'O')
                c = '0';

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static bool TryReadDigits(ReadOnlySpan<char> digits, out UInt128 value)
    {
        value = 0;

        if (digits.Length != DigitCount)
            return false;

        var scale = (UInt128)1;
        foreach (var c in digits)
        {
            var index = Alphabet.IndexOf(c);
            if (index < 0)
                return false;

            // 最左边一位是最低位（生成时「先取模再除」），这里按位加权
            value += (UInt128)index * scale;
            scale *= Radix;
        }

        return value % ChecksumDivisor == 0;
    }

    private static VRoomCode FromValue(UInt128 value)
    {
        Span<char> digits = stackalloc char[DigitCount];
        var rest = value;

        for (var i = 0; i < DigitCount; i++)
        {
            digits[i] = Alphabet[(int)(rest % Radix)];
            rest /= Radix;
        }

        var code = new StringBuilder(2 + DigitCount + 3);
        code.Append("V/");
        for (var i = 0; i < DigitCount; i++)
        {
            if (i == 4 || i == 8 || i == 12)
                code.Append('-');

            code.Append(digits[i]);
        }

        // 凭据：128 位大端数值 → HKDF → [房间 token 16B | PSK 32B]
        var okm = Hkdf.DeriveKey(
            ValueBytes(value),
            "VibrancyLink/v1"u8,
            "room-credentials"u8,
            48);

        return new VRoomCode(code.ToString(), value, okm[..16], okm[16..]);
    }

    /// <summary>
    /// 派生同一个 V/ 码对应的「独立语音房间」凭据。
    ///
    /// <para>
    /// 码字符串不变，方便把同一句话同时发给朋友当联机码和语音码；
    /// 但房间 ID、信令鉴权 token 与隧道 PSK 全部走另一组 HKDF 盐，
    /// 因此游戏联机房间与语音房间在信令服务器上是两个完全隔离的房间，
    /// 两条打洞隧道也各自独立，不会互相抢槽位或串流量。
    /// </para>
    /// </summary>
    public VRoomCode ForVoice()
    {
        var okm = Hkdf.DeriveKey(
            ValueBytes(Value),
            "VibrancyLink/voice-v1"u8,
            "voice-room-credentials"u8,
            48);

        return new VRoomCode(Code, Value, okm[..16], okm[16..]);
    }

    private static byte[] ValueBytes(UInt128 value)
    {
        var bytes = new byte[16];
        for (var i = 15; i >= 0; i--)
        {
            bytes[i] = (byte)(value & 0xFF);
            value >>= 8;
        }

        return bytes;
    }

    private static UInt128 ComputeSpace()
    {
        var space = (UInt128)1;
        for (var i = 0; i < DigitCount; i++)
            space *= Radix;

        return space;
    }
}
