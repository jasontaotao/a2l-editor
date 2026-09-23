using System.Globalization;
using System.Linq;
using System.Text;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Serialization;

public sealed class A2lDocumentWriter : IA2lEmitter
{
    // S1-T12: SaveGuard 的参数化 emit 口子——正式写盘用的就是 A2lDocumentWriter 本体，
    // 测试里换一个"故意漏写属性"的实现即可让守卫红。
    public string EmitToString(A2lDocument doc)
    {
        using var sw = new StringWriter();
        WriteToString(doc, sw);
        return sw.ToString();
    }

    public void WriteToFile(A2lDocument doc, string path)
    {
        // v0.21 B5: 按源文件编码写回（标准编码可解析时）。CodePages-only
        // 编码（如 GB18030）无 provider 不可解析 → 回退 UTF-8，字符零丢失。
        using var sw = new StreamWriter(path, append: false, ResolveEncoding(doc.SourceEncoding, doc.SourceHasBom));
        WriteToString(doc, sw);
    }

    // 写回策略：仅对 Unicode 系编码（webName 以 "utf-" 开头且非 utf-8）做原编码写回——
    // UTF-16/32 源文件不再被转成 UTF-8。UTF-8 路径与所有其余编码（含被 UtfUnknown 对
    // 纯 ASCII 文件误检出的 gb18030）统一回退 UTF-8；两种路径的 BOM 均跟随源文件形态
    // （SourceHasBom，spec §11.8 存盘零差异）。S1-fix5a: 提为 internal 供 CLI map update
    // 的语义 emit 回退写盘复用（InternalsVisibleTo: A2lEditor.Cli）。
    internal static Encoding ResolveEncoding(string? sourceEncoding, bool sourceHasBom)
    {
        if (string.IsNullOrEmpty(sourceEncoding) ||
            sourceEncoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase) ||
            sourceEncoding.Equals("utf8", StringComparison.OrdinalIgnoreCase) ||
            !sourceEncoding.StartsWith("utf-", StringComparison.OrdinalIgnoreCase))
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: sourceHasBom);
        // 该分支只会收到 UtfUnknown/CLR 的标准 utf-* webName（utf-16/16le/16be/32/32le/32be），
        // GetEncoding 不可能抛 ArgumentException——原先的 catch 分支是死代码，已删除。
        return Encoding.GetEncoding(sourceEncoding);
    }

    public void WriteToString(A2lDocument doc, TextWriter sw)
    {
        // v0.8 NEW: byte-for-byte emit when RawText is preserved (1:1 read→save lock)
        // v0.21 C1: HasSemanticEdits 显式覆盖该短路——语义修改后必须走语义 emit，
        // 即便 RawText 仍保留原始文本（RawText 不再被销毁）。
        if (!string.IsNullOrEmpty(doc.RawText) && !doc.HasSemanticEdits)
        {
            sw.Write(doc.RawText);
            return;
        }

        // S1-fix5b: 语义 emit 先逐字输出文件前导（注释/CANAPE 头/空行），
        // RawText 为空（新建文档/反序列化重建）时行为与旧版完全一致。
        if (!string.IsNullOrEmpty(doc.SourcePreamble))
            sw.Write(doc.SourcePreamble);

        var versionText = !string.IsNullOrEmpty(doc.SourceVersionText)
            ? doc.SourceVersionText
            : MinorVersion(doc.Version).ToString(CultureInfo.InvariantCulture);
        sw.WriteLine($"ASAP2_VERSION 1 {versionText}");

        sw.Write("/begin PROJECT ");
        sw.Write(doc.ProjectName);
        sw.Write(' ');
        StringLiteralEscaper.EmitMultiLine(sw, doc.ProjectComment);
        sw.WriteLine();

        // v0.4: HEADER block (per project, if present)
        if (!string.IsNullOrEmpty(doc.HeaderComment))
        {
            sw.Write(" /begin HEADER ");
            StringLiteralEscaper.EmitMultiLine(sw, doc.HeaderComment);
            sw.WriteLine(" /end HEADER");
        }

        // v0.3: MOD_COMMON block (per project, if present)
        if (doc.ModCommon is not null)
        {
            WriteModCommon(sw, doc.ModCommon);
        }

        // v0.21 B1: 未建模块原样 emit（仅语义路径；RawText 短路不受影响）。
        foreach (var ub in doc.UnknownBlockList)
        {
            sw.WriteLine(ub.RawText);
        }

        foreach (var module in doc.Modules)
        {
            WriteModule(sw, module);
        }

        sw.WriteLine("/end PROJECT");
    }

    // S1-T11（spec §8.3）冻结写回规则：SourceText 非空 → 整块原文输出；否则走
    // 语义 emit，emit 完贴回 BodyTail。被编辑的对象由编辑入口把 SourceText 置 null。
    private static bool TryWriteSourceText(TextWriter sw, string? sourceText)
    {
        if (sourceText is not { Length: > 0 }) return false;
        sw.WriteLine(sourceText);
        return true;
    }

    private static void WriteBodyTail(TextWriter sw, string? bodyTail)
    {
        if (!string.IsNullOrEmpty(bodyTail)) sw.WriteLine(bodyTail);
    }

    // S1-T11b: EXTENDED_LIMITS 数值槽的 emit（"R" 保证往返稳定，invariant）。
    private static string NumberOrZero(double? value) =>
        value?.ToString("R", CultureInfo.InvariantCulture) ?? "0";

    private static void WriteEscapedString(TextWriter sw, string? s)
    {
        if (string.IsNullOrEmpty(s)) return;
        sw.Write('"');
        sw.Write(StringLiteralEscaper.Escape(s));
        sw.Write('"');
    }

    private static int MinorVersion(A2lVersion v) => v switch
    {
        A2lVersion.V1_31 => 31,
        A2lVersion.V1_6x => 61,
        _ => 31,
    };

    private static void WriteModCommon(TextWriter sw, A2lModCommon mc)
    {
        // S1-T11: 未编辑的 MOD_COMMON 整块原文输出。
        if (TryWriteSourceText(sw, mc.SourceText)) return;
        sw.Write("/begin MOD_COMMON ");
        StringLiteralEscaper.EmitMultiLine(sw, mc.Comment);
        sw.Write(' ');
        sw.Write("BYTE_ORDER ");
        sw.WriteLine(mc.ByteOrder == A2lByteOrder.MSB_LAST ? "MSB_LAST" : "MSB_FIRST");
        if (mc.DataSize.HasValue)
        {
            sw.Write(" DATA_SIZE ");
            sw.WriteLine(mc.DataSize.Value);
        }
        if (mc.AlignmentByteOrder.HasValue)
        {
            sw.Write(" ALIGNMENT_BYTE_ORDER ");
            sw.WriteLine(mc.AlignmentByteOrder.Value == A2lByteOrder.MSB_LAST ? "MSB_LAST" : "MSB_FIRST");
        }
        if (mc.AlignmentOffset.HasValue)
        {
            sw.Write(" ALIGNMENT_OFFSET ");
            sw.WriteLine(mc.AlignmentOffset.Value);
        }
        WriteBodyTail(sw, mc.BodyTail);
        sw.WriteLine("/end MOD_COMMON");
    }

    private static void WriteModule(TextWriter sw, A2lModule module)
    {
        // S1-T11 说明：MODULE 的 SourceText 已随模型捕获，但这里不做模块级
        // 整块短路——模块是容器，其子对象可被编辑入口（WithEditedAddress / 合并）
        // 单独替换，而模块级没有对应的编辑入口去清 SourceText；短路会静默
        // 掩盖子对象编辑（正是 §13 风险表那一格）。保真由子对象各自的
        // SourceText/BodyTail 承担。
        sw.Write("/begin MODULE ");
        sw.Write(module.Name);
        sw.Write(' ');
        StringLiteralEscaper.EmitMultiLine(sw, module.Comment);
        sw.WriteLine();

        // v0.3 + S1-T5: MOD_PAR 是容器。没有 MEMORY_SEGMENT 时保持原单行形式
        //（BmsModel 逐字节往返不漂）；有段时展开为容器形式。
        if (module.MemorySegmentList.Count > 0)
        {
            sw.Write("/begin MOD_PAR ");
            StringLiteralEscaper.EmitMultiLine(sw, module.ModPar);
            sw.WriteLine();
            foreach (var seg in module.MemorySegmentList) WriteMemorySegment(sw, seg);
            sw.WriteLine("/end MOD_PAR");
        }
        else if (module.ModPar is not null)
        {
            sw.Write("/begin MOD_PAR ");
            StringLiteralEscaper.EmitMultiLine(sw, module.ModPar);
            sw.WriteLine(" /end MOD_PAR");
        }

        // Existing per-block writes (MEASUREMENT, CHARACTERISTIC, etc.) preserved from v0.1.1
        foreach (var meas in module.Measurements) WriteMeasurement(sw, meas);
        foreach (var ch in module.Characteristics) WriteCharacteristic(sw, ch);
        foreach (var ap in module.AxisPts) WriteAxisPts(sw, ap);
        foreach (var ax in module.AxisPtsX) WriteAxisPtsX(sw, ax);
        foreach (var cm in module.CompuMethods) WriteCompuMethod(sw, cm);
        foreach (var rl in module.RecordLayouts) WriteRecordLayout(sw, rl);
        foreach (var gr in module.Groups) WriteGroup(sw, gr);
        foreach (var ad in module.AxisDescr) WriteAxisDescr(sw, ad);
        foreach (var ur in module.UserRights) WriteUserRights(sw, ur);
        foreach (var vi in module.VersionInfo) WriteVersionInfo(sw, vi);

        // S1-T13: IF_DATA XCP 已建模；未编辑时整块原文输出（spec §8.3），保证语义
        // emit 的 /begin IF_DATA 计数与源文一致（UnmodeledContentPreservedGuardTests）。
        if (module.IfDataXcp is { SourceText.Length: > 0 })
            sw.WriteLine(module.IfDataXcp.SourceText);

        // v0.21 B1: 未建模块（IF_DATA 等）原样 emit，防止语义保存丢数据。
        foreach (var ub in module.UnknownBlockList)
        {
            sw.WriteLine(ub.RawText);
        }

        sw.WriteLine("/end MODULE");
    }

    // S1-T5: MEMORY_SEGMENT 按位置序 emit；TailFlags 逐个原样写。S1-T18 起内嵌
    // IF_DATA XCP 结构化：未编辑时整块原文输出（§8.3，与模块级同口径）；非 XCP
    // 的内嵌块仍走 ub.RawText 原样 emit。
    private static void WriteMemorySegment(TextWriter sw, A2lMemorySegment s)
    {
        if (TryWriteSourceText(sw, s.SourceText)) return;
        sw.WriteLine("/begin MEMORY_SEGMENT");
        sw.Write("  ");
        sw.Write(s.Name);
        sw.Write(' ');
        // LongIdentifier 可合法为空串（真机 CALROM 的 longId 就是 ""）——
        // EmitMultiLine 对空串不写引号会导致重解析缺项，这里显式成对输出。
        sw.Write('"');
        if (s.LongIdentifier.Length > 0) sw.Write(StringLiteralEscaper.Escape(s.LongIdentifier));
        sw.Write('"');
        sw.WriteLine();
        sw.Write("  ");
        sw.Write(s.MemoryType);
        sw.Write(' ');
        sw.Write(s.BankType);
        sw.Write(' ');
        sw.Write(s.Distribution);
        sw.Write(" 0x");
        sw.Write(s.Address.ToString("X"));
        sw.Write(" 0x");
        sw.Write(s.Size.ToString("X"));
        foreach (var flag in s.TailFlags)
        {
            sw.Write(' ');
            sw.Write(flag);
        }
        sw.WriteLine();
        if (s.IfDataXcp is { SourceText.Length: > 0 })
            sw.WriteLine(s.IfDataXcp.SourceText);
        foreach (var ub in s.IfDataBlocks ?? Array.Empty<A2lUnknownBlock>())
        {
            sw.WriteLine(ub.RawText);
        }
        WriteBodyTail(sw, s.BodyTail);
        sw.WriteLine("/end MEMORY_SEGMENT");
    }

    private static void WriteMeasurement(TextWriter sw, A2lMeasurement m)
    {
        // S1-T11: 未编辑 → 整块原文（FORMAT 等未建模属性原样保留）。
        if (TryWriteSourceText(sw, m.SourceText)) return;
        // S1-T25-fix3（defect A）：语义 emit 按真机书写序多行输出——单行压扁曾把
        // 被编辑块排版毁掉。缩进对齐真机（965/965 统一）：属性行 6 空格，/end 4 空格。
        // emit 顺序冻结（S1-T11b brief Step 4）：位置参数 → ECU_ADDRESS →
        // EXTENDED_LIMITS → FORMAT → READONLY → BodyTail。
        sw.Write("/begin MEASUREMENT ");
        sw.Write(m.Name);
        sw.Write(' ');
        WriteEscapedString(sw, m.LongIdentifier);
        sw.WriteLine();
        sw.Write("      ");
        sw.Write(m.DataType);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(m.CompuMethod)) sw.Write(m.CompuMethod);
        sw.Write(' ');
        sw.Write(m.Resolution);
        sw.Write(' ');
        sw.Write(m.Accuracy);
        sw.Write(' ');
        sw.Write(m.LowerLimit);
        sw.Write(' ');
        sw.Write(m.UpperLimit);
        sw.WriteLine();
        if (m.EcuAddress != 0 || !string.IsNullOrEmpty(m.EcuAddressText))
        {
            sw.Write("      ECU_ADDRESS ");
            if (!string.IsNullOrEmpty(m.EcuAddressText)) sw.Write(m.EcuAddressText);
            else { sw.Write("0x"); sw.Write(m.EcuAddress.ToString("X")); }
            sw.WriteLine();
        }
        // Fix round 1 MINOR-1：EXTENDED_LIMITS 两侧都在场才 emit（解析端 all-or-nothing
        // 的镜像；单侧值不虚构 "0" 补位）。
        if (m.ExtLowerLimit is not null && m.ExtUpperLimit is not null)
        {
            sw.Write("      EXTENDED_LIMITS ");
            sw.Write(NumberOrZero(m.ExtLowerLimit));
            sw.Write(' ');
            sw.Write(NumberOrZero(m.ExtUpperLimit));
            sw.WriteLine();
        }
        if (m.Format is not null) { sw.Write("      FORMAT "); WriteEscapedString(sw, m.Format); sw.WriteLine(); }
        if (m.IsReadOnly == true) sw.WriteLine("      READONLY");
        WriteBodyTail(sw, m.BodyTail);
        sw.WriteLine("    /end MEASUREMENT");
    }
    private static void WriteCharacteristic(TextWriter sw, A2lCharacteristic c)
    {
        // S1-T11: 未编辑 → 整块原文。
        if (TryWriteSourceText(sw, c.SourceText)) return;
        // S1-T25-fix3（defect A）：真机书写序多行 emit（T4 纪律：Type EcuAddress
        // RecordLayout [MaxDiff] [Conversion] LowerLimit UpperLimit；属性行 6 空格、
        // /end 4 空格，1377/1377 统一）。旧实现压成单行且把 Lower/Upper 排在
        // MaxDiff/Conversion 之前——解析器两种顺序都接，但与真机排版不一致；
        // 地址 emit 补 0x 前缀对齐真机书写。
        sw.Write("/begin CHARACTERISTIC ");
        sw.Write(c.Name);
        sw.Write(' ');
        WriteEscapedString(sw, c.LongIdentifier);
        sw.WriteLine();
        sw.Write("      ");
        sw.Write(c.Type);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(c.EcuAddressText)) sw.Write(c.EcuAddressText);
        else if (c.EcuAddress is { } charAddr) { sw.Write("0x"); sw.Write(charAddr.ToString("X")); }
        sw.Write(' ');
        if (!string.IsNullOrEmpty(c.RecordLayout)) sw.Write(c.RecordLayout);
        if (c.MaxDiff is not null) { sw.Write(' '); sw.Write(c.MaxDiff); }
        if (c.Conversion is not null) { sw.Write(' '); sw.Write(c.Conversion); }
        sw.Write(' ');
        sw.Write(c.LowerLimit);
        sw.Write(' ');
        sw.Write(c.UpperLimit);
        sw.WriteLine();
        if (c.ExtLowerLimit is not null && c.ExtUpperLimit is not null)
        {
            sw.Write("      EXTENDED_LIMITS ");
            sw.Write(NumberOrZero(c.ExtLowerLimit));
            sw.Write(' ');
            sw.Write(NumberOrZero(c.ExtUpperLimit));
            sw.WriteLine();
        }
        // S1-T9b: 对象级 FORMAT（已建模就不许在 emit 路径丢）。
        // S1-T11b: emit 顺序冻结（brief Step 4）——EXTENDED_LIMITS → FORMAT →
        // CAL_ACCESS，随后 MATRIX_DIM → AXIS_DESCR → BodyTail（T9b 冻结序）。
        if (c.Format is not null) { sw.Write("      FORMAT "); WriteEscapedString(sw, c.Format); sw.WriteLine(); }
        if (c.CalAccessKind is not null)
        {
            sw.Write("      CAL_ACCESS ");
            sw.Write(c.CalAccessKind);
            foreach (var flag in c.CalAccessFlags) { sw.Write(' '); sw.Write(flag); }
            sw.WriteLine();
        }

        if (c.MatrixDim is { Length: > 0 })
        {
            sw.Write("      MATRIX_DIM");
            foreach (var dim in c.MatrixDim) { sw.Write(' '); sw.Write(dim); }
            sw.WriteLine();
        }
        foreach (var axis in c.AxisDescrs) WriteAxisDescr(sw, axis);
        WriteBodyTail(sw, c.BodyTail);
        sw.WriteLine("    /end CHARACTERISTIC");
    }
    private static void WriteAxisPts(TextWriter sw, A2lAxisPts a)
    {
        // S1-T11: 未编辑 → 整块原文；编辑过 → 语义 emit + BodyTail 贴回。
        if (TryWriteSourceText(sw, a.SourceText)) return;
        // S1-T25-fix3（defect A）：真机书写序多行 emit（T4 纪律：EcuAddress
        // InputQuantity RecordLayout CompuMethod NumberOfAxisPts Lower Upper）。
        // 旧实现把 RecordLayout 排在地址前——重解析时地址槽被标识符占据（重解析
        // 必然 STALE，SaveGuard 拦截）；布局也压成单行。地址 emit 补 0x 前缀对齐真机。
        // 真机 MaxDiff 槽位未建模（T4 冻结裁决：不加字段只修解析），语义 emit 不携带。
        sw.Write("/begin AXIS_PTS ");
        sw.Write(a.Name);
        sw.Write(' ');
        WriteEscapedString(sw, a.LongIdentifier);
        sw.WriteLine();
        sw.Write("      ");
        if (!string.IsNullOrEmpty(a.EcuAddressText)) sw.Write(a.EcuAddressText);
        else if (a.EcuAddress is { } addr) { sw.Write("0x"); sw.Write(addr.ToString("X")); }
        sw.Write(' ');
        if (!string.IsNullOrEmpty(a.InputQuantity)) sw.Write(a.InputQuantity);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(a.RecordLayout)) sw.Write(a.RecordLayout);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(a.CompuMethod)) sw.Write(a.CompuMethod);
        sw.Write(' ');
        if (a.NumberOfAxisPts is { } axisPointCount) sw.Write(axisPointCount);
        sw.Write(' ');
        sw.Write(a.LowerLimit);
        sw.Write(' ');
        sw.Write(a.UpperLimit);
        sw.WriteLine();
        // S1-T11b: emit 顺序固定（brief Step 4）——EXTENDED_LIMITS → FORMAT → BodyTail。
        if (a.ExtLowerLimit is not null && a.ExtUpperLimit is not null)
        {
            sw.Write("      EXTENDED_LIMITS ");
            sw.Write(NumberOrZero(a.ExtLowerLimit));
            sw.Write(' ');
            sw.Write(NumberOrZero(a.ExtUpperLimit));
            sw.WriteLine();
        }
        if (a.Format is not null) { sw.Write("      FORMAT "); WriteEscapedString(sw, a.Format); sw.WriteLine(); }
        WriteBodyTail(sw, a.BodyTail);
        sw.WriteLine("    /end AXIS_PTS");
    }
    private static void WriteAxisPtsX(TextWriter sw, A2lAxisPtsX a)
    {
        sw.Write("/begin AXIS_PTS_X ");
        sw.Write(a.Name);
        sw.Write(' ');
        WriteEscapedString(sw, a.LongIdentifier);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(a.RecordLayout)) sw.Write(a.RecordLayout);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(a.EcuAddressText)) sw.Write(a.EcuAddressText);
        else if (a.EcuAddress is { } addr) sw.Write(addr.ToString("X"));
        sw.Write(' ');
        if (!string.IsNullOrEmpty(a.InputQuantity)) sw.Write(a.InputQuantity);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(a.CompuMethod)) sw.Write(a.CompuMethod);
        sw.Write(' ');
        if (a.MaxAxisPoints is { } maxAxisPoints) sw.Write(maxAxisPoints);
        sw.Write(' ');
        sw.Write(a.LowerLimit);
        sw.Write(' ');
        sw.Write(a.UpperLimit);
        sw.WriteLine();
        sw.WriteLine("/end AXIS_PTS_X");
    }

    private static void WriteCompuMethod(TextWriter sw, A2lCompuMethod c)
    {
        sw.Write("/begin COMPU_METHOD ");
        sw.Write(c.Name);
        sw.Write(' ');
        WriteEscapedString(sw, c.LongIdentifier);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(c.ConversionType)) sw.Write(c.ConversionType);
        sw.Write(' ');
        WriteEscapedString(sw, c.Format);
        sw.Write(' ');
        WriteEscapedString(sw, c.Unit);
        sw.WriteLine();

        // S1-T20: 换算主体按 Conversion 多态生成；UnsupportedBody 只承载"建模换算之外
        // 的尾巴"（如 RAT_FUNC 后的 EXTENDED_LIMITS），二者互不挤掉——T10 fix1 口径。
        // TAB_INH / 畸形 COEFFS / 未知类型落 UnsupportedConversion，原样贴回 RawBody，
        // 不伪造 COEFFS（T10 fix2 口径）。
        switch (c.Conversion)
        {
            case RatFuncConversion r:
                sw.Write(" COEFFS ");
                WriteNumber(sw, r.A); sw.Write(' ');
                WriteNumber(sw, r.B); sw.Write(' ');
                WriteNumber(sw, r.C); sw.Write(' ');
                WriteNumber(sw, r.D); sw.Write(' ');
                WriteNumber(sw, r.E); sw.Write(' ');
                WriteNumber(sw, r.F);
                sw.WriteLine();
                break;
            case CoeffsLinearConversion l:
                sw.Write(" COEFFS_LINEAR ");
                WriteNumber(sw, l.A); sw.Write(' ');
                WriteNumber(sw, l.B);
                sw.WriteLine();
                break;
            case FormConversion f:
                sw.Write(" FORM ");
                WriteEscapedString(sw, f.Formula);
                sw.WriteLine();
                break;
            case TabVerbConversion { Points.Count: > 0 } t:
                // 裸计数写法：n v1 "t1" v2 "t2" …
                sw.Write(t.Points.Count);
                foreach (var p in t.Points)
                {
                    sw.Write(' ');
                    sw.Write(p.RawValue.ToString(CultureInfo.InvariantCulture));
                    sw.Write(' ');
                    WriteEscapedString(sw, p.Text);
                }
                sw.WriteLine();
                break;
            case UnsupportedConversion { RawBody.Length: > 0 } u:
                sw.WriteLine(u.RawBody);
                break;
        }
        // UnsupportedConversion 的 RawBody 已在上面贴过，不再重复写 UnsupportedBody。
        if (c.Conversion is not UnsupportedConversion && c.UnsupportedBody is { Length: > 0 })
        {
            sw.WriteLine(c.UnsupportedBody);
        }
        sw.WriteLine("/end COMPU_METHOD");
    }

    private static void WriteNumber(TextWriter sw, double value) =>
        sw.Write(value.ToString(CultureInfo.InvariantCulture));

    private static void WriteRecordLayout(TextWriter sw, A2lRecordLayout r)
    {
        // S1-T11: 未编辑 → 整块原文。
        if (TryWriteSourceText(sw, r.SourceText)) return;
        sw.Write("/begin RECORD_LAYOUT ");
        sw.WriteLine(r.Name);
        foreach (var entry in r.Entries)
        {
            sw.Write(' ');
            sw.Write(entry.Keyword);
            sw.Write(' ');
            sw.Write(entry.Position);
            sw.Write(' ');
            if (!string.IsNullOrEmpty(entry.DataType)) sw.Write(entry.DataType);
            sw.Write(' ');
            if (!string.IsNullOrEmpty(entry.IndexMode)) sw.Write(entry.IndexMode);
            sw.Write(' ');
            if (!string.IsNullOrEmpty(entry.AddressingMode)) sw.Write(entry.AddressingMode);
            if (entry.IndexIncr.HasValue)
            {
                sw.Write(" INDEX_INCR ");
                sw.Write(entry.IndexIncr.Value);
            }
            if (entry.IndexDecr.HasValue)
            {
                sw.Write(" INDEX_DECR ");
                sw.Write(entry.IndexDecr.Value);
            }
            sw.WriteLine();
        }
        WriteBodyTail(sw, r.BodyTail);
        sw.WriteLine("/end RECORD_LAYOUT");
    }

    private static void WriteGroup(TextWriter sw, A2lGroup g)
    {
        // S1-T11: 未编辑 → 整块原文（SUB_GROUP/REF_* 一并保留）。
        if (TryWriteSourceText(sw, g.SourceText)) return;
        sw.Write("/begin GROUP ");
        sw.Write(g.Name);
        sw.Write(' ');
        WriteEscapedString(sw, g.LongIdentifier);
        if (g.IsRoot) sw.Write(" ROOT");
        sw.WriteLine();
        WriteRefBlocks(sw, g.RefMeasurements, g.RefCharacteristics);
        // S1-T9：SUB_GROUP 递归写出——RefGroups 的名字序列必须出来，丢了就是丢数据。
        if (g.RefGroups is { Count: > 0 })
        {
            sw.Write(" /begin SUB_GROUP");
            foreach (var r in g.RefGroups) { sw.Write(' '); sw.Write(r); }
            sw.WriteLine(" /end SUB_GROUP");
        }
        if (g.SubGroups is { Count: > 0 })
        {
            foreach (var sub in g.SubGroups)
            {
                sw.Write(" /begin SUB_GROUP ");
                sw.Write(sub.Name);
                sw.Write(' ');
                WriteEscapedString(sw, sub.LongIdentifier);
                sw.WriteLine();
                WriteRefBlocks(sw, sub.RefMeasurements, sub.RefCharacteristics);
                sw.WriteLine(" /end SUB_GROUP");
            }
        }
        WriteBodyTail(sw, g.BodyTail);
        sw.WriteLine("/end GROUP");
    }

    private static void WriteRefBlocks(TextWriter sw, IReadOnlyList<string> refMeasurements,
        IReadOnlyList<string> refCharacteristics)
    {
        if (refMeasurements.Count > 0)
        {
            sw.Write(" /begin REF_MEASUREMENT");
            foreach (var r in refMeasurements) { sw.Write(' '); sw.Write(r); }
            sw.WriteLine(" /end REF_MEASUREMENT");
        }
        if (refCharacteristics.Count > 0)
        {
            sw.Write(" /begin REF_CHARACTERISTIC");
            foreach (var r in refCharacteristics) { sw.Write(' '); sw.Write(r); }
            sw.WriteLine(" /end REF_CHARACTERISTIC");
        }
    }

    private static void WriteAxisDescr(TextWriter sw, A2lAxisDescr a)
    {
        // S1-T11: 未编辑 → 整块原文。
        if (TryWriteSourceText(sw, a.SourceText)) return;
        sw.Write("/begin AXIS_DESCR ");
        WriteAxisAttribute(sw, a.Attribute);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(a.InputQuantity)) sw.Write(a.InputQuantity);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(a.Conversion)) sw.Write(a.Conversion);
        sw.Write(' ');
        if (a.MaxNumberOfAxisPoints is { } maxAxis) sw.Write(maxAxis);
        sw.Write(' ');
        sw.Write(a.LowerLimit);
        sw.Write(' ');
        sw.Write(a.UpperLimit);
        // S1-T9b: 三字段是解码链的轴信息来源（点数/引用/显示格式），语义 emit 必须带出。
        if (a.Deposit is not null) { sw.Write(" DEPOSIT "); sw.Write(a.Deposit); }
        if (a.Format is not null) { sw.Write(" FORMAT "); WriteEscapedString(sw, a.Format); }
        if (a.AxisPtsRef is not null) { sw.Write(" AXIS_PTS_REF "); sw.Write(a.AxisPtsRef); }
        sw.WriteLine();
        WriteBodyTail(sw, a.BodyTail);
        sw.WriteLine("/end AXIS_DESCR");
    }

    // AXIS_DESCR 首参在真机上是 COM_AXIS 这类枚举词（不加引号）；带引号形态
    // （旧手写样本）按字符串转义输出。
    private static void WriteAxisAttribute(TextWriter sw, string attribute)
    {
        if (string.IsNullOrEmpty(attribute)) return;
        if (attribute.All(c => char.IsLetterOrDigit(c) || c == '_'))
            sw.Write(attribute);
        else
            WriteEscapedString(sw, attribute);
    }

    // S1-T9b: 未建模尾巴——纯 token 串一行写完；原样捕获的子块（含换行）单独
    // 成行，绝不静默丢。
    private static void WriteBodyTail(TextWriter sw, IReadOnlyList<string> tail)
    {
        if (tail.Count == 0) return;
        var line = new List<string>();
        foreach (var entry in tail)
        {
            if (entry.Contains('\n'))
            {
                FlushTailLine(sw, line);
                sw.WriteLine(entry);
            }
            else
            {
                line.Add(entry);
            }
        }
        FlushTailLine(sw, line);
    }

    private static void FlushTailLine(TextWriter sw, List<string> line)
    {
        if (line.Count == 0) return;
        sw.WriteLine(string.Join(" ", line));
        line.Clear();
    }

    private static void WriteUserRights(TextWriter sw, A2lUserRights u)
    {
        sw.Write("/begin USER_RIGHTS ");
        WriteEscapedString(sw, u.UserId);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(u.ReadAccess)) sw.Write(u.ReadAccess);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(u.WriteAccess)) sw.Write(u.WriteAccess);
        sw.Write(' ');
        if (!string.IsNullOrEmpty(u.AccessMethod)) sw.Write(u.AccessMethod);
        sw.WriteLine();
        sw.WriteLine("/end USER_RIGHTS");
    }

    private static void WriteVersionInfo(TextWriter sw, A2lVersionInfo v)
    {
        sw.Write("/begin VERSION ");
        sw.Write(' ');
        if (!string.IsNullOrEmpty(v.VersionNo)) sw.Write(v.VersionNo);
        sw.Write(' ');
        if (v.Date != DateTime.MinValue) sw.Write(v.Date.ToString("yyyy-MM-dd"));
        sw.Write(' ');
        if (!string.IsNullOrEmpty(v.Vendor)) sw.Write(v.Vendor);
        sw.Write(' ');
        WriteEscapedString(sw, v.Description);
        sw.WriteLine();
        sw.WriteLine("/end VERSION");
    }
}

