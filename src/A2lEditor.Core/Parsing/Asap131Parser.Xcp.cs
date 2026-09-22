using System;
using System.Collections.Generic;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Parsing;

// S1-T13: IF_DATA XCP 顶层挂载。XCP 解析独立成 partial 文件：758 行的主文件不再
// 长胖（brief 文件清单），Task 14–18 逐块填字段时只改这里 + XcpIfData.cs。
// 本轮 record 只带 SourceText + Missing 占位：结构走通 + 位置项 schema 自检 +
// 整块原文保真（spec §8.3）；字段值 Task 14–18 再逐块入模。
public sealed partial class Asap131Parser
{
    // 降级路径标记：TryBlock 的 SkipToMatchingEnd 会把子块自己的 "/end <sub>" 吃掉，
    // 此时 ParseXcpIfData 不能再吃 "/end IF_DATA"（否则会越位吞掉外层块收尾）。
    // 解析器实例与 ParseText 一一对应且单线程使用（同 _errors/_pos 的先例），实例字段安全。
    private bool _xcpSubBlockEndConsumed;
    // ------------------------------------------------------------------
    // XcpReader 原语（brief Step 3：token 匹配 + present/absent + Missing）。
    // 放在解析器内部私有：Token/游标是解析器私有状态，抽公共类只会把内部
    // 结构漏到公开面（公开面守卫 N 每次 +1）。Task 14–18 沿用这三个原语。
    // ------------------------------------------------------------------

    /// <summary>
    /// 位置项原语：向 XcpSchema.Field 要期望类型，类型不符抛
    /// XcpPositionalMismatchException——读不到就整块降级，绝不拿默认值凑（spec §4.8）。
    /// </summary>
    private Token ReadPositional(string block, int position)
    {
        var spec = XcpSchema.Field(block, position);
        var t = Current;
        var ok = spec.Kind switch
        {
            XcpFieldKind.Uint or XcpFieldKind.Ushort or XcpFieldKind.Uchar => t.Kind == TokenKind.Number,
            XcpFieldKind.Enum or XcpFieldKind.Word => t.Kind is TokenKind.Identifier or TokenKind.Keyword,
            XcpFieldKind.String => t.Kind == TokenKind.StringLiteral,
            _ => false,
        };
        if (!ok)
            throw new XcpPositionalMismatchException(spec.Name, t.Line,
                $"expected {spec.Kind} '{spec.Name}' at position {position} of {block}, got {t.Kind} '{t.Text}'");
        return Consume();
    }

    /// <summary>present/absent 原语：Keyword/Identifier 都按文本匹配；不匹配返回空串且不消费。</summary>
    private string ReadTaggedWord(string tagName)
    {
        if (Current.Kind is TokenKind.Keyword or TokenKind.Identifier &&
            string.Equals(Current.Text, tagName, StringComparison.OrdinalIgnoreCase))
            return Consume().Text;
        return "";
    }

    /// <summary>可选枚举值：Identifier/Keyword 文本；不存在返回 null（不猜默认值，spec §4.8）。</summary>
    private string? ReadOptionalEnum()
    {
        return Current.Kind is TokenKind.Identifier or TokenKind.Keyword ? Consume().Text : null;
    }

    // ------------------------------------------------------------------
    // 顶层挂载
    // ------------------------------------------------------------------

    private XcpIfData ParseXcpIfData(XcpIfDataScope scope, int beginLine, int beginCol)
    {
        var missing = new List<XcpMissingField>();
        var unmodelled = new List<A2lUnknownBlock>();
        XcpProtocolLayer? pl = null; XcpDaq? daq = null; XcpPag? pag = null; XcpPgm? pgm = null;
        var onCan = new List<XcpOnCan>(); var segments = new List<XcpSegment>();

        var ifDataEndConsumed = false;
        while (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
        {
            ifDataEndConsumed = false;   // 又有子块：IF_DATA 自己的 /end 还在后面
            _xcpSubBlockEndConsumed = false;   // 只反映"最近一个子块"的降级状态
            int bl = Current.Line, bc = Current.Column;
            int beginPos = _pos;   // 降级重扫的锚点：进块前的 token 序号（见 TryBlock 注释）
            Consume();
            var sub = ReadSubName();
            if (!XcpWhitelist.Allows(scope, sub))
            {
                // A2ML Common_Parameters（342-349 行）+ 传输层（707-735 行）规定各 scope 能出现什么。
                _errors.Add(new ParseError(bl, bc,
                    $"IF_DATA XCP: block {sub} not allowed at {scope}, preserved verbatim",
                    ErrorSeverity.Warning));
                SkipToMatchingEnd();
                unmodelled.Add(CaptureRawBlock(sub, bl, bc));
                ifDataEndConsumed = true;   // SkipToMatchingEnd 已吃到 /end <sub> 之后
                continue;
            }
            switch (sub)
            {
                case "PROTOCOL_LAYER": pl = TryBlock(ParseXcpProtocolLayer, sub, bl, bc, beginPos, unmodelled, missing); break;
                case "DAQ":            daq = TryBlock(ParseXcpDaq, sub, bl, bc, beginPos, unmodelled, missing); break;
                case "PAG":            pag = TryBlock(ParseXcpPag, sub, bl, bc, beginPos, unmodelled, missing); break;
                case "PGM":            pgm = TryBlock(ParseXcpPgm, sub, bl, bc, beginPos, unmodelled, missing); break;
                case "XCP_ON_CAN":
                {
                    var oc = TryBlock(ParseXcpOnCan, sub, bl, bc, beginPos, unmodelled, missing);
                    if (oc is not null) onCan.Add(oc);   // 降级时 TryBlock 返回 null，不进列表
                    break;
                }
                case "SEGMENT":
                {
                    var seg = TryBlock(ParseXcpSegment, sub, bl, bc, beginPos, unmodelled, missing);
                    if (seg is not null) segments.Add(seg);
                    break;
                }
                default:               // DAQ_EVENT：本轮只保真（spec §4.2），原样收进 Unmodelled
                    SkipToMatchingEnd();
                    unmodelled.Add(CaptureRawBlock(sub, bl, bc));
                    ifDataEndConsumed = true;
                    break;
            }
        }

        // 正常路径：每个子块各吃各的 "/end <sub>"，这里收 "/end IF_DATA"。块名
        // IF_DATA 是 Identifier（不在关键字表），TryConsumeKeyword 只认 Keyword
        // 形态——手动补吃，否则 CaptureObjectRaw 的终点停在 /end 与块名之间。
        // 条件消费的原因：降级路径里 TryBlock 的 SkipToMatchingEnd 已把
        // "/end IF_DATA" 一并吃掉，此时 Current 已在 "/end MODULE" —— 无条件再吃
        // 一次会吞掉 MODULE 的收尾（首轮实现踩过：Fatal EOF inside MODULE）。
        ifDataEndConsumed |= _xcpSubBlockEndConsumed;
        _xcpSubBlockEndConsumed = false;
        if (!ifDataEndConsumed && Current.Kind == TokenKind.Keyword && Current.Text == "/end")
        {
            TryConsumeKeyword("/end");
            if (Current.Kind == TokenKind.Identifier &&
                string.Equals(Current.Text, "IF_DATA", StringComparison.OrdinalIgnoreCase))
                Consume();
        }

        return new XcpIfData(scope, pl, daq, pag, pgm, onCan, segments, unmodelled, missing,
            CaptureObjectRaw(beginLine, beginCol));
    }

    /// <summary>
    /// 位置项读不下去 → 整块降级为原样保真 + 一条列出字段与行号的提醒（spec §9）。绝不猜位。
    /// 降级重扫方案（brief 给的两个选项里选前者并说明）：解析中途抛出时游标位置不确定，
    /// 但块起点 token 序号（beginPos）在进入块前已知，catch 里 _pos = beginPos 再
    /// SkipToMatchingEnd() 重扫一次——只走 token 流，行号/原文口径与正常路径完全一致，
    /// 不需要对原文再跑一个独立的字符串扫描器（那会把行列/注释处理逻辑复制一份）。
    /// </summary>
    private T? TryBlock<T>(Func<T> parse, string block, int line, int col, int beginPos,
        List<A2lUnknownBlock> unmodelled, List<XcpMissingField> missing) where T : class
    {
        try
        {
            return parse();
        }
        catch (XcpPositionalMismatchException ex)
        {
            missing.Add(new XcpMissingField(ex.Field, ex.Line, ex.Reason));
            // 抛出点即出错 token，Current 就在那儿——Error() 的行列正好指向出错行。
            _errors.Add(Error($"IF_DATA XCP {block}: {ex.Field} {ex.Reason} at line {ex.Line}, " +
                              "block not modelled, preserved verbatim", ErrorSeverity.Warning));
            _pos = beginPos;
            // 先把 "/begin <sub>" 两个 token 吃掉再 SkipToMatchingEnd：后者假设
            // Current 已在块内（depth=1 起）。不这样做的话，块的 /begin 会把 depth
            // 抬到 2，SkipToMatchingEnd 会越位多吃外层的 "/end IF_DATA"，
            // CaptureRawBlock 的原文也因此拖上 IF_DATA 的收尾。
            Consume();   // /begin
            Consume();   // 块名（tag；Keyword/Identifier 形态均按字面吃）
            SkipToMatchingEnd();
            unmodelled.Add(CaptureRawBlock(block, line, col));
            _xcpSubBlockEndConsumed = true;   // /end <sub> 已被吃掉，调用方据此跳过 /end IF_DATA
            return null;
        }
    }

    // ------------------------------------------------------------------
    // 块解析器：本轮只做"结构走通 + 位置项 schema 自检 + 整块原文"，字段值 Task 14–18 填。
    // ------------------------------------------------------------------

    private XcpProtocolLayer ParseXcpProtocolLayer()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        for (int p = 1; p <= 12; p++) ReadPositional("PROTOCOL_LAYER", p);   // 真机 748-759
        ConsumeTaggedTail("PROTOCOL_LAYER");   // OPTIONAL_CMD ×n + COMMUNICATION_MODE_SUPPORTED（真机 760-776）
        ExpectBlockEnd("PROTOCOL_LAYER");
        return new XcpProtocolLayer(CaptureObjectRaw(beginLine, beginCol), missing);
    }

    private XcpDaq ParseXcpDaq()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        for (int p = 1; p <= 10; p++) ReadPositional("DAQ", p);   // 真机 779-788
        while (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
        {
            int bl = Current.Line;
            Consume();
            var sub = ReadSubName();
            switch (sub)
            {
                case "DAQ_LIST": ParseXcpDaqList(); break;
                case "EVENT":    ParseXcpEvent(); break;
                default:
                    // 子块内抛错会冒泡到 DAQ 的 TryBlock → 整块降级（绝不局部猜位续读）。
                    throw new XcpPositionalMismatchException(sub, bl,
                        $"unexpected sub-block {sub} in DAQ");
            }
        }
        ConsumeTaggedTail("DAQ");   // STIM / TIMESTAMP_SUPPORTED（A2ML 100-179，真机未用）
        ExpectBlockEnd("DAQ");
        return new XcpDaq(CaptureObjectRaw(beginLine, beginCol), missing);
    }

    private XcpDaqList ParseXcpDaqList()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        ReadPositional("DAQ_LIST", 1);      // 真机 790
        ConsumeTaggedTail("DAQ_LIST");      // DAQ_LIST_TYPE/MAX_ODT/MAX_ODT_ENTRIES/FIRST_PID/EVENT_FIXED（真机 791-795）
        ExpectBlockEnd("DAQ_LIST");
        return new XcpDaqList(CaptureObjectRaw(beginLine, beginCol), missing);
    }

    private XcpEvent ParseXcpEvent()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        for (int p = 1; p <= 8; p++) ReadPositional("EVENT", p);   // 真机 798-805，全位置
        ExpectBlockEnd("EVENT");
        return new XcpEvent(CaptureObjectRaw(beginLine, beginCol), missing);
    }

    private XcpPag ParseXcpPag()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        ReadPositional("PAG", 1);           // 真机 809
        ConsumeTaggedTail("PAG");           // FREEZE_SUPPORTED（真机未用）
        ExpectBlockEnd("PAG");
        return new XcpPag(CaptureObjectRaw(beginLine, beginCol), missing);
    }

    private XcpPgm ParseXcpPgm()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        for (int p = 1; p <= 3; p++) ReadPositional("PGM", p);   // 真机 812-814
        while (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
        {
            Consume();
            var sub = ReadSubName();
            if (sub != "SECTOR")
                throw new XcpPositionalMismatchException(sub, Current.Line,
                    $"unexpected sub-block {sub} in PGM");
            ParseXcpSector();
        }
        ConsumeTaggedTail("PGM");           // COMMUNICATION_MODE_SUPPORTED（真机未用）
        ExpectBlockEnd("PGM");
        return new XcpPgm(CaptureObjectRaw(beginLine, beginCol), missing);
    }

    private XcpSector ParseXcpSector()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        for (int p = 1; p <= 7; p++) ReadPositional("SECTOR", p);   // 真机 816-822，全位置
        ExpectBlockEnd("SECTOR");
        return new XcpSector(CaptureObjectRaw(beginLine, beginCol), missing);
    }

    private XcpOnCan ParseXcpOnCan()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        ReadPositional("XCP_ON_CAN", 1);    // 真机 826
        ConsumeTaggedTail("XCP_ON_CAN");    // CAN_ID_*/BAUDRATE/…（真机 827-834）
        ExpectBlockEnd("XCP_ON_CAN");
        return new XcpOnCan(CaptureObjectRaw(beginLine, beginCol), missing);
    }

    private XcpSegment ParseXcpSegment()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        for (int p = 1; p <= 5; p++) ReadPositional("SEGMENT", p);   // 真机 846-850（内嵌份）
        while (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
        {
            Consume();
            var sub = ReadSubName();
            switch (sub)
            {
                case "ADDRESS_MAPPING":
                    ParseXcpAddressMapping();   // 位置项 schema 自检
                    break;
                case "CHECKSUM":
                case "PAGE":
                    // 本轮不建值的子块：结构收掉即可，值都在整块 SourceText 里（§8.3）。
                    SkipToMatchingEnd();
                    break;
                default:
                    throw new XcpPositionalMismatchException(sub, Current.Line,
                        $"unexpected sub-block {sub} in SEGMENT");
            }
        }
        ConsumeTaggedTail("SEGMENT");       // PGM_VERIFY 等（真机未用）
        ExpectBlockEnd("SEGMENT");
        return new XcpSegment(CaptureObjectRaw(beginLine, beginCol), missing);
    }

    private XcpAddressMapping ParseXcpAddressMapping()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        for (int p = 1; p <= 3; p++) ReadPositional("ADDRESS_MAPPING", p);   // 真机 852-854
        ExpectBlockEnd("ADDRESS_MAPPING");
        return new XcpAddressMapping(CaptureObjectRaw(beginLine, beginCol), missing);
    }

    // ------------------------------------------------------------------
    // 共用小件
    // ------------------------------------------------------------------

    /// <summary>
    /// tagged 尾消费（位置前缀之外的关键字项；值本轮不建，Task 14–18 填）。
    /// 已知 tag 用 ReadTaggedWord 做 present/absent 匹配：Flag 无值，其余吃 1 个值
    /// token（枚举值本轮不校验——§7 的值级对账是后续任务的活）；未知 token 原样
    /// 消费，不猜义。/begin 出现在尾部 = 结构异常 → 整块降级。
    /// 已知 Block 形态的 tagged 项（DAQ 的 STIM/TIMESTAMP_SUPPORTED、SEGMENT 的
    /// CHECKSUM/PAGE、XCP_ON_CAN 的 DAQ_LIST_CAN_ID 等，第三方文件会出现）在尾部
    /// 遇到即按"结构异常"整块降级为原样保真——本轮不建它们的值，宁降级不猜位；
    /// 逐个入模排在 Task 14–18（对应 record 已占位）。
    /// </summary>
    private void ConsumeTaggedTail(string block)
    {
        var tagged = XcpSchema.TaggedOf(block);
        while (Current.Kind != TokenKind.Eof &&
               !(Current.Kind == TokenKind.Keyword && Current.Text == "/end"))
        {
            if (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
                throw new XcpPositionalMismatchException(block, Current.Line,
                    $"unexpected sub-block in tagged tail of {block}");

            var consumed = false;
            for (int i = 0; i < tagged.Count && !consumed; i++)
            {
                if (ReadTaggedWord(tagged[i].Name).Length == 0) continue;
                consumed = true;
                if (tagged[i].Kind != XcpTaggedKind.Flag && !IsBlockBoundary())
                    Consume();   // 值 token
            }
            if (!consumed)
                Consume();   // 未知 token：原样消费（未建模保真）
        }
    }

    /// <summary>吃 "/end BLOCK" 对（块名多为 Identifier，TryConsumeKeyword 只认 Keyword 形态）。</summary>
    private void ExpectBlockEnd(string block)
    {
        if (!TryConsumeKeyword("/end"))
            throw new XcpPositionalMismatchException(block, Current.Line,
                $"expected /end {block}, got {Current.Kind} '{Current.Text}'");
        if (Current.Kind == TokenKind.Identifier &&
            string.Equals(Current.Text, block, StringComparison.OrdinalIgnoreCase))
            Consume();
    }

    private bool IsBlockBoundary() =>
        Current.Kind == TokenKind.Keyword && (Current.Text == "/begin" || Current.Text == "/end");

    private string ReadSubName() =>
        Current.Kind is TokenKind.Identifier or TokenKind.Keyword ? Consume().Text : "?";

    /// <summary>
    /// A2ML Common_Parameters（a2l 342-349 行）+ 传输层（a2l 707-709 行）规定的
    /// scope × 子块白名单（spec §4.2）。MEMORY_SEGMENT 内嵌份与模块级同用
    /// Common_Parameters；XCP_ON_CAN 只挂在传输层 → 只有模块级可见。
    /// </summary>
    private static class XcpWhitelist
    {
        public static bool Allows(XcpIfDataScope scope, string block) => scope switch
        {
            XcpIfDataScope.ModuleLevel => block is "PROTOCOL_LAYER" or "SEGMENT" or "DAQ" or "PAG"
                or "PGM" or "DAQ_EVENT" or "XCP_ON_CAN",
            XcpIfDataScope.MemorySegmentLevel => block is "PROTOCOL_LAYER" or "SEGMENT" or "DAQ"
                or "PAG" or "PGM" or "DAQ_EVENT",
            _ => false,
        };
    }
}

/// <summary>位置项与 schema 不符：整块降级 + 一条 Missing（spec §4.8/§9），不是解析失败。</summary>
internal sealed class XcpPositionalMismatchException : Exception
{
    public string Field { get; }
    public int Line { get; }
    public string Reason { get; }

    public XcpPositionalMismatchException(string field, int line, string reason)
        : base($"{field}: {reason} (line {line})")
    {
        Field = field;
        Line = line;
        Reason = reason;
    }
}
