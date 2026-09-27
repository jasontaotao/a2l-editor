using System;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Layout;

/// <summary>
/// S1-T21: datatype → 字节长度与原始字节读写（spec §5.2 解码链的地基）。
/// 端序只认 MOD_COMMON 的 BYTE_ORDER（spec §4.7-a）：MSB_FIRST = big-endian，
/// MSB_LAST = little-endian；协议层 XCP 的 BYTE_ORDER 不参与解码。
/// </summary>
public static class ByteLayout
{
    /// <summary>A2L 标准宽度：UBYTE/SBYTE 1、UWORD/SWORD 2、ULONG/SLONG/FLOAT32 4、FLOAT64 8。</summary>
    public static int SizeOf(A2lDataType t) => t switch
    {
        A2lDataType.UBYTE or A2lDataType.SBYTE or A2lDataType.BOOLEAN => 1,
        A2lDataType.UWORD or A2lDataType.SWORD => 2,
        A2lDataType.ULONG or A2lDataType.SLONG => 4,
        A2lDataType.FLOAT32_IEEE => 4,
        A2lDataType.FLOAT64_IEEE => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(t), t, "unknown A2lDataType — extend the size table"),
    };

    /// <summary>按端序读出原始值（整数按无符号/有符号、浮点按 IEEE 位型）。</summary>
    internal static double ReadRaw(ReadOnlySpan<byte> bytes, A2lDataType t, bool bigEndian)
    {
        int size = SizeOf(t);
        if (bytes.Length < size)
            throw new DecodeException(MissingCause.NotAcquired,
                $"raw buffer too short: need {size} bytes for {t}, got {bytes.Length} (spec §4.8, never fake a value)");

        // 统一转成 little-endian 布局后走 BitConverter，避免按类型手写移位。
        Span<byte> le = stackalloc byte[8];
        if (bigEndian)
            for (int i = 0; i < size; i++)
                le[i] = bytes[size - 1 - i];
        else
            bytes.Slice(0, size).CopyTo(le);

        return t switch
        {
            A2lDataType.UBYTE => le[0],
            A2lDataType.SBYTE => (sbyte)le[0],
            A2lDataType.BOOLEAN => le[0] == 0 ? 0 : 1,
            A2lDataType.UWORD => BitConverter.ToUInt16(le),
            A2lDataType.SWORD => BitConverter.ToInt16(le),
            A2lDataType.ULONG => BitConverter.ToUInt32(le),
            A2lDataType.SLONG => BitConverter.ToInt32(le),
            A2lDataType.FLOAT32_IEEE => BitConverter.ToSingle(le),
            A2lDataType.FLOAT64_IEEE => BitConverter.ToDouble(le),
            _ => throw new ArgumentOutOfRangeException(nameof(t), t, "unknown A2lDataType"),
        };
    }

    /// <summary>把原始值按端序写进 buffer（Encode 用；整数四舍五入 + 量程守卫）。</summary>
    internal static void WriteRaw(double rawValue, A2lDataType t, bool bigEndian, Span<byte> buffer)
    {
        int size = SizeOf(t);
        if (buffer.Length < size)
            throw new ArgumentException($"buffer too small: need {size} bytes for {t}, got {buffer.Length}");

        Span<byte> le = stackalloc byte[8];
        switch (t)
        {
            case A2lDataType.UBYTE: le[0] = (byte)RoundInRange(rawValue, 0, byte.MaxValue, t); break;
            case A2lDataType.SBYTE: le[0] = (byte)(sbyte)RoundInRange(rawValue, sbyte.MinValue, sbyte.MaxValue, t); break;
            case A2lDataType.BOOLEAN: le[0] = (byte)RoundInRange(rawValue, 0, 1, t); break;
            case A2lDataType.UWORD: BitConverter.GetBytes((ushort)RoundInRange(rawValue, 0, ushort.MaxValue, t)).CopyTo(le); break;
            case A2lDataType.SWORD: BitConverter.GetBytes((short)RoundInRange(rawValue, short.MinValue, short.MaxValue, t)).CopyTo(le); break;
            case A2lDataType.ULONG: BitConverter.GetBytes((uint)RoundInRange(rawValue, 0, uint.MaxValue, t)).CopyTo(le); break;
            case A2lDataType.SLONG: BitConverter.GetBytes((int)RoundInRange(rawValue, int.MinValue, int.MaxValue, t)).CopyTo(le); break;
            case A2lDataType.FLOAT32_IEEE: BitConverter.GetBytes((float)rawValue).CopyTo(le); break;
            case A2lDataType.FLOAT64_IEEE: BitConverter.GetBytes(rawValue).CopyTo(le); break;
            default: throw new ArgumentOutOfRangeException(nameof(t), t, "unknown A2lDataType");
        }

        if (bigEndian)
            for (int i = 0; i < size; i++)
                buffer[i] = le[size - 1 - i];
        else
            le.Slice(0, size).CopyTo(buffer);
    }

    private static long RoundInRange(double value, long min, long max, A2lDataType t)
    {
        var rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        if (double.IsNaN(rounded) || rounded < min || rounded > max)
            throw new DecodeException(MissingCause.ConversionUnsupported,
                $"physical value {value} out of range [{min}, {max}] for {t} (spec §4.8, never clamp silently)");
        return (long)rounded;
    }
}
