using System.Globalization;
using System.Text.RegularExpressions;
using System.Linq;
using System.Text;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;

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

    /// <summary>
    /// 出文本点自检（2026-09-27 评审三轮 ④）：语义 emit 的结果必须先过 SaveGuard
    /// 指纹，等价才交出去。落盘点那道守卫（WriteToFile）只盯得住"带 HasSemanticEdits
    /// 的文档进 WriteToFile"这条路；GUI 的 Format 与 Apply MAP 全量回退是把 emit
    /// 结果灌回编辑缓冲区、之后按逐字回显存盘——那条路上落盘守卫构造上不会响，
    /// 所以重排风险要在交文本这一刻就拦。不等价抛 <see cref="SaveGuardRefusedException"/>。
    /// </summary>
    public string EmitGuarded(A2lDocument doc, IA2lEmitter? emitter = null)
    {
        var used = emitter ?? this;
        if (!SaveGuard.Verify(doc, used, out var diff))
            throw new SaveGuardRefusedException(diff);
        return used.EmitToString(doc);
    }

    /// <summary>
    /// 写盘（2026-09-27 评审 P0-1/P0-2/P0-4 收口）：
    /// ① HasSemanticEdits 的文档先过 SaveGuard——emit→重解析指纹不等价即拒绝写盘
    ///    （SaveGuardRefusedException）。语义 emit / 行补丁回退正是能整文件重排的
    ///    路径，守卫必须挂在落盘点上；逐字回显（RawText passthrough）构造上恒等于
    ///    原文，不需要守卫。
    /// ② 编码：utf-16/32 系与 CodePages 编码（gb18030/big5/…）按源编码写回；源编码
    ///    无法无损表示当前文本时（如 ASCII 检出的文件里新增了中文）回落 UTF-8。
    /// ③ 原子写：先写同目录唯一名 temp，再 File.Replace / File.Move——中断不再留
    ///    半截文件，也不会踩到用户自己的文件。
    /// 返回实际使用的编码，调用方可据此提示"源编码 → 写出编码"变化。
    /// </summary>
    public Encoding WriteToFile(A2lDocument doc, string path)
    {
        if (doc.HasSemanticEdits && !SaveGuard.Verify(doc, this, out var guardDiff))
            throw new SaveGuardRefusedException(guardDiff);

        var text = EmitToString(doc);
        var encoding = ResolveEncoding(doc.SourceEncoding, doc.SourceHasBom);
        if (!IsLossless(text, encoding))
            encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: doc.SourceHasBom);

        WriteTextAtomic(path, text, encoding);
        return encoding;
    }

    /// <summary>公开的"将要按什么编码写出"预判（GUI 存盘前确认用）——与 WriteToFile
    /// 的实际解析同一口径（含无损回落 UTF-8 的判定）。</summary>
    public static Encoding ResolveWriteEncoding(string? sourceEncoding, bool sourceHasBom, string text)
    {
        var encoding = ResolveEncoding(sourceEncoding, sourceHasBom);
        return IsLossless(text, encoding)
            ? encoding
            : new UTF8Encoding(encoderShouldEmitUTF8Identifier: sourceHasBom);
    }

    // 写回策略（P0-2，取代旧的"仅 utf-* 写回"）：源编码能解析就按源编码写回——
    // UTF-16/32 系 webName 直接 GetEncoding；其余（gb18030/big5/shift_jis/…）走
    // CodePages provider（读取端 A2lTextFileReader 已注册，这里 EnsureRegistered
    // 兜底直构造场景）。旧注释"CodePages-only 编码无 provider 不可解析 → 回退
    // UTF-8"已过期：provider 自 v0.21 B5 起在读取端注册，GB18030 一直可解析。
    // 无法解析的编码名（防御）与 null/utf-8 回落 UTF-8。BOM 跟随 SourceHasBom。
    internal static Encoding ResolveEncoding(string? sourceEncoding, bool sourceHasBom)
    {
        CodePagesEncodingSupport.EnsureRegistered();
        if (string.IsNullOrEmpty(sourceEncoding) ||
            sourceEncoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase) ||
            sourceEncoding.Equals("utf8", StringComparison.OrdinalIgnoreCase))
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: sourceHasBom);
        if (sourceEncoding.StartsWith("utf-", StringComparison.OrdinalIgnoreCase))
            return Encoding.GetEncoding(sourceEncoding);
        try
        {
            return Encoding.GetEncoding(sourceEncoding);
        }
        catch (ArgumentException)
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: sourceHasBom);
        }
    }

    // 无损判定：源编码必须能表示当前文本的全部字符，否则回落 UTF-8（防止
    // ASCII 检出文件里新增中文被写成 '?'）。UTF-8 恒无损，直接短路。
    private static bool IsLossless(string text, Encoding encoding)
    {
        if (encoding is UTF8Encoding) return true;
        try
        {
            var strict = Encoding.GetEncoding(encoding.CodePage,
                new EncoderExceptionFallback(), new DecoderExceptionFallback());
            strict.GetBytes(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    // P0-1: 原子写——temp 与目标同目录同卷（File.Replace 的硬要求），替换成功后
    // temp 消失；写/替换失败时原文件字节不动，且清理残留 temp。
    // temp 名必须唯一（2026-09-27 评审三轮 ⑤）：固定 "目标.tmp" 会吃掉用户本来就
    // 有的同名文件（实测：预先放一个 x.a2l.tmp，保存后它被覆盖并改名上目标），
    // 两个实例同时存同一文件也会撞同一个 temp 互相踩。
    private static void WriteTextAtomic(string path, string text, Encoding encoding)
    {
        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath)
                  ?? throw new IOException($"Cannot resolve directory of '{path}'.");
        var temp = Path.Combine(dir,
            Path.GetFileName(fullPath) + ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var sw = new StreamWriter(temp, append: false, encoding))
            {
                sw.Write(text);
            }
            if (File.Exists(fullPath))
            {
                try
                {
                    File.Replace(temp, fullPath, destinationBackupFileName: null);
                }
                catch (PlatformNotSupportedException)
                {
                    // 平台不支持 Replace（罕见）：退化为删除+改名，尽力而为。
                    File.Delete(fullPath);
                    File.Move(temp, fullPath);
                }
            }
            else
            {
                File.Move(temp, fullPath);
            }
        }
        catch
        {
            try { File.Delete(temp); } catch { /* best effort */ }
            throw;
        }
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
        // 未建模类型名（A_UINT/BYTE/…）按原文写回；已知类型仍走枚举名（单一事实源）。
        sw.Write(string.IsNullOrEmpty(m.RawDataType) ? m.DataType.ToString() : m.RawDataType);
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
        // 2026-09-27 评审 P1-5：MaxDiff 槽位已建模（§7-1），emit 放在 RecordLayout
        // 与 CompuMethod 之间（真机书写序）。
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
        if (!string.IsNullOrEmpty(a.MaxDiff)) { sw.Write(a.MaxDiff); sw.Write(' '); }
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

    // ==================================================================
    // S1-fix7: LinePatchEmitter——语义编辑行级化。
    // 以 doc.RawText 为底稿：被编辑块（SourceText==null 且 SourceLines 有效）
    // 的行区间替换为该块的语义 emit 文本；其余行（空行/自由注释/未编辑块/
    // 版本行/文件前导）逐字保留。任何异常形态一律 return false，由调用方
    // 回退 WriteToString 全语义 emit——宁可回退不可猜。
    // 编辑判定契约：仅覆盖带 SourceText 属性的块类型（WithEditedAddress 等
    // 显式编辑入口会把 SourceText 置 null）。COMPU_METHOD/USER_RIGHTS/VERSION/
    // AXIS_PTS_X 无 SourceText 属性（解析恒不捕获、仓库内无编辑入口）——哨兵兜底，
    // 其行区间天然逐字保留，不参与补丁；集合中出现新增块（SourceLines 无效）时
    // 由入口哨兵整体回退。
    // ==================================================================

    /// <summary>RawText 的行切片：Content 不含终止符，保留 \r\n vs \n 与无尾换行原貌。</summary>
    private readonly struct RawLine
    {
        public RawLine(int start, int endInclusive, string content)
        {
            Start = start;
            EndInclusive = endInclusive;
            Content = content;
        }

        /// <summary>行首偏移。</summary>
        public int Start { get; }

        /// <summary>行内容+终止符之后的偏移（即下一行行首/文末）。</summary>
        public int EndInclusive { get; }

        /// <summary>行内容（不含 \r\n / \n 终止符）。</summary>
        public string Content { get; }
    }

    private readonly struct PatchOp
    {
        public PatchOp(int start, int end, string text)
        {
            Start = start;
            End = end;
            Text = text;
        }

        /// <summary>替换/插入起点偏移（零长 = 纯插入）。</summary>
        public int Start { get; }

        /// <summary>替换终点偏移（== Start 时为零长插入）。</summary>
        public int End { get; }

        public string Text { get; }
    }

    // S1-fix7: 行级补丁 emit 主入口。internal 供 MainWindowViewModel.ApplyMap 与
    // CLI MapUpdateCommand 在 MapTextPatcher 之后、全语义 emit 之前调用。
    internal static bool TryEmitWithLinePatches(A2lDocument doc, out string patched)
    {
        patched = string.Empty;
        if (string.IsNullOrEmpty(doc.RawText) || !doc.HasSemanticEdits) return false;

        // S1-fix7-polish: entry sentinel - COMPU_METHOD/USER_RIGHTS/VERSION/
        // AXIS_PTS_X never take part in line patches (no SourceText contract;
        // their ranges are kept verbatim). A new block (invalid SourceLines)
        // in any of them cannot be expressed as a line patch -> full fallback
        // instead of silently dropping it (review repro: appended A2lCompuMethod
        // was dropped while returning true).
        foreach (var module in doc.Modules)
        {
            if (module.CompuMethods.Any(m => m.SourceLines.Start <= 0 || m.SourceLines.End <= 0) ||
                module.UserRights.Any(u => u.SourceLines.Start <= 0 || u.SourceLines.End <= 0) ||
                module.VersionInfo.Any(v => v.SourceLines.Start <= 0 || v.SourceLines.End <= 0) ||
                module.AxisPtsX.Any(x => x.SourceLines.Start <= 0 || x.SourceLines.End <= 0))
            {
                return false;
            }
        }

        var raw = doc.RawText;

        // 按字符偏移切行（不用 string.Split）：\r\n 与 \n 都识别为终止符，
        // 行内容不含终止符；文末无换行时最后一行照样成行。
        var lines = new List<RawLine>();
        int lineStart = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] != '\n') continue;
            int contentEnd = i > lineStart && raw[i - 1] == '\r' ? i - 1 : i;
            lines.Add(new RawLine(lineStart, i + 1, raw[lineStart..contentEnd]));
            lineStart = i + 1;
        }
        lines.Add(new RawLine(lineStart, raw.Length, raw[lineStart..]));
        if (lines.Count != doc.SourceLineCount) return false;

        var ops = new List<PatchOp>();
        var modCommonClaimed = false;
        foreach (var module in doc.Modules)
        {
            if (!TryCollectModuleOps(doc, module, raw, lines, ops, ref modCommonClaimed)) return false;
        }

        // PROJECT 级 MOD_COMMON（区间在所有 module 之外）被编辑而无法定位 → 回退，
        // 避免行级输出静默丢编辑。
        if (doc.ModCommon is { SourceText: null } && !modCommonClaimed) return false;

        // 稳定排序：同偏移零长插入按收集序（= WriteModule emit 序）拼接。
        var ordered = ops.OrderBy(o => o.Start).ThenBy(o => o.End).ToList();
        for (int i = 1; i < ordered.Count; i++)
        {
            if (ordered[i].Start < ordered[i - 1].End) return false;
        }

        var sb = new StringBuilder(raw.Length + 1024);
        int cursor = 0;
        foreach (var op in ordered)
        {
            if (op.Start < cursor) return false;   // 防御：排序后不应发生
            sb.Append(raw, cursor, op.Start - cursor);
            var text = op.Text;
            if (op.End >= raw.Length && !raw.EndsWith('\n'))
            {
                // 源文件无尾换行且补丁区间贴到文末：emit 文本不能凭空补出一个换行。
                text = WithoutTrailingNewline(text);
            }
            sb.Append(text);
            cursor = Math.Max(cursor, op.End);
        }
        sb.Append(raw, cursor, raw.Length - cursor);
        patched = sb.ToString();
        return true;
    }

    private static bool TryCollectModuleOps(
        A2lDocument doc,
        A2lModule module,
        string raw,
        List<RawLine> lines,
        List<PatchOp> ops,
        ref bool modCommonClaimed)
    {
        int moduleStart = module.SourceLines.Start;
        int moduleEnd = module.SourceLines.End;
        if (moduleStart < 1 || moduleEnd < moduleStart || moduleEnd > lines.Count) return false;
        if (!IsBeginTagLine(lines[moduleStart - 1].Content, "MODULE") ||
            !IsEndTagLine(lines[moduleEnd - 1].Content, "MODULE"))
        {
            return false;
        }

        // 收集序 = WriteModule 的 emit 序（决定同偏移零长插入的拼接次序）。
        if (!TryProcessBlocks(module.Measurements, m => m.SourceLines, m => m.SourceText,
                m => EmitBlock(sw => WriteMeasurement(sw, m)), BlockTypes.Measurement.Keyword,
                raw, moduleStart, moduleEnd, lines, ops)) return false;
        if (!TryProcessBlocks(module.Characteristics, c => c.SourceLines, c => c.SourceText,
                c => EmitBlock(sw => WriteCharacteristic(sw, c)), BlockTypes.Characteristic.Keyword,
                raw, moduleStart, moduleEnd, lines, ops)) return false;
        if (!TryProcessBlocks(module.AxisPts, a => a.SourceLines, a => a.SourceText,
                a => EmitBlock(sw => WriteAxisPts(sw, a)), BlockTypes.AxisPts.Keyword,
                raw, moduleStart, moduleEnd, lines, ops)) return false;
        if (!TryProcessBlocks(module.RecordLayouts, r => r.SourceLines, r => r.SourceText,
                r => EmitBlock(sw => WriteRecordLayout(sw, r)), "RECORD_LAYOUT",
                raw, moduleStart, moduleEnd, lines, ops)) return false;
        if (!TryProcessBlocks(module.Groups, g => g.SourceLines, g => g.SourceText,
                g => EmitBlock(sw => WriteGroup(sw, g)), "GROUP",
                raw, moduleStart, moduleEnd, lines, ops)) return false;
        // module.AxisDescr 是模块级块（P0 恢复路径）；CHARACTERISTIC 内嵌的
        // AXIS_DESCR 随父块 WriteCharacteristic 一起 emit，不单独补丁。
        if (!TryProcessBlocks(module.AxisDescr, a => a.SourceLines, a => a.SourceText,
                a => EmitBlock(sw => WriteAxisDescr(sw, a)), "AXIS_DESCR",
                raw, moduleStart, moduleEnd, lines, ops)) return false;
        if (!TryProcessBlocks(module.MemorySegmentList, s => s.SourceLines, s => s.SourceText,
                s => EmitBlock(sw => WriteMemorySegment(sw, s)), "MEMORY_SEGMENT",
                raw, moduleStart, moduleEnd, lines, ops)) return false;

        // module 内的 MOD_COMMON 会上浮到 doc.ModCommon——区间落在本 module 才归属。
        if (doc.ModCommon is { } mc)
        {
            var mcStart = mc.SourceLines.Start;
            var mcEnd = mc.SourceLines.End;
            if (mcStart >= moduleStart && mcEnd <= moduleEnd &&
                mcStart >= 1 && mcEnd >= mcStart && mcEnd <= lines.Count)
            {
                if (mc.SourceText is null) modCommonClaimed = true;
                if (!TryProcessBlocks(new[] { mc }, m => m.SourceLines, m => m.SourceText,
                        m => EmitBlock(sw => WriteModCommon(sw, m)), "MOD_COMMON",
                        raw, moduleStart, moduleEnd, lines, ops)) return false;
            }
        }
        return true;
    }

    private static bool TryProcessBlocks<T>(
        IReadOnlyList<T> blocks,
        Func<T, LineRange> rangeOf,
        Func<T, string?> sourceTextOf,
        Func<T, string> emitOf,
        string blockType,
        string raw,
        int moduleStart,
        int moduleEnd,
        List<RawLine> lines,
        List<PatchOp> ops)
    {
        // “最后一个兄弟块”的 /end 行只在需要插入锚点时才解析（未编辑块按需）。
        bool hasSibling = false;
        int siblingBegin = 0, siblingEnd = 0;
        bool siblingResolved = false;
        int siblingResolvedEnd = 0;
        var pending = new List<string>();
        string fileNewline = DefaultNewline(raw);
        foreach (var block in blocks)
        {
            var range = rangeOf(block);
            int begin = range.Start;
            int end = range.End;
            if (begin < 1 || end < begin || end > lines.Count)
            {
                // 新块（SourceLines 无效）：语义 emit 文本按列表序排队，稍后统一插入。
                var sourceText = sourceTextOf(block);
                pending.Add(sourceText is { Length: > 0 }
                    ? sourceText + fileNewline
                    : NormalizeNewlines(emitOf(block), fileNewline));
                continue;
            }
            if (begin < moduleStart || end > moduleEnd) return false;
            hasSibling = true;
            siblingBegin = begin;
            siblingEnd = end;
            siblingResolved = false;
            if (sourceTextOf(block) is { Length: > 0 }) continue;   // 未编辑：逐字保留

            // 被编辑：定位 /end 行，整个块行区间替换为语义 emit 文本。
            if (!IsBeginTagLine(lines[begin - 1].Content, blockType)) return false;
            int trueEnd = ResolveBlockEndLine(lines, begin, end, blockType);
            if (trueEnd < 0) return false;
            // S1-fix7-polish: replacement text follows the line-ending style of
            // the block's own region (probe the first source line of the block)
            // instead of Environment.NewLine.
            var newline = NewlineOf(raw, lines[begin - 1]);
            ops.Add(new PatchOp(lines[begin - 1].Start, lines[trueEnd - 1].EndInclusive,
                NormalizeNewlines(emitOf(block), newline)));
            siblingResolved = true;
            siblingResolvedEnd = trueEnd;
        }

        if (pending.Count == 0) return true;
        int insertOffset;
        if (hasSibling)
        {
            // 插到同集合最后一个兄弟块的 /end 行之后（下一行行首）。
            int anchorEnd = siblingResolved
                ? siblingResolvedEnd
                : ResolveBlockEndLine(lines, siblingBegin, siblingEnd, blockType);
            if (anchorEnd < 0 || anchorEnd >= lines.Count) return false;
            insertOffset = lines[anchorEnd].Start;
        }
        else
        {
            // 集合原本为空：插到 /end MODULE 行之前。
            if (moduleStart == moduleEnd) return false;   // 单行 module 无处可插
            insertOffset = lines[moduleEnd - 1].Start;
        }
        ops.Add(new PatchOp(insertOffset, insertOffset, string.Concat(pending)));
        return true;
    }

    /// <summary>
    /// 定位块的 /end 行（1-based）。SourceLines.End 是“块后第一个 token 所在行”
    /// （TryConsumeKeyword("/end") 连带吃掉 Keyword 形态块名），与真正的 /end 行
    /// 之间可能隔着空行/注释。两种形态都以“该行含 /end TYPE 且其后仅空白/注释
    /// （或残留块名本身）”收口，收不了口返回 -1（整体回退）。
    /// </summary>
    private static int ResolveBlockEndLine(List<RawLine> lines, int beginLine, int endLine, string blockType)
    {
        // 形态 1：/end 就在 SourceLines.End 行（单行块 / 名字未消费型 / EOF 前无换行）。
        if (TryMatchEndTag(lines[endLine - 1].Content, blockType, out var rest))
        {
            return RestIsBlankOrCommentOrBlockName(rest, blockType) ? endLine : -1;
        }
        // 形态 2：/end 在更早的行——从 End-1 行向前找最后一个 token 行，
        // 其间只允许空行与注释行（词法器本来就跳过它们）。
        for (int line = endLine - 1; line >= beginLine; line--)
        {
            var trimmed = lines[line - 1].Content.TrimStart();
            if (trimmed.Length == 0 ||
                trimmed.StartsWith("//", StringComparison.Ordinal) ||
                trimmed.StartsWith("/*", StringComparison.Ordinal))
            {
                continue;
            }
            return TryMatchEndTag(lines[line - 1].Content, blockType, out var rest2) &&
                   RestIsBlankOrComment(rest2)
                ? line
                : -1;
        }
        return -1;
    }

    /// <summary>行内容中最后一个 "/end TYPE"（词边界、忽略大小写）→ 返回其后余文。</summary>
    private static bool TryMatchEndTag(string content, string blockType, out string rest)
    {
        rest = string.Empty;
        var matches = Regex.Matches(
            content, "/end\\s+" + Regex.Escape(blockType) + "\\b", RegexOptions.IgnoreCase);
        if (matches.Count == 0) return false;
        var last = matches[matches.Count - 1];
        rest = content[(last.Index + last.Length)..];
        return true;
    }

    private static bool RestIsBlankOrComment(string rest)
    {
        var trimmed = rest.Trim();
        if (trimmed.Length == 0) return true;
        if (trimmed.StartsWith("//", StringComparison.Ordinal)) return true;
        if (trimmed.StartsWith("/*", StringComparison.Ordinal))
        {
            int close = trimmed.IndexOf("*/", StringComparison.Ordinal);
            return close >= 0 && trimmed[(close + 2)..].Length == 0;
        }
        return false;
    }

    // 名字未被消费的块（MEMORY_SEGMENT 等词法上不是 Keyword）：/end 后残留块名本身。
    private static bool RestIsBlankOrCommentOrBlockName(string rest, string blockType)
    {
        if (RestIsBlankOrComment(rest)) return true;
        var trimmed = rest.TrimStart();
        if (!trimmed.StartsWith(blockType, StringComparison.OrdinalIgnoreCase)) return false;
        var after = trimmed[blockType.Length..];
        if (after.Length > 0 && (char.IsLetterOrDigit(after[0]) || after[0] == '_')) return false;
        return RestIsBlankOrComment(after);
    }

    private static bool IsBeginTagLine(string content, string blockType) =>
        Regex.IsMatch(
            content, "^\\s*/begin\\s+" + Regex.Escape(blockType) + "\\b", RegexOptions.IgnoreCase);

    private static bool IsEndTagLine(string content, string blockType) =>
        TryMatchEndTag(content, blockType, out var rest) &&
        RestIsBlankOrCommentOrBlockName(rest, blockType);

    // S1-fix7-polish: line-ending followers. EmitBlock uses StringWriter, whose
    // WriteLine emits the runtime platform's newline; patch text must instead
    // match the source file's own style.

    /// <summary>Probe the terminator style of one source line (CRLF vs LF); a
    /// line without a terminator (EOF) falls back to the file-level style.</summary>
    private static string NewlineOf(string raw, RawLine line)
    {
        if (line.EndInclusive > line.Start && raw[line.EndInclusive - 1] == '\n')
        {
            return line.EndInclusive >= 2 && raw[line.EndInclusive - 2] == '\r' ? "\r\n" : "\n";
        }
        return DefaultNewline(raw);
    }

    /// <summary>File-level terminator style: the style of the first terminator in
    /// the file; a file without any newline falls back to LF.</summary>
    private static string DefaultNewline(string raw)
    {
        int idx = raw.IndexOf('\n');
        return idx > 0 && raw[idx - 1] == '\r' ? "\r\n" : "\n";
    }

    /// <summary>Normalize every newline in the patch text to the target style.</summary>
    private static string NormalizeNewlines(string text, string newline) =>
        newline == "\r\n"
            ? text.Replace("\r\n", "\n").Replace("\n", "\r\n")
            : text.Replace("\r\n", "\n");

    private static string EmitBlock(Action<TextWriter> write)
    {
        using var sw = new StringWriter();
        write(sw);
        return sw.ToString();
    }

    private static string WithoutTrailingNewline(string text)
    {
        if (text.EndsWith(Environment.NewLine, StringComparison.Ordinal))
            return text[..^Environment.NewLine.Length];
        return text.EndsWith('\n') ? text[..^1] : text;
    }
}
