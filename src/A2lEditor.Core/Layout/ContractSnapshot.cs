using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Layout;

/// <summary>
/// S1-T23: 契约快照（spec §5.3-5/§5.3-6）。S4 记录文件只存原始值 + 快照；
/// 快照必须"换一版 A2L 也能读"——指纹三样齐全（哈希 + 对象计数 + 包版本），
/// 合同字段值类型平铺（<see cref="SnapshottedContract.Conversion"/> 是非多态的
/// <see cref="SnapshottedConversion"/>，多态判别符一旦改名快照就废）。
/// </summary>
public sealed record ContractSnapshot(
    [property: JsonPropertyName("contractSchemaVersion")] int ContractSchemaVersion,
    [property: JsonPropertyName("a2lSha256")] string A2lSha256,
    [property: JsonPropertyName("a2l")] A2lFingerprint A2l,
    [property: JsonPropertyName("packageVersion")] string PackageVersion,
    [property: JsonPropertyName("contracts")] IReadOnlyList<SnapshottedContract> Contracts);

/// <summary>
/// A2L 指纹：对象计数，不是行数——行数会因注释与排版变化，对象数才不会
/// （spec §5.3-5）。BlockCount = RECORD_LAYOUT + GROUP + MEMORY_SEGMENT +
/// 未识别块（UnknownBlock）四类模型块之和，定义钉死在这里。
/// </summary>
public sealed record A2lFingerprint(
    int MeasurementCount,
    int CharacteristicCount,
    int AxisPtsCount,
    int CompuMethodCount,
    int BlockCount);

/// <summary>快照里的一份合同（字段值平铺，脱离 A2L 自足）。</summary>
public sealed record SnapshottedContract(
    string ObjectName,
    string Category,
    string? CharacteristicKind,
    IReadOnlyList<ValueSegment> Segments,
    int TotalByteLength,
    string? DataType,
    bool BigEndian,
    string? Unit,
    string? Format,
    double? LowerLimit,
    double? UpperLimit,
    double? ExtLowerLimit,
    double? ExtUpperLimit,
    bool IsWritable,
    string AccessSource,
    SnapshottedConversion Conversion,
    AxisInfo? Axis,
    string? Comment,
    IReadOnlyList<ValueNote> Notes,
    int SourceLine);

/// <summary>
/// 换算的平铺形状——所有可能字段并排展开，<see cref="Kind"/> 只是普通字符串。
/// 不复用多态 <see cref="CompuConversion"/>：JSON 判别符改名/家族重构都不许影响
/// 三年前的快照读法（spec §5.3-5）。枚举值按 kind 取用，其余字段为 null。
/// </summary>
public sealed record SnapshottedConversion(
    string Kind,
    double? A, double? B, double? C, double? D, double? E, double? F,
    string? Formula,
    bool? NoInterpolation,
    bool? InterpolateBetween,
    IReadOnlyList<CompuAxisPoint>? Points,
    string? Keyword,
    string? RawBody);

/// <summary>
/// S1-T23: 快照编解码（spec §5.3-5）。硬要求：只靠快照也能 Decode——
/// <see cref="DecodeContracts"/> 产出脱离 A2L 的 <see cref="ValueContract"/>，
/// 其采集适配性一律"仅回放"（<see cref="AcquisitionSuitability.ReplayOnly"/>），
/// 不给能采集的假象。Encode 稳定顺序 + 固定缩进：同一 doc 两次 Encode 逐字节相同。
/// </summary>
public static class ContractSnapshotCodec
{
    /// <summary>快照 schema 版本，从 1 起；读到更高版本必须响亮失败（旧读法不许猜）。</summary>
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,                       // 固定缩进（2 空格），稳定输出
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        // F1 修复（评审 Important）：枚举一律字符串编码（如 "ConversionUnsupported"），
        // 绝不落数字——schema v1 定版后插入枚举成员（T22 补 AccessInferred 就是先例）
        // 会让数字错位静默错义，字符串形态对重排免疫；未知字符串读入时响亮失败。
        Converters = { new JsonStringEnumConverter() },
    };

    public static ContractSnapshot Build(A2lDocument doc, AcquisitionPlan plan)
    {
        var contracts = plan.Contracts.All.Select(FromContract).ToList();
        var fingerprint = new A2lFingerprint(
            MeasurementCount: doc.TotalMeasurementCount,
            CharacteristicCount: doc.TotalCharacteristicCount,
            AxisPtsCount: doc.Modules.Sum(m => m.AxisPts.Count),
            CompuMethodCount: doc.Modules.Sum(m => m.CompuMethods.Count),
            BlockCount: doc.Modules.Sum(m =>
                m.RecordLayouts.Count + m.Groups.Count +
                m.MemorySegmentList.Count + m.UnknownBlockList.Count));
        return new ContractSnapshot(
            CurrentSchemaVersion,
            // 内容哈希：对解析文本（doc.RawText）取 UTF-8 SHA-256，而不是文件字节——
            // 同一内容的 GB2312/UTF-8 转码件指纹不变；ASCII/无 BOM UTF-8 文件与文件哈希一致。
            Sha256OfText(doc.RawText),
            fingerprint,
            Asap2PackageApi.PackageVersion,
            contracts);
    }

    public static string Encode(ContractSnapshot s) => JsonSerializer.Serialize(s, JsonOptions);

    public static ContractSnapshot Decode(string json)
    {
        var snapshot = JsonSerializer.Deserialize<ContractSnapshot>(json, JsonOptions)
            ?? throw new FormatException("ContractSnapshot: JSON document is empty");
        if (snapshot.ContractSchemaVersion != CurrentSchemaVersion)
            throw new FormatException(
                $"ContractSnapshot: schema version {snapshot.ContractSchemaVersion} is not supported " +
                $"by this reader (v{CurrentSchemaVersion}); refusing to guess (spec §5.3-5)");
        if (snapshot.A2l is null || snapshot.Contracts is null)
            throw new FormatException("ContractSnapshot: fingerprint/contracts section missing");
        return snapshot;
    }

    /// <summary>与 Decode 相同的读取入口；名字留给 S4 记录文件语义。</summary>
    public static ContractSnapshot Import(string json) => Decode(json);

    /// <summary>
    /// spec §5.3-5 硬要求：只靠快照也能 Decode。产出脱离 A2L 的合同集——
    /// 合同的 <see cref="ValueContract.Suitability"/> 一律 ReplayOnly（只回放）。
    /// </summary>
    public static ContractSet DecodeContracts(string json)
    {
        var snapshot = Decode(json);
        return new ContractSet(snapshot.Contracts.Select(ToContract).ToList());
    }

    // ------------------------------------------------------------------
    // ValueContract → 快照（值类型平铺）
    // ------------------------------------------------------------------

    private static SnapshottedContract FromContract(ValueContract c) => new(
        c.ObjectName,
        c.Category.ToString(),
        c.CharacteristicKind,
        c.Segments,
        c.TotalByteLength,
        c.DataType?.ToString(),
        c.BigEndian,
        c.Unit,
        c.Format,
        c.LowerLimit,
        c.UpperLimit,
        c.ExtLowerLimit,
        c.ExtUpperLimit,
        c.IsWritable,
        c.AccessSource.ToString(),
        FromConversion(c.Conversion),
        c.Axis,
        c.Comment,
        c.Notes,
        c.SourceLine);

    private static SnapshottedConversion FromConversion(CompuConversion conversion) => conversion switch
    {
        IdenticalConversion => new SnapshottedConversion("identical",
            null, null, null, null, null, null, null, null, null, null, null, null),
        RatFuncConversion r => new SnapshottedConversion("rat-func",
            r.A, r.B, r.C, r.D, r.E, r.F, null, null, null, null, null, null),
        CoeffsLinearConversion l => new SnapshottedConversion("coeffs-linear",
            l.A, l.B, null, null, null, null, null, null, null, null, null, null),
        FormConversion f => new SnapshottedConversion("form",
            null, null, null, null, null, null, f.Formula, null, null, null, null, null),
        TabVerbConversion t => new SnapshottedConversion("tab-verb",
            null, null, null, null, null, null, null, t.NoInterpolation, t.InterpolateBetween, t.Points, null, null),
        UnsupportedConversion u => new SnapshottedConversion("unsupported",
            null, null, null, null, null, null, null, null, null, null, u.Keyword, u.RawBody),
        _ => throw new InvalidOperationException(
            $"ContractSnapshot: unknown conversion type {conversion.GetType().Name} (fail loud, spec §4.8)"),
    };

    // ------------------------------------------------------------------
    // 快照 → ValueContract（脱离 A2L，只回放）
    // ------------------------------------------------------------------

    private static ValueContract ToContract(SnapshottedContract s)
    {
        var conversion = ToConversion(s.Conversion);
        var notes = s.Notes is null
            ? new List<ValueNote>()
            : s.Notes.Select(n => new ValueNote(n.Cause, n.Message, n.Line)).ToList();
        var segments = s.Segments is null
            ? new List<ValueSegment>()
            : s.Segments.Select(seg => new ValueSegment(
                seg.Address, seg.ByteLength, seg.AddressExtension, seg.SourceOffset)).ToList();

        return new ValueContract(
            s.ObjectName,
            ParseEnum<A2lObjectCategory>(s.Category, "category"),
            s.CharacteristicKind,
            segments,
            s.TotalByteLength,
            ParseOptionalEnum<A2lDataType>(s.DataType, "dataType"),
            s.BigEndian,
            s.Unit,
            s.Format,
            s.LowerLimit,
            s.UpperLimit,
            s.ExtLowerLimit,
            s.ExtUpperLimit,
            s.IsWritable,
            ParseEnum<AccessSource>(s.AccessSource, "accessSource"),
            conversion,
            // §5.3-5：脱离 A2L 之后采集适配性无从判定——显式"仅回放"，不给采集假象。
            AcquisitionSuitability.ReplayOnly(s.TotalByteLength),
            s.Axis,
            s.Comment,
            notes,
            s.SourceLine);
    }

    private static CompuConversion ToConversion(SnapshottedConversion s)
    {
        if (s is null)
            throw new FormatException("ContractSnapshot: conversion section missing");
        return s.Kind switch
        {
            "identical" => new IdenticalConversion(),
            "rat-func" => new RatFuncConversion(
                Require(s.A, "A"), Require(s.B, "B"), Require(s.C, "C"),
                Require(s.D, "D"), Require(s.E, "E"), Require(s.F, "F")),
            "coeffs-linear" => new CoeffsLinearConversion(Require(s.A, "A"), Require(s.B, "B")),
            "form" => new FormConversion(
                s.Formula ?? throw MissingField("form", "formula")),
            "tab-verb" => new TabVerbConversion(
                s.NoInterpolation ?? throw MissingField("tab-verb", "noInterpolation"),
                s.Points ?? throw MissingField("tab-verb", "points"),
                s.InterpolateBetween ?? throw MissingField("tab-verb", "interpolateBetween")),
            "unsupported" => new UnsupportedConversion(
                s.Keyword ?? throw MissingField("unsupported", "keyword"),
                s.RawBody ?? throw MissingField("unsupported", "rawBody")),
            var kind => throw new FormatException(
                $"ContractSnapshot: unknown conversion kind '{kind}' (schema v{CurrentSchemaVersion})"),
        };
    }

    private static double Require(double? value, string field) =>
        value ?? throw new FormatException(
            $"ContractSnapshot: conversion field '{field}' missing (schema v{CurrentSchemaVersion})");

    private static FormatException MissingField(string kind, string field) => new(
        $"ContractSnapshot: conversion kind '{kind}' requires field '{field}' (schema v{CurrentSchemaVersion})");

    private static T ParseEnum<T>(string value, string field) where T : struct, Enum
    {
        if (Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(typeof(T), parsed))
            return parsed;
        throw new FormatException(
            $"ContractSnapshot: unknown {typeof(T).Name} '{value}' in field '{field}' (schema v{CurrentSchemaVersion})");
    }

    private static T? ParseOptionalEnum<T>(string? value, string field) where T : struct, Enum =>
        value is null ? null : ParseEnum<T>(value, field);

    // netstandard2.1 无 SHA256.HashData/Convert.ToHexString——手写等价实现
    //（大写十六进制、无分隔符，与 SampleFiles.Sha256 同口径）。
    private static string Sha256OfText(string text)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
        var sb = new StringBuilder(hash.Length * 2);
        foreach (var b in hash)
            sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }
}
