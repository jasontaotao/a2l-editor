using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Serialization;

/// <summary>
/// 使用 System.Text.Json（JSON）和 LINQ to XML（XML）序列化/反序列化 A2lDocument。
/// JSON 路由直接委托给 JsonSerializer；XML 路由手动构建 XElement 树。
/// </summary>
internal sealed class A2lDocumentSerializer : IA2lDocumentSerializer
{
    // ====================================================================
    // JSON
    // ====================================================================

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true,
    };

    public string SerializeToJson(A2lDocument doc)
        => JsonSerializer.Serialize(doc, JsonOptions);

    public A2lDocument DeserializeFromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<A2lDocument>(json, JsonOptions)
                   ?? throw new InvalidOperationException("JSON deserialization returned null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"JSON deserialization failed at line {ex.LineNumber}, byte {ex.BytePositionInLine}: {ex.Message}", ex);
        }
    }

    // ====================================================================
    // XML
    // ====================================================================

    public string SerializeToXml(A2lDocument doc)
    {
        var xDoc = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), BuildDoc(doc));
        return xDoc.ToString();
    }

    public A2lDocument DeserializeFromXml(string xml)
    {
        try
        {
            var xDoc = XDocument.Parse(xml);
            return ParseDoc(xDoc.Root ?? throw new InvalidOperationException("XML root element missing."));
        }
        catch (System.Xml.XmlException ex)
        {
            throw new InvalidOperationException(
                $"XML deserialization failed at line {ex.LineNumber}, position {ex.LinePosition}: {ex.Message}", ex);
        }
    }

    // ---------------------------------------------------------------
    // XML 构建
    // ---------------------------------------------------------------

    private static XElement BuildDoc(A2lDocument doc) => new("A2lDocument",
        new XElement("Version", doc.Version.ToString()),
        new XElement("ProjectName", doc.ProjectName),
        new XElement("ProjectComment", doc.ProjectComment),
        new XElement("HeaderComment", doc.HeaderComment),
        doc.ModCommon is { } mc ? BuildModCommon(mc) : new XElement("ModCommon"),
        new XElement("Modules", doc.Modules.Select(BuildModule)),
        new XElement("RawText", doc.RawText),
        new XElement("SourceLineCount", doc.SourceLineCount),
        // S1-fix5b: 源版本数值原文与文件前导随 XML 往返（缺省不写节点，旧文档兼容）。
        doc.SourceVersionText is { Length: > 0 } ? new XElement("SourceVersionText", doc.SourceVersionText) : null,
        doc.SourcePreamble is { Length: > 0 } ? new XElement("SourcePreamble", doc.SourcePreamble) : null);

    private static XElement BuildModule(A2lModule m) => new("Module",
        new XElement("Name", m.Name),
        new XElement("Comment", m.Comment),
        new XElement("Measurements", m.Measurements.Select(BuildMeasurement)),
        new XElement("Characteristics", m.Characteristics.Select(BuildCharacteristic)),
        new XElement("AxisPts", m.AxisPts.Select(BuildAxisPts)),
        new XElement("CompuMethods", m.CompuMethods.Select(BuildCompuMethod)),
        new XElement("RecordLayouts", m.RecordLayouts.Select(BuildRecordLayout)),
        new XElement("Groups", m.Groups.Select(BuildGroup)),
        m.ModPar is { } mp ? new XElement("ModPar", mp) : new XElement("ModPar"),
        new XElement("AxisDescrEntries", m.AxisDescr.Select(BuildAxisDescr)),
        new XElement("UserRights", m.UserRights.Select(BuildUserRights)),
        new XElement("VersionInfo", m.VersionInfo.Select(BuildVersionInfo)),
        new XElement("AxisPtsX", m.AxisPtsX.Select(BuildAxisPtsX)),
        BuildMemorySegments(m.MemorySegments),
        // S1-T11: 对象级原文保真字段随 XML 往返。
        m.SourceText is { Length: > 0 } ? new XElement("SourceText", m.SourceText) : null,
        m.BodyTail is { Length: > 0 } ? new XElement("BodyTailText", m.BodyTail) : null,
        BuildLineRange(m.SourceLines));

    // S1-T5: MEMORY_SEGMENT 随 XML/JSON 往返。JSON 走 record 构造器自动映射；
    // XML 手工补齐。缺省（无段）不写节点，保持旧文档兼容。
    private static XElement? BuildMemorySegments(IReadOnlyList<A2lMemorySegment>? segs) =>
        segs is null || segs.Count == 0
            ? null
            : new XElement("MemorySegments", segs.Select(BuildMemorySegment));

    private static XElement BuildMemorySegment(A2lMemorySegment s) => new("MemorySegment",
        new XElement("Name", s.Name),
        new XElement("LongIdentifier", s.LongIdentifier),
        new XElement("MemoryType", s.MemoryType),
        new XElement("BankType", s.BankType),
        new XElement("Distribution", s.Distribution),
        new XElement("Address", $"0x{s.Address:X}"),
        new XElement("Size", $"0x{s.Size:X}"),
        new XElement("TailFlags", s.TailFlags.Select(t => new XElement("Flag", t))),
        // S1-T18: IfDataBlocks 只剩非 XCP 兜底份；IfDataXcp 与模块级同口径不持久化
        //（MemorySegment.SourceText 持久化兜住 emit 保真，语义重解析会重新挂载）。
        s.IfDataBlocks is { Count: > 0 }
            ? new XElement("IfDataBlocks", s.IfDataBlocks.Select(b =>
                new XElement("Block",
                    new XElement("BlockType", b.BlockType),
                    new XElement("RawText", b.RawText))))
            : null,
        s.SourceText is { Length: > 0 } ? new XElement("SourceText", s.SourceText) : null,
        s.BodyTail is { Length: > 0 } ? new XElement("BodyTailText", s.BodyTail) : null,
        BuildLineRange(s.SourceLines));

    private static XElement BuildMeasurement(A2lMeasurement v) => new("Measurement",
        new XElement("Name", v.Name),
        new XElement("LongIdentifier", v.LongIdentifier),
        new XElement("DataType", v.DataType.ToString()),
        new XElement("CompuMethod", v.CompuMethod),
        new XElement("Resolution", v.Resolution),
        new XElement("Accuracy", v.Accuracy),
        new XElement("LowerLimit", v.LowerLimit),
        new XElement("UpperLimit", v.UpperLimit),
        new XElement("EcuAddress", $"0x{v.EcuAddress:X}"),
        v.SourceText is { Length: > 0 } ? new XElement("SourceText", v.SourceText) : null,
        v.BodyTail is { Length: > 0 } ? new XElement("BodyTailText", v.BodyTail) : null,
        // S1-T11b: 卡片四属性随 XML 往返（JSON 走 record 构造器自动映射）。
        v.Format is not null ? new XElement("Format", v.Format) : null,
        v.ExtLowerLimit is not null ? new XElement("ExtLowerLimit", NumberText(v.ExtLowerLimit)) : null,
        v.ExtUpperLimit is not null ? new XElement("ExtUpperLimit", NumberText(v.ExtUpperLimit)) : null,
        v.IsReadOnly is not null ? new XElement("IsReadOnly", v.IsReadOnly) : null,
        BuildLineRange(v.SourceLines));

    private static XElement BuildCharacteristic(A2lCharacteristic v) => new("Characteristic",
        new XElement("Name", v.Name),
        new XElement("LongIdentifier", v.LongIdentifier),
        new XElement("Type", v.Type),
        new XElement("RecordLayout", v.RecordLayout),
        // S1-T12（§4.8）：位置项可空——缺失时不写元素，不冒充 0。
        v.EcuAddress is { } charAddr ? new XElement("EcuAddress", $"0x{charAddr:X}") : null,
        new XElement("LowerLimit", v.LowerLimit),
        new XElement("UpperLimit", v.UpperLimit),
        v.MaxDiff is not null ? new XElement("MaxDiff", v.MaxDiff) : null,
        v.Conversion is not null ? new XElement("Conversion", v.Conversion) : null,
        // S1-T9b: 轴归属 / MATRIX_DIM / FORMAT / 尾巴进 XML+JSON 往返。
        v.MatrixDim is { Length: > 0 }
            ? new XElement("MatrixDim", v.MatrixDim.Select(d => new XElement("Dim", d)))
            : null,
        v.Format is not null ? new XElement("Format", v.Format) : null,
        // S1-T11b: EXTENDED_LIMITS / CAL_ACCESS 随 XML 往返。
        v.ExtLowerLimit is not null ? new XElement("ExtLowerLimit", NumberText(v.ExtLowerLimit)) : null,
        v.ExtUpperLimit is not null ? new XElement("ExtUpperLimit", NumberText(v.ExtUpperLimit)) : null,
        v.CalAccessKind is not null ? new XElement("CalAccessKind", v.CalAccessKind) : null,
        v.CalAccessFlags.Count > 0
            ? new XElement("CalAccessFlags", v.CalAccessFlags.Select(f => new XElement("Flag", f)))
            : null,
        v.AxisDescrs.Count > 0
            ? new XElement("AxisDescrs", v.AxisDescrs.Select(BuildAxisDescr))
            : null,
        v.BodyTail.Count > 0
            ? new XElement("BodyTail", v.BodyTail.Select(t => new XElement("Token", t)))
            : null,
        v.SourceText is { Length: > 0 } ? new XElement("SourceText", v.SourceText) : null,
        BuildLineRange(v.SourceLines));

    private static XElement BuildAxisPts(A2lAxisPts v) => new("AxisPts",
        new XElement("Name", v.Name),
        new XElement("LongIdentifier", v.LongIdentifier),
        new XElement("RecordLayout", v.RecordLayout),
        v.EcuAddress is { } axisPtsAddr ? new XElement("EcuAddress", $"0x{axisPtsAddr:X}") : null,
        new XElement("InputQuantity", v.InputQuantity),
        new XElement("CompuMethod", v.CompuMethod),
        v.NumberOfAxisPts is { } axisPtsCount ? new XElement("NumberOfAxisPts", axisPtsCount) : null,
        new XElement("LowerLimit", v.LowerLimit),
        new XElement("UpperLimit", v.UpperLimit),
        v.SourceText is { Length: > 0 } ? new XElement("SourceText", v.SourceText) : null,
        v.BodyTail is { Length: > 0 } ? new XElement("BodyTailText", v.BodyTail) : null,
        // S1-T11b: FORMAT / EXTENDED_LIMITS 随 XML 往返。
        v.Format is not null ? new XElement("Format", v.Format) : null,
        v.ExtLowerLimit is not null ? new XElement("ExtLowerLimit", NumberText(v.ExtLowerLimit)) : null,
        v.ExtUpperLimit is not null ? new XElement("ExtUpperLimit", NumberText(v.ExtUpperLimit)) : null,
        BuildLineRange(v.SourceLines));

    private static XElement BuildAxisPtsX(A2lAxisPtsX v) => new("AxisPtsX",
        new XElement("Name", v.Name),
        new XElement("LongIdentifier", v.LongIdentifier),
        new XElement("RecordLayout", v.RecordLayout),
        v.EcuAddress is { } axisPtsXAddr ? new XElement("EcuAddress", $"0x{axisPtsXAddr:X}") : null,
        new XElement("InputQuantity", v.InputQuantity),
        new XElement("CompuMethod", v.CompuMethod),
        v.MaxAxisPoints is { } axisPtsXCount ? new XElement("MaxAxisPoints", axisPtsXCount) : null,
        new XElement("LowerLimit", v.LowerLimit),
        new XElement("UpperLimit", v.UpperLimit),
        BuildLineRange(v.SourceLines));

    private static XElement BuildCompuMethod(A2lCompuMethod v) => new("CompuMethod",
        new XElement("Name", v.Name),
        new XElement("LongIdentifier", v.LongIdentifier),
        new XElement("ConversionType", v.ConversionType),
        new XElement("Format", v.Format),
        new XElement("Unit", v.Unit),
        BuildConversion(v.Conversion),
        v.UnsupportedBody is { Length: > 0 } ? new XElement("UnsupportedBody", v.UnsupportedBody) : null,
        BuildLineRange(v.SourceLines));

    // S1-T20: Conversion 多态随 XML 往返（kind 判别符与 JSON 快照契约同一套名字）。
    private static XElement BuildConversion(CompuConversion conversion) => conversion switch
    {
        IdenticalConversion => new XElement("Conversion", new XAttribute("Kind", "identical")),
        RatFuncConversion r => new XElement("Conversion", new XAttribute("Kind", "rat-func"),
            new XElement("A", r.A), new XElement("B", r.B), new XElement("C", r.C),
            new XElement("D", r.D), new XElement("E", r.E), new XElement("F", r.F)),
        CoeffsLinearConversion l => new XElement("Conversion", new XAttribute("Kind", "coeffs-linear"),
            new XElement("A", l.A), new XElement("B", l.B)),
        FormConversion f => new XElement("Conversion", new XAttribute("Kind", "form"),
            new XElement("Formula", f.Formula)),
        TabVerbConversion t => new XElement("Conversion", new XAttribute("Kind", "tab-verb"),
            new XElement("NoInterpolation", t.NoInterpolation),
            new XElement("InterpolateBetween", t.InterpolateBetween),
            new XElement("Points", t.Points.Select(p =>
                new XElement("Point", new XAttribute("Raw", p.RawValue), new XAttribute("Text", p.Text))))),
        UnsupportedConversion u => new XElement("Conversion", new XAttribute("Kind", "unsupported"),
            new XElement("Keyword", u.Keyword),
            u.RawBody.Length > 0 ? new XElement("RawBody", u.RawBody) : null),
        _ => throw new InvalidOperationException($"unknown CompuConversion kind: {conversion.GetType().Name}"),
    };

    private static CompuConversion ParseConversion(XElement? e)
    {
        if (e is null)
            throw new InvalidOperationException("CompuMethod is missing its Conversion element");
        var kind = (string?)e.Attribute("Kind") ?? "";
        return kind switch
        {
            "identical" => new IdenticalConversion(),
            "rat-func" => new RatFuncConversion(
                Num(e, "A"), Num(e, "B"), Num(e, "C"), Num(e, "D"), Num(e, "E"), Num(e, "F")),
            "coeffs-linear" => new CoeffsLinearConversion(Num(e, "A"), Num(e, "B")),
            "form" => new FormConversion(e.Element("Formula")?.Value ?? ""),
            "tab-verb" => new TabVerbConversion(
                bool.Parse(e.Element("NoInterpolation")?.Value ?? "false"),
                e.Element("Points")?.Elements("Point").Select(p => new CompuAxisPoint(
                    double.Parse((string)p.Attribute("Raw")!, CultureInfo.InvariantCulture),
                    (string)p.Attribute("Text")!)).ToList() ?? new List<CompuAxisPoint>(),
                bool.Parse(e.Element("InterpolateBetween")?.Value ?? "false")),
            "unsupported" => new UnsupportedConversion(
                e.Element("Keyword")?.Value ?? "", e.Element("RawBody")?.Value ?? ""),
            _ => throw new InvalidOperationException($"unknown Conversion kind '{kind}'"),
        };

        static double Num(XElement parent, string name) =>
            double.Parse(parent.Element(name)?.Value ?? "0", CultureInfo.InvariantCulture);
    }

    private static XElement BuildRecordLayout(A2lRecordLayout v) => new("RecordLayout",
        new XElement("Name", v.Name),
        new XElement("Entries", v.Entries.Select(BuildRecordLayoutEntry)),
        v.SourceText is { Length: > 0 } ? new XElement("SourceText", v.SourceText) : null,
        v.BodyTail is { Length: > 0 } ? new XElement("BodyTailText", v.BodyTail) : null,
        BuildLineRange(v.SourceLines));

    private static XElement BuildRecordLayoutEntry(RecordLayoutEntry e) => new("Entry",
        new XElement("Keyword", e.Keyword),
        new XElement("Position", e.Position),
        new XElement("DataType", e.DataType),
        new XElement("IndexMode", e.IndexMode),
        new XElement("AddressingMode", e.AddressingMode),
        e.IndexIncr.HasValue ? new XElement("IndexIncr", e.IndexIncr.Value) : null,
        e.IndexDecr.HasValue ? new XElement("IndexDecr", e.IndexDecr.Value) : null);

    private static XElement BuildGroup(A2lGroup v) => new("Group",
        new XElement("Name", v.Name),
        new XElement("LongIdentifier", v.LongIdentifier),
        new XElement("IsRoot", v.IsRoot),
        new XElement("RefMeasurements", v.RefMeasurements.Select(r => new XElement("Ref", r))),
        new XElement("RefCharacteristics", v.RefCharacteristics.Select(r => new XElement("Ref", r))),
        v.SourceText is { Length: > 0 } ? new XElement("SourceText", v.SourceText) : null,
        v.BodyTail is { Length: > 0 } ? new XElement("BodyTailText", v.BodyTail) : null,
        BuildLineRange(v.SourceLines));

    private static XElement BuildModCommon(A2lModCommon v) => new("ModCommon",
        new XElement("Comment", v.Comment),
        new XElement("ByteOrder", v.ByteOrder.ToString()),
        v.DataSize.HasValue ? new XElement("DataSize", v.DataSize.Value) : null,
        v.AlignmentByteOrder.HasValue ? new XElement("AlignmentByteOrder", v.AlignmentByteOrder.Value.ToString()) : null,
        v.AlignmentOffset.HasValue ? new XElement("AlignmentOffset", v.AlignmentOffset.Value) : null,
        v.SourceText is { Length: > 0 } ? new XElement("SourceText", v.SourceText) : null,
        v.BodyTail is { Length: > 0 } ? new XElement("BodyTailText", v.BodyTail) : null,
        BuildLineRange(v.SourceLines));

    private static XElement BuildAxisDescr(A2lAxisDescr v) => new("AxisDescr",
        new XElement("Attribute", v.Attribute),
        new XElement("InputQuantity", v.InputQuantity),
        new XElement("Conversion", v.Conversion),
        v.MaxNumberOfAxisPoints is { } maxAxisPoints ? new XElement("MaxNumberOfAxisPoints", maxAxisPoints) : null,
        new XElement("LowerLimit", v.LowerLimit),
        new XElement("UpperLimit", v.UpperLimit),
        // S1-T9b: DEPOSIT/AXIS_PTS_REF/FORMAT 是 Task 23 快照必须带出的轴信息。
        v.Deposit is not null ? new XElement("Deposit", v.Deposit) : null,
        v.AxisPtsRef is not null ? new XElement("AxisPtsRef", v.AxisPtsRef) : null,
        v.Format is not null ? new XElement("Format", v.Format) : null,
        v.BodyTail.Count > 0
            ? new XElement("BodyTail", v.BodyTail.Select(t => new XElement("Token", t)))
            : null,
        v.SourceText is { Length: > 0 } ? new XElement("SourceText", v.SourceText) : null,
        BuildLineRange(v.SourceLines));

    private static XElement BuildUserRights(A2lUserRights v) => new("UserRights",
        new XElement("UserId", v.UserId),
        new XElement("ReadAccess", v.ReadAccess),
        new XElement("WriteAccess", v.WriteAccess),
        new XElement("AccessMethod", v.AccessMethod),
        BuildLineRange(v.SourceLines));

    private static XElement BuildVersionInfo(A2lVersionInfo v) => new("VersionInfo",
        new XElement("VersionNo", v.VersionNo),
        new XElement("Date", v.Date.ToString("o", CultureInfo.InvariantCulture)),
        new XElement("Vendor", v.Vendor),
        new XElement("Description", v.Description),
        BuildLineRange(v.SourceLines));

    private static XElement BuildLineRange(LineRange lr) =>
        new("SourceLines", new XElement("Start", lr.Start), new XElement("End", lr.End));

    // ---------------------------------------------------------------
    // XML 解析
    // ---------------------------------------------------------------

    // S1-T11: 可选的原文/尾巴文本节点（缺省 null，保持旧文档兼容）。
    private static string? SourceTextOf(XElement e) => e.Element("SourceText")?.Value;
    private static string? BodyTailTextOf(XElement e) => e.Element("BodyTailText")?.Value;

    private static A2lDocument ParseDoc(XElement root)
    {
        var version = Enum.Parse<A2lVersion>(
            root.Element("Version")?.Value ?? "V1_31", ignoreCase: true);
        var projectName = root.Element("ProjectName")?.Value ?? "";
        var projectComment = root.Element("ProjectComment")?.Value ?? "";
        var headerComment = root.Element("HeaderComment")?.Value ?? "";

        var mcElem = root.Element("ModCommon");
        var modCommon = mcElem?.Elements().Any() == true ? ParseModCommon(mcElem) : null;

        var modules = root.Element("Modules")?.Elements("Module").Select(ParseModule).ToList()
                      ?? new List<A2lModule>();

        var rawText = root.Element("RawText")?.Value ?? "";
        var sourceLineCount = (int?)root.Element("SourceLineCount") ?? 0;

        // S1-fix5b: XML 往返带回源版本文本与前导（缺节点 → null，保持旧档兼容）。
        return new A2lDocument(version, projectName, projectComment, headerComment,
            modCommon, modules, rawText, sourceLineCount,
            SourceVersionText: root.Element("SourceVersionText")?.Value,
            SourcePreamble: root.Element("SourcePreamble")?.Value);
    }

    private static A2lModule ParseModule(XElement elem)
    {
        var name = elem.Element("Name")?.Value ?? "";
        var comment = elem.Element("Comment")?.Value ?? "";

        var measurements = elem.Element("Measurements")
            ?.Elements("Measurement").Select(ParseMeasurement).ToList() ?? new List<A2lMeasurement>();
        var characteristics = elem.Element("Characteristics")
            ?.Elements("Characteristic").Select(ParseCharacteristic).ToList() ?? new List<A2lCharacteristic>();
        var axisPts = elem.Element("AxisPts")
            ?.Elements("AxisPts").Select(ParseAxisPts).ToList() ?? new List<A2lAxisPts>();
        var compuMethods = elem.Element("CompuMethods")
            ?.Elements("CompuMethod").Select(ParseCompuMethod).ToList() ?? new List<A2lCompuMethod>();
        var recordLayouts = elem.Element("RecordLayouts")
            ?.Elements("RecordLayout").Select(ParseRecordLayout).ToList() ?? new List<A2lRecordLayout>();
        var groups = elem.Element("Groups")
            ?.Elements("Group").Select(ParseGroup).ToList() ?? new List<A2lGroup>();

        var modPar = elem.Element("ModPar")?.Value;
        if (string.IsNullOrEmpty(modPar)) modPar = null;

        var axisDescr = elem.Element("AxisDescrEntries")
            ?.Elements("AxisDescr").Select(ParseAxisDescr).ToList() ?? new List<A2lAxisDescr>();
        var userRights = elem.Element("UserRights")
            ?.Elements("UserRights").Select(ParseUserRights).ToList() ?? new List<A2lUserRights>();
        var versionInfo = elem.Element("VersionInfo")
            ?.Elements("VersionInfo").Select(ParseVersionInfo).ToList() ?? new List<A2lVersionInfo>();
        var axisPtsX = elem.Element("AxisPtsX")
            ?.Elements("AxisPtsX").Select(ParseAxisPtsX).ToList() ?? new List<A2lAxisPtsX>();

        // S1-T5: XML 往返带上 MEMORY_SEGMENT（含内嵌 IF_DATA 原文）。
        var memorySegments = elem.Element("MemorySegments")
            ?.Elements("MemorySegment").Select(ParseMemorySegment).ToList();

        var sourceLines = ParseLineRange(elem.Element("SourceLines"));

        return new A2lModule(name, comment, measurements, characteristics, axisPts,
            compuMethods, recordLayouts, groups, modPar, axisDescr, userRights,
            versionInfo, axisPtsX, sourceLines, null, memorySegments,
            SourceTextOf(elem),
            BodyTailTextOf(elem));
    }

    private static A2lMemorySegment ParseMemorySegment(XElement e) => new(
        e.Element("Name")?.Value ?? "",
        e.Element("LongIdentifier")?.Value ?? "",
        e.Element("MemoryType")?.Value ?? "",
        e.Element("BankType")?.Value ?? "",
        e.Element("Distribution")?.Value ?? "",
        ParseHex(e.Element("Address")?.Value ?? "0x0"),
        ParseHex(e.Element("Size")?.Value ?? "0x0"),
        (e.Element("TailFlags")?.Elements("Flag").Select(x => x.Value)
            ?? Enumerable.Empty<string>()).ToList(),
        ParseLineRange(e.Element("SourceLines")),
        IfDataBlocks: e.Element("IfDataBlocks") is { } ib
            ? ib.Elements("Block").Select(b => new A2lUnknownBlock(
                b.Element("BlockType")?.Value ?? "",
                b.Element("RawText")?.Value ?? "",
                new LineRange(0, 0))).ToList()
            : null,
        SourceText: SourceTextOf(e),
        BodyTail: BodyTailTextOf(e));

    private static A2lMeasurement ParseMeasurement(XElement e) => new(
        e.Element("Name")?.Value ?? "",
        e.Element("LongIdentifier")?.Value ?? "",
        Enum.Parse<A2lDataType>(e.Element("DataType")?.Value ?? "UBYTE", ignoreCase: true),
        e.Element("CompuMethod")?.Value ?? "",
        e.Element("Resolution")?.Value ?? "",
        e.Element("Accuracy")?.Value ?? "",
        e.Element("LowerLimit")?.Value ?? "",
        e.Element("UpperLimit")?.Value ?? "",
        ParseHex(e.Element("EcuAddress")?.Value ?? "0"),
        ParseLineRange(e.Element("SourceLines")),
        SourceText: SourceTextOf(e),
        BodyTail: BodyTailTextOf(e),
        Format: e.Element("Format")?.Value,
        ExtLowerLimit: OptionalNumber(e.Element("ExtLowerLimit")?.Value),
        ExtUpperLimit: OptionalNumber(e.Element("ExtUpperLimit")?.Value),
        IsReadOnly: e.Element("IsReadOnly") is { } ro ? bool.Parse(ro.Value) : null);

    private static A2lCharacteristic ParseCharacteristic(XElement e) => new(
        e.Element("Name")?.Value ?? "",
        e.Element("LongIdentifier")?.Value ?? "",
        e.Element("Type")?.Value ?? "VALUE",
        e.Element("RecordLayout")?.Value ?? "",
        e.Element("EcuAddress") is { } charEcu ? (ulong?)ParseHex(charEcu.Value) : null,
        e.Element("LowerLimit")?.Value ?? "",
        e.Element("UpperLimit")?.Value ?? "",
        e.Element("MaxDiff")?.Value,
        e.Element("Conversion")?.Value,
        ParseLineRange(e.Element("SourceLines")),
        MatrixDim: e.Element("MatrixDim")?.Elements("Dim")
            .Select(x => uint.Parse(x.Value, CultureInfo.InvariantCulture)).ToArray(),
        Format: e.Element("Format")?.Value,
        AxisDescrs: e.Element("AxisDescrs")?.Elements("AxisDescr")
            .Select(ParseAxisDescr).ToList(),
        BodyTail: e.Element("BodyTail")?.Elements("Token")
            .Select(x => x.Value).ToList(),
        SourceText: SourceTextOf(e),
        ExtLowerLimit: OptionalNumber(e.Element("ExtLowerLimit")?.Value),
        ExtUpperLimit: OptionalNumber(e.Element("ExtUpperLimit")?.Value),
        CalAccessKind: e.Element("CalAccessKind")?.Value,
        CalAccessFlags: e.Element("CalAccessFlags")?.Elements("Flag")
            .Select(x => x.Value).ToList());

    private static A2lAxisPts ParseAxisPts(XElement e) => new(
        e.Element("Name")?.Value ?? "",
        e.Element("LongIdentifier")?.Value ?? "",
        e.Element("RecordLayout")?.Value ?? "",
        e.Element("EcuAddress") is { } axisPtsEcu ? (ulong?)ParseHex(axisPtsEcu.Value) : null,
        e.Element("InputQuantity")?.Value ?? "",
        e.Element("CompuMethod")?.Value ?? "",
        e.Element("NumberOfAxisPts") is { } axisPtsN
            ? (int?)int.Parse(axisPtsN.Value, CultureInfo.InvariantCulture) : null,
        e.Element("LowerLimit")?.Value ?? "",
        e.Element("UpperLimit")?.Value ?? "",
        ParseLineRange(e.Element("SourceLines")),
        SourceText: SourceTextOf(e),
        BodyTail: BodyTailTextOf(e),
        Format: e.Element("Format")?.Value,
        ExtLowerLimit: OptionalNumber(e.Element("ExtLowerLimit")?.Value),
        ExtUpperLimit: OptionalNumber(e.Element("ExtUpperLimit")?.Value));

    private static A2lAxisPtsX ParseAxisPtsX(XElement e) => new(
        e.Element("Name")?.Value ?? "",
        e.Element("LongIdentifier")?.Value ?? "",
        e.Element("RecordLayout")?.Value ?? "",
        e.Element("EcuAddress") is { } axisPtsXEcu ? (ulong?)ParseHex(axisPtsXEcu.Value) : null,
        e.Element("InputQuantity")?.Value ?? "",
        e.Element("CompuMethod")?.Value ?? "",
        e.Element("MaxAxisPoints") is { } axisPtsXN
            ? (int?)int.Parse(axisPtsXN.Value, CultureInfo.InvariantCulture) : null,
        e.Element("LowerLimit")?.Value ?? "",
        e.Element("UpperLimit")?.Value ?? "",
        ParseLineRange(e.Element("SourceLines")));

    private static A2lCompuMethod ParseCompuMethod(XElement e) => new(
        e.Element("Name")?.Value ?? "",
        e.Element("LongIdentifier")?.Value ?? "",
        e.Element("ConversionType")?.Value ?? "",
        e.Element("Format")?.Value ?? "",
        e.Element("Unit")?.Value ?? "",
        ParseConversion(e.Element("Conversion")),
        ParseLineRange(e.Element("SourceLines")),
        e.Element("UnsupportedBody")?.Value);

    private static A2lRecordLayout ParseRecordLayout(XElement e)
    {
        var name = e.Element("Name")?.Value ?? "";
        var entries = e.Element("Entries")
            ?.Elements("Entry").Select(ParseRecordLayoutEntry).ToList() ?? new List<RecordLayoutEntry>();
        return new A2lRecordLayout(name, entries, ParseLineRange(e.Element("SourceLines")),
            SourceTextOf(e), BodyTailTextOf(e));
    }

    private static RecordLayoutEntry ParseRecordLayoutEntry(XElement e)
    {
        ulong? indexIncr = e.Element("IndexIncr") is { } ii
            ? ulong.Parse(ii.Value, CultureInfo.InvariantCulture) : null;
        ulong? indexDecr = e.Element("IndexDecr") is { } id
            ? ulong.Parse(id.Value, CultureInfo.InvariantCulture) : null;

        return new RecordLayoutEntry(
            e.Element("Keyword")?.Value ?? "",
            int.Parse(e.Element("Position")?.Value ?? "0", CultureInfo.InvariantCulture),
            e.Element("DataType")?.Value ?? "",
            e.Element("IndexMode")?.Value ?? "",
            e.Element("AddressingMode")?.Value ?? "",
            indexIncr, indexDecr);
    }

    private static A2lGroup ParseGroup(XElement e) => new(
        e.Element("Name")?.Value ?? "",
        e.Element("LongIdentifier")?.Value ?? "",
        bool.Parse(e.Element("IsRoot")?.Value ?? "false"),
        (e.Element("RefMeasurements")?.Elements("Ref").Select(x => x.Value) ?? Enumerable.Empty<string>()).ToList(),
        (e.Element("RefCharacteristics")?.Elements("Ref").Select(x => x.Value) ?? Enumerable.Empty<string>()).ToList(),
        ParseLineRange(e.Element("SourceLines")),
        SourceText: SourceTextOf(e),
        BodyTail: BodyTailTextOf(e));

    private static A2lModCommon ParseModCommon(XElement e) => new(
        e.Element("Comment")?.Value ?? "",
        Enum.Parse<A2lByteOrder>(e.Element("ByteOrder")?.Value ?? "MSB_LAST", ignoreCase: true),
        e.Element("DataSize") is { } ds ? ulong.Parse(ds.Value, CultureInfo.InvariantCulture) : null,
        e.Element("AlignmentByteOrder") is { } abo ? Enum.Parse<A2lByteOrder>(abo.Value, ignoreCase: true) : null,
        e.Element("AlignmentOffset") is { } ao ? ulong.Parse(ao.Value, CultureInfo.InvariantCulture) : null,
        ParseLineRange(e.Element("SourceLines")),
        SourceTextOf(e),
        BodyTailTextOf(e));

    private static A2lAxisDescr ParseAxisDescr(XElement e) => new(
        e.Element("Attribute")?.Value ?? "",
        e.Element("InputQuantity")?.Value ?? "",
        e.Element("Conversion")?.Value ?? "",
        e.Element("MaxNumberOfAxisPoints") is { } maxAxisElem
            ? (ulong?)ulong.Parse(maxAxisElem.Value, CultureInfo.InvariantCulture) : null,
        e.Element("LowerLimit")?.Value ?? "",
        e.Element("UpperLimit")?.Value ?? "",
        ParseLineRange(e.Element("SourceLines")),
        e.Element("Deposit")?.Value,
        e.Element("AxisPtsRef")?.Value,
        e.Element("Format")?.Value,
        e.Element("BodyTail")?.Elements("Token").Select(x => x.Value).ToList(),
        SourceTextOf(e));

    private static A2lUserRights ParseUserRights(XElement e) => new(
        e.Element("UserId")?.Value ?? "",
        e.Element("ReadAccess")?.Value ?? "",
        e.Element("WriteAccess")?.Value ?? "",
        e.Element("AccessMethod")?.Value ?? "",
        ParseLineRange(e.Element("SourceLines")));

    private static A2lVersionInfo ParseVersionInfo(XElement e) => new(
        e.Element("VersionNo")?.Value ?? "",
        DateTime.Parse(e.Element("Date")?.Value ?? "2000-01-01", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        e.Element("Vendor")?.Value ?? "",
        e.Element("Description")?.Value ?? "",
        ParseLineRange(e.Element("SourceLines")));

    private static LineRange ParseLineRange(XElement? e)
    {
        if (e is null) return new LineRange(0, 0);
        var start = (int?)e.Element("Start") ?? 0;
        var end = (int?)e.Element("End") ?? 0;
        return new LineRange(start, end);
    }

    // ---------------------------------------------------------------
    // 辅助
    // ---------------------------------------------------------------

    // S1-T11b: EXTENDED_LIMITS 数值槽的 XML 文本编解码（invariant，往返稳定）。
    private static string NumberText(double? value) =>
        value?.ToString("R", CultureInfo.InvariantCulture) ?? "";

    private static double? OptionalNumber(string? text) =>
        string.IsNullOrEmpty(text)
            ? null
            : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static ulong ParseHex(string s)
    {
        if (string.IsNullOrEmpty(s))
            throw new ArgumentException("Hex address value is null or empty.", nameof(s));
        var clean = s.Trim().TrimStart('0', 'x', 'X');
        if (string.IsNullOrEmpty(clean))
            return 0; // "0x0" or "0" → valid zero address
        if (!ulong.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var addr))
            throw new FormatException($"Invalid hex address: '{s}' — expected format like 0x1000 or DEAD.");
        return addr;
    }
}
