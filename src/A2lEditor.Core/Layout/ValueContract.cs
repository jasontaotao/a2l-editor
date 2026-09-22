using System;
using System.Collections.Generic;
using System.Globalization;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Layout;

/// <summary>
/// S1-T21: 解码链合同（spec §5.2/§5.3）——对象在 ECU 内存里占哪几个字节、
/// 原始↔物理怎么互相转换。解析期一次建好、之后只读、可并发读（§5.3-1）。
/// BitWidth/BitOffset 不上接口（§5.6 判据 3：真机 BIT_MASK 0 处、对象级 BIT_OFFSET
/// 0 处，无来源的字段上了接口就是骗下游）。
/// </summary>
public sealed class ValueContract
{
    private readonly FormExpression? _form;

    internal ValueContract(
        string objectName, A2lObjectCategory category, string? characteristicKind,
        IReadOnlyList<ValueSegment> segments, int totalByteLength,
        A2lDataType? dataType, bool bigEndian,
        string? unit, string? format,
        double? lowerLimit, double? upperLimit, double? extLowerLimit, double? extUpperLimit,
        bool isWritable, AccessSource accessSource,
        CompuConversion conversion, AcquisitionSuitability suitability,
        AxisInfo? axis, string? comment, List<ValueNote> notes, int sourceLine)
    {
        ObjectName = objectName;
        Category = category;
        CharacteristicKind = characteristicKind;
        Segments = segments;
        TotalByteLength = totalByteLength;
        DataType = dataType;
        BigEndian = bigEndian;
        Unit = unit;
        Format = format;
        LowerLimit = lowerLimit;
        UpperLimit = upperLimit;
        ExtLowerLimit = extLowerLimit;
        ExtUpperLimit = extUpperLimit;
        IsWritable = isWritable;
        AccessSource = accessSource;
        Conversion = conversion;
        Suitability = suitability;
        Axis = axis;
        Comment = comment;
        Notes = notes;
        SourceLine = sourceLine;

        // T20 parked 承接：FORM 公式在建合同时就求值一次——不支持的写法当场留
        // ConversionUnsupported note（§4.8：绝不静默返回 0/假值）。
        if (conversion is FormConversion { Formula: var formula })
        {
            try
            {
                _form = FormExpression.Parse(formula);
            }
            catch (FormNotSupportedException ex)
            {
                notes.Add(new ValueNote(
                    MissingCause.ConversionUnsupported,
                    $"FORM formula unsupported: {ex.Message} (spec §4.8)", sourceLine));
            }
        }
    }

    public string ObjectName { get; }
    public A2lObjectCategory Category { get; }
    public string? CharacteristicKind { get; }          // VALUE/CURVE/MAP/VAL_BLK（§5.5 第 2 条）
    public IReadOnlyList<ValueSegment> Segments { get; }
    public int TotalByteLength { get; }

    /// <summary>元素数据类型；缺 RECORD_LAYOUT/FNC_VALUES 供数时为 null（Decode 拒绝）。</summary>
    public A2lDataType? DataType { get; }

    /// <summary>来自 MOD_COMMON（§4.7-a），不是协议层；MSB_FIRST ⇔ true。</summary>
    public bool BigEndian { get; }

    public string? Unit { get; }
    public string? Format { get; }                      // Format 唯一来源：Task 11b
    public double? LowerLimit { get; }
    public double? UpperLimit { get; }
    public double? ExtLowerLimit { get; }
    public double? ExtUpperLimit { get; }
    public bool IsWritable { get; }
    public AccessSource AccessSource { get; }
    public CompuConversion Conversion { get; }
    public AcquisitionSuitability Suitability { get; }
    public AxisInfo? Axis { get; }

    /// <summary>值表本轮无数据源：显示"数字（TotalByteLength 等）+ 注释原文"并列（§5.5-3）。</summary>
    public string? Comment { get; }

    public IReadOnlyList<ValueNote> Notes { get; }

    /// <summary>对象声明在 A2L 里的起始行（报警定位用）。</summary>
    public int SourceLine { get; }

    /// <summary>原始字节 → 物理值。失败抛 <see cref="DecodeException"/>（绝不返回 0/假值，§4.8）。</summary>
    public double Decode(ReadOnlySpan<byte> raw)
    {
        if (DataType is not { } dataType)
            throw new DecodeException(MissingCause.ConversionUnsupported,
                $"object '{ObjectName}': element datatype unknown (RECORD_LAYOUT/FNC_VALUES missing), cannot decode");
        return DecodeValue(ByteLayout.ReadRaw(raw, dataType, BigEndian));
    }

    /// <summary>
    /// 文字换算出口：TAB_VERB 按表精确匹配返回文字；其余换算返回解码数值的
    /// 不变文化文本（卡片显示兜底）。
    /// </summary>
    public string DecodeText(ReadOnlySpan<byte> raw)
    {
        if (Conversion is TabVerbConversion table)
        {
            if (DataType is not { } dataType)
                throw new DecodeException(MissingCause.ConversionUnsupported,
                    $"object '{ObjectName}': element datatype unknown, cannot read raw value for text table");
            var rawValue = ByteLayout.ReadRaw(raw, dataType, BigEndian);
            foreach (var point in table.Points)
                if (point.RawValue == rawValue)
                    return point.Text;
            throw new DecodeException(MissingCause.ConversionUnsupported,
                $"raw value {rawValue} not in TAB_VERB table of '{ObjectName}' (spec §4.8, never invent a value)");
        }

        return Decode(raw).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>物理值 → 原始字节（S5 写回用）。失败抛 <see cref="DecodeException"/>。</summary>
    public void Encode(double physical, Span<byte> buffer)
    {
        if (DataType is not { } dataType)
            throw new DecodeException(MissingCause.ConversionUnsupported,
                $"object '{ObjectName}': element datatype unknown (RECORD_LAYOUT/FNC_VALUES missing), cannot encode");
        ByteLayout.WriteRaw(EncodeValue(physical), dataType, BigEndian, buffer);
    }

    private double DecodeValue(double rawValue) => Conversion switch
    {
        IdenticalConversion => rawValue,
        RatFuncConversion ratFunc => WrapFormula(() => CompuFormula.RatFunc(rawValue, ratFunc)),
        CoeffsLinearConversion linear => linear.A * rawValue + linear.B,
        FormConversion => _form is not null
            ? WrapForm(() => _form.Evaluate(rawValue))
            : throw new DecodeException(MissingCause.ConversionUnsupported,
                $"object '{ObjectName}': FORM formula unsupported, see Notes (spec §4.8)"),
        TabVerbConversion => throw new DecodeException(MissingCause.ConversionUnsupported,
            $"object '{ObjectName}': TAB_VERB is a textual mapping — use DecodeText (spec §5.3-3)"),
        UnsupportedConversion unsupported => throw new DecodeException(MissingCause.ConversionUnsupported,
            $"object '{ObjectName}': conversion '{unsupported.Keyword}' unsupported, body preserved verbatim: {unsupported.RawBody}"),
        _ => throw new DecodeException(MissingCause.ConversionUnsupported,
            $"object '{ObjectName}': unknown conversion type {Conversion.GetType().Name}"),
    };

    private double EncodeValue(double physical) => Conversion switch
    {
        IdenticalConversion => physical,
        RatFuncConversion ratFunc => WrapFormula(() => CompuFormula.InverseRatFunc(physical, ratFunc)),
        CoeffsLinearConversion linear => linear.A == 0
            ? throw new DecodeException(MissingCause.ConversionUnsupported,
                $"object '{ObjectName}': linear conversion A=0 has no inverse (spec §4.8)")
            : (physical - linear.B) / linear.A,
        FormConversion => _form is null
            ? throw new DecodeException(MissingCause.ConversionUnsupported,
                $"object '{ObjectName}': FORM formula unsupported, see Notes (spec §4.8)")
            : _form.IsInverseSupported
                ? WrapForm(() => _form.EvaluateInverse(physical))
                : throw new DecodeException(MissingCause.ConversionUnsupported,
                    $"object '{ObjectName}': FORM inverse not supported (formula not linear in one placeholder)"),
        TabVerbConversion => throw new DecodeException(MissingCause.ConversionUnsupported,
            $"object '{ObjectName}': TAB_VERB is a textual mapping — numeric write-back not supported (spec §4.8)"),
        UnsupportedConversion unsupported => throw new DecodeException(MissingCause.ConversionUnsupported,
            $"object '{ObjectName}': conversion '{unsupported.Keyword}' unsupported, cannot encode"),
        _ => throw new DecodeException(MissingCause.ConversionUnsupported,
            $"object '{ObjectName}': unknown conversion type {Conversion.GetType().Name}"),
    };

    private static double WrapFormula(Func<double> f)
    {
        try
        {
            return f();
        }
        catch (InvalidOperationException ex)
        {
            // CompuFormula 的退化/无逆根判定（§4.8）→ 解码链统一异常出口。
            throw new DecodeException(MissingCause.ConversionUnsupported, ex.Message);
        }
    }

    private static double WrapForm(Func<double> f)
    {
        try
        {
            return f();
        }
        catch (FormNotSupportedException ex)
        {
            throw new DecodeException(MissingCause.ConversionUnsupported, ex.Message);
        }
    }
}




