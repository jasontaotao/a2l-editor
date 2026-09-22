using System;
using System.Collections.Generic;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Parsing;

// S1-T13: IF_DATA XCP 顶层挂载。XCP 解析独立成 partial 文件：758 行的主文件不再
// 长胖（brief 文件清单），Task 14–18 逐块填字段时只改这里 + XcpIfData.cs。
// T13 结构走通 + 位置项 schema 自检 + 整块原文保真（spec §8.3）；
// T14 起 PROTOCOL_LAYER 等块的字段值逐块入模（T15–18 沿用同一套原语）。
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

    /// <summary>
    /// uint 值解析：0x/0X 前缀按十六进制，其余按十进制；越界或不可解析 → 整块降级
    /// （读不到就降级，绝不拿默认值凑，spec §4.8）。
    /// </summary>
    private static uint ParseXcpUint(string field, string text, int line)
    {
        try
        {
            var s = text.TrimStart('+');
            var hex = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            var value = ulong.Parse(hex ? s.Substring(2) : s,
                hex ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture);
            if (value > uint.MaxValue)
                throw new XcpPositionalMismatchException(field, line,
                    $"value '{text}' does not fit uint");
            return (uint)value;
        }
        catch (XcpPositionalMismatchException) { throw; }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new XcpPositionalMismatchException(field, line, $"invalid uint value '{text}'");
        }
    }

    /// <summary>ulong 值解析（SECTOR_ADDRESS/SECTOR_LENGTH 按 A2ML 注释是 ulong）。</summary>
    private static ulong ParseXcpUlong(string field, string text, int line)
    {
        try
        {
            var s = text.TrimStart('+');
            var hex = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            var value = ulong.Parse(hex ? s.Substring(2) : s,
                hex ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture);
            return value;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new XcpPositionalMismatchException(field, line, $"invalid ulong value '{text}'");
        }
    }

    /// <summary>
    /// 位置项数值 + schema 界限自检：XcpFieldKind.Uchar 的值 > 255 = 值形态不符 →
    /// 整块降级（T15 给 tagged 侧立了同一口径；T16 补齐位置侧，SECTOR/PAG/PGM 用）。
    /// </summary>
    private uint ReadBoundedPositionalUint(string block, int position)
    {
        var spec = XcpSchema.Field(block, position);
        var t = ReadPositional(block, position);
        var value = ParseXcpUint(spec.Name, t.Text, t.Line);
        if (spec.Kind == XcpFieldKind.Uchar && value > byte.MaxValue)
            throw new XcpPositionalMismatchException(spec.Name, t.Line,
                $"value {value} does not fit uchar (schema: {spec.Name} is Uchar)");
        return value;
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

        // 12 位置项（真机 748-759）。uint 解析失败的形态由 ParseXcpUint 统一降级。
        uint Pos(int p) { var t = ReadPositional("PROTOCOL_LAYER", p); return ParseXcpUint(XcpSchema.Field("PROTOCOL_LAYER", p).Name, t.Text, t.Line); }
        var version = ReadPositional("PROTOCOL_LAYER", 1);   // XCP_VERSION，真机 0x0100
        var xcpVersion = ParseXcpUint("XCP_VERSION", version.Text, version.Line);
        var t1 = Pos(2); var t2 = Pos(3); var t3 = Pos(4); var t4 = Pos(5);
        var t5 = Pos(6); var t6 = Pos(7); var t7 = Pos(8);

        // MAX_CTO/MAX_DTO 可缺（§4.8 不猜默认值）。合法缺位的唯一判据：BYTE_ORDER
        // 枚举 token（值都以 BYTE_ORDER_ 开头，A2ML 26-29）提前到位；其他任何形态
        // （错位的标识符等）都按位置项失败降级，绝不静默吞错。
        uint? maxCto = ReadOptionalPositionalUint(9, missing);
        uint? maxDto = ReadOptionalPositionalUint(10, missing);
        // 位置歧义（MINOR-1）：MAX_CTO 位读到数字、MAX_DTO 位却是提前的 BYTE_ORDER
        // token —— 第三方文件可能把 MAX_DTO 的值错位写成 MAX_CTO。null/值语义保持
        // 不变，但补一条 Missing 让这种换位至少对人可见（§4.8 读不下去要能指到行）。
        if (maxCto.HasValue && !maxDto.HasValue)
            missing.Add(new XcpMissingField("MAX_DTO", Current.Line,
                "positional ambiguity: number found at MAX_CTO slot but BYTE_ORDER token at " +
                "MAX_DTO slot — the value may actually belong to MAX_DTO"));

        var boToken = ReadPositional("PROTOCOL_LAYER", 11);
        var byteOrder = boToken.Text.ToUpperInvariant() switch
        {
            "BYTE_ORDER_MSB_LAST" => XcpByteOrder.MsbLast,
            "BYTE_ORDER_MSB_FIRST" => XcpByteOrder.MsbFirst,
            _ => throw new XcpPositionalMismatchException("BYTE_ORDER", boToken.Line,
                $"unknown BYTE_ORDER value '{boToken.Text}'"),
        };
        var agToken = ReadPositional("PROTOCOL_LAYER", 12);
        var granularity = agToken.Text.ToUpperInvariant() switch
        {
            "ADDRESS_GRANULARITY_BYTE" => XcpAddressGranularity.Byte,
            "ADDRESS_GRANULARITY_WORD" => XcpAddressGranularity.Word,
            "ADDRESS_GRANULARITY_DWORD" => XcpAddressGranularity.DWord,
            _ => throw new XcpPositionalMismatchException("ADDRESS_GRANULARITY", agToken.Line,
                $"unknown ADDRESS_GRANULARITY value '{agToken.Text}'"),
        };

        // OPTIONAL_CMD ×n（真机 760-774，15 条）：命令名必须是 A2ML 36-87 码表内的值，
        // 未知值 = 与 schema 对不上 → 整块降级（绝不把没见过的命令静默入模）。
        var allowedCmds = XcpSchema.EnumOf("PROTOCOL_LAYER", "OPTIONAL_CMD")
            .Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var optional = new List<string>();
        while (ReadTaggedWord("OPTIONAL_CMD").Length > 0)
        {
            var cmd = ReadOptionalEnum()
                ?? throw new XcpPositionalMismatchException("OPTIONAL_CMD", Current.Line,
                    "missing command name after OPTIONAL_CMD");
            if (!allowedCmds.Contains(cmd))
                throw new XcpPositionalMismatchException("OPTIONAL_CMD", Current.Line,
                    $"unknown optional command '{cmd}' (A2ML 36-87)");
            optional.Add(cmd);
        }

        // COMMUNICATION_MODE_SUPPORTED BLOCK SLAVE（真机 775-776）。tagged union：
        // BLOCK 后跟 SLAVE/MASTER 子块，MASTER 里 MAX_BS/MIN_ST 存可空（本机没有 MASTER）。
        bool slave = false, master = false;
        uint? maxBs = null, minSt = null;
        if (ReadTaggedWord("COMMUNICATION_MODE_SUPPORTED").Length > 0)
        {
            var mode = ReadOptionalEnum()
                ?? throw new XcpPositionalMismatchException("COMMUNICATION_MODE_SUPPORTED", Current.Line,
                    "missing mode value (BLOCK/INTERLEAVED)");
            if (mode.Equals("BLOCK", StringComparison.OrdinalIgnoreCase))
            {
                if (ReadTaggedWord("SLAVE").Length > 0) slave = true;
                if (ReadTaggedWord("MASTER").Length > 0)
                {
                    master = true;
                    maxBs = ReadTaggedUint("PROTOCOL_LAYER", "MAX_BS");   // MASTER 不在 TaggedOf 码表 → 无 Uchar 界（T14 行为）
                    minSt = ReadTaggedUint("PROTOCOL_LAYER", "MIN_ST");
                }
            }
            // INTERLEAVED（无 SLAVE/MASTER 子块）：两个旗标保持 false，值不建模。
        }

        ConsumeTaggedTail("PROTOCOL_LAYER");   // 第三方文件可能还有未建模尾巴：原样消费
        ExpectBlockEnd("PROTOCOL_LAYER");
        return new XcpProtocolLayer(version.Text, xcpVersion,
            t1, t2, t3, t4, t5, t6, t7, maxCto, maxDto, byteOrder, granularity,
            optional, slave, master, maxBs, minSt, boToken.Line, missing,
            CaptureObjectRaw(beginLine, beginCol));
    }

    /// <summary>
    /// PROTOCOL_LAYER 的 MAX_CTO/MAX_DTO（位置 9/10）：数字则读值；BYTE_ORDER 枚举
    /// 提前到位 = 合法缺位（null，§4.8）——但缺位要留痕：往 missing 里记一条
    /// "absent" 条目（字段名 + BYTE_ORDER token 行号），第三方文件少了字段时有迹可循；
    /// 其余形态走严格位置读取（必抛 → 整块降级）。
    /// </summary>
    private uint? ReadOptionalPositionalUint(int position, List<XcpMissingField> missing)
    {
        var spec = XcpSchema.Field("PROTOCOL_LAYER", position);
        if (Current.Kind == TokenKind.Number)
        {
            var t = Consume();
            return ParseXcpUint(spec.Name, t.Text, t.Line);
        }
        if (Current.Kind is TokenKind.Identifier or TokenKind.Keyword &&
            Current.Text.StartsWith("BYTE_ORDER_", StringComparison.OrdinalIgnoreCase))
        {
            missing.Add(new XcpMissingField(spec.Name, Current.Line,
                "absent (BYTE_ORDER token arrived early)"));
            return null;
        }
        var bad = ReadPositional("PROTOCOL_LAYER", position);   // 必抛，给出字段名 + 行号
        return ParseXcpUint(spec.Name, bad.Text, bad.Line);
    }

    /// <summary>
    /// tagged 数值项：tag + 值都在才有值，否则 null（§4.8 不猜）。T15 起通用（原 MASTER 专用）。
    /// schema（XcpSchema.TaggedOf）声明为 Uchar 的 tag（MAX_ODT/MAX_ODT_ENTRIES/FIRST_PID 等）
    /// 值 > 255 = 值形态不符 → 抛 XcpPositionalMismatchException 整块降级，绝不静默入模
    /// （0x1000 这类越界值不是"大数字"，是抄错类型的证据）。不在码表内的 tag
    /// （如 MASTER 的 MAX_BS/MIN_ST）查不到 spec，按 uint 不设界——维持 T14 行为。
    /// </summary>
    private uint? ReadTaggedUint(string block, string tag)
    {
        if (ReadTaggedWord(tag).Length == 0) return null;
        if (Current.Kind != TokenKind.Number)
            throw new XcpPositionalMismatchException(tag, Current.Line,
                $"missing numeric value after {tag}");
        var t = Consume();
        var value = ParseXcpUint(tag, t.Text, t.Line);
        var spec = XcpSchema.TaggedOf(block).FirstOrDefault(s =>
            s.Name.Equals(tag, StringComparison.OrdinalIgnoreCase));
        if (spec.Kind == XcpTaggedKind.Uchar && value > byte.MaxValue)
            throw new XcpPositionalMismatchException(tag, t.Line,
                $"value {value} does not fit uchar (schema: {tag} is Uchar)");
        return value;
    }

    private XcpDaq ParseXcpDaq()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();

        // 10 位置项（真机 779-788）。STATIC/DYNAMIC 与 OVERLOAD_INDICATION 语义化成 bool，
        // 未知枚举值 → 整块降级（§4.8 不猜）；OPTIMISATION_TYPE 等四项按 brief 存枚举原文。
        var staticToken = ReadPositional("DAQ", 1);
        var dynamic = staticToken.Text.ToUpperInvariant() switch
        {
            "STATIC" => false,
            "DYNAMIC" => true,
            _ => throw new XcpPositionalMismatchException("STATIC_OR_DYNAMIC", staticToken.Line,
                $"unknown STATIC_OR_DYNAMIC value '{staticToken.Text}' (A2ML: STATIC=0 DYNAMIC=1)"),
        };
        uint Pos(int p) { var t = ReadPositional("DAQ", p); return ParseXcpUint(XcpSchema.Field("DAQ", p).Name, t.Text, t.Line); }
        var maxDaq = Pos(2);
        var maxEventChannel = Pos(3);
        var minDaq = Pos(4);
        var optimisationType = ReadPositional("DAQ", 5).Text;
        var addressExtension = ReadPositional("DAQ", 6).Text;
        var identificationFieldType = ReadPositional("DAQ", 7).Text;
        var granularityOdtEntrySizeDaq = ReadPositional("DAQ", 8).Text;
        var maxOdtEntrySizeDaq = Pos(9);
        var overloadToken = ReadPositional("DAQ", 10);
        var overloadIndication = overloadToken.Text.ToUpperInvariant() switch
        {
            "NO_OVERLOAD_INDICATION" => false,
            "OVERLOAD_INDICATION_PID" or "OVERLOAD_INDICATION_EVENT" => true,
            _ => throw new XcpPositionalMismatchException("OVERLOAD_INDICATION", overloadToken.Line,
                $"unknown OVERLOAD_INDICATION value '{overloadToken.Text}' (A2ML 186-188)"),
        };

        var lists = new List<XcpDaqList>();
        var events = new List<XcpEventChannel>();
        while (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
        {
            int bl = Current.Line;
            Consume();
            var sub = ReadSubName();
            switch (sub)
            {
                case "DAQ_LIST": lists.Add(ParseXcpDaqList(missing)); break;
                case "EVENT":    events.Add(ParseXcpEvent(missing)); break;
                default:
                    // 子块内抛错会冒泡到 DAQ 的 TryBlock → 整块降级（绝不局部猜位续读）。
                    throw new XcpPositionalMismatchException(sub, bl,
                        $"unexpected sub-block {sub} in DAQ");
            }
        }
        ConsumeTaggedTail("DAQ");   // STIM / TIMESTAMP_SUPPORTED（A2ML 100-179，真机未用）
        ExpectBlockEnd("DAQ");
        return new XcpDaq(dynamic, maxDaq, maxEventChannel, minDaq,
            optimisationType, addressExtension, identificationFieldType, granularityOdtEntrySizeDaq,
            maxOdtEntrySizeDaq, overloadIndication, lists, events, missing,
            CaptureObjectRaw(beginLine, beginCol));
    }

    private XcpDaqList ParseXcpDaqList(List<XcpMissingField> missing)
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var numberToken = ReadPositional("DAQ_LIST", 1);   // 真机 790
        var number = ParseXcpUint("DAQ_LIST_NUMBER", numberToken.Text, numberToken.Line);

        // tagged 项（真机 791-795，A2ML 181-215）：tag+值都在才有值；已知 tag 缺席按
        // T14 absent 模式留 Missing（§4.8 有迹可循），值形态/枚举值不符 → 整块降级。
        var direction = ReadDaqListType();
        var maxOdt = ReadTaggedUint("DAQ_LIST", "MAX_ODT");
        var maxOdtEntries = ReadTaggedUint("DAQ_LIST", "MAX_ODT_ENTRIES");   // uchar（brief 点名，抄错会静默错读）
        var firstPid = ReadTaggedUint("DAQ_LIST", "FIRST_PID");              // uchar
        var eventFixed = ReadTaggedUint("DAQ_LIST", "EVENT_FIXED");          // uint

        void Absent(string tag, bool isAbsent)
        {
            if (isAbsent)
                missing.Add(new XcpMissingField(tag, Current.Line,
                    $"absent (no {tag} tagged item in DAQ_LIST)"));
        }
        Absent("DAQ_LIST_TYPE", direction is null);
        Absent("MAX_ODT", maxOdt is null);
        Absent("MAX_ODT_ENTRIES", maxOdtEntries is null);
        Absent("FIRST_PID", firstPid is null);
        Absent("EVENT_FIXED", eventFixed is null);

        ConsumeTaggedTail("DAQ_LIST");      // PREDEFINED 等（Block 形态进尾部 → 结构异常降级）
        ExpectBlockEnd("DAQ_LIST");
        return new XcpDaqList(number, direction ?? "", maxOdt, maxOdtEntries, firstPid, eventFixed,
            CaptureObjectRaw(beginLine, beginCol));
    }

    /// <summary>DAQ_LIST_TYPE 枚举值：必须落在本文件 A2ML 181-186 码表内，未知 → 整块降级。</summary>
    private string? ReadDaqListType()
    {
        if (ReadTaggedWord("DAQ_LIST_TYPE").Length == 0) return null;
        var v = ReadOptionalEnum()
            ?? throw new XcpPositionalMismatchException("DAQ_LIST_TYPE", Current.Line,
                "missing value after DAQ_LIST_TYPE");
        if (!XcpSchema.EnumOf("DAQ_LIST", "DAQ_LIST_TYPE")
                .Any(e => e.Name.Equals(v, StringComparison.OrdinalIgnoreCase)))
            throw new XcpPositionalMismatchException("DAQ_LIST_TYPE", Current.Line,
                $"unknown DAQ_LIST_TYPE value '{v}' (A2ML 181-186: DAQ/STIM/DAQ_STIM)");
        return v;
    }

    private XcpEventChannel ParseXcpEvent(List<XcpMissingField> missing)
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var name = ReadPositional("EVENT", 1).Text;          // "Event0"（真机 798，lexer 已去引号）
        var shortName = ReadPositional("EVENT", 2).Text;     // 真机 799
        var numberToken = ReadPositional("EVENT", 3);
        var number = ParseXcpUint("EVENT_CHANNEL_NUMBER", numberToken.Text, numberToken.Line);

        // EVENT_CHANNEL_TYPE（真机 801）：必须是本文件 A2ML 枚举内的名字，未知 → 降级。
        var typeToken = ReadPositional("EVENT", 4);
        if (!XcpSchema.EnumOf("EVENT", "EVENT_CHANNEL_TYPE")
                .Any(e => e.Name.Equals(typeToken.Text, StringComparison.OrdinalIgnoreCase)))
            throw new XcpPositionalMismatchException("EVENT_CHANNEL_TYPE", typeToken.Line,
                $"unknown EVENT_CHANNEL_TYPE value '{typeToken.Text}' (A2ML: DAQ/STIM/DAQ_STIM)");

        var maxDaqListToken = ReadPositional("EVENT", 5);
        var maxDaqList = ParseXcpUint("MAX_DAQ_LIST", maxDaqListToken.Text, maxDaqListToken.Line);
        var timeCycleToken = ReadPositional("EVENT", 6);
        var timeCycle = ParseXcpUint("TIME_CYCLE", timeCycleToken.Text, timeCycleToken.Line);
        var timeUnitToken = ReadPositional("EVENT", 7);
        var timeUnitCode = ParseXcpUint("TIME_UNIT", timeUnitToken.Text, timeUnitToken.Line);
        var priorityToken = ReadPositional("EVENT", 8);
        var priority = ParseXcpUint("PRIORITY", priorityToken.Text, priorityToken.Line);

        // TIME_UNIT 换算（§4.4 binding）：枚举表 = XcpSchema.EnumOf("EVENT","TIME_UNIT")，
        // 即本文件 A2ML 的 UNIT_1NS=0..UNIT_1S=9——XCP 线上表编号与此差 3 档，S2 线上
        // 比对不能直接比字节值，出处钉死在 TimeUnitBasis。未知编号 / 小于 1µs（整数
        // 微秒表达不了）/ 乘积溢出 uint → Missing + 提醒，绝不猜。
        uint periodMicroseconds = 0;
        var unitEntry = XcpSchema.EnumOf("EVENT", "TIME_UNIT").FirstOrDefault(e =>
            e.Value == timeUnitCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
        string timeUnitBasis;
        if (unitEntry.Name == null)
        {
            timeUnitBasis = "unknown TIME_UNIT code (not in this file's A2ML enum)";
            missing.Add(new XcpMissingField("TIME_UNIT", timeUnitToken.Line,
                $"unknown TIME_UNIT code {timeUnitCode} — not in this file's A2ML enum " +
                "(UNIT_1NS=0..UNIT_1S=9); period not computed"));
        }
        else
        {
            timeUnitBasis = $"A2ML {unitEntry.Name}={timeUnitCode} (this file's enum, not the XCP wire table)";
            if (timeUnitCode < 3)
            {
                // ns 档（UNIT_1NS/10NS/100NS）落在整数微秒以下——宁缺不猜
                missing.Add(new XcpMissingField("TIME_UNIT", timeUnitToken.Line,
                    $"TIME_UNIT {unitEntry.Name}={timeUnitCode} is below 1µs — period is not an " +
                    "integer number of microseconds; period not computed"));
            }
            else
            {
                var total = (ulong)timeCycle * TimeUnitMicrosecondsFactor(timeUnitCode);
                if (total > uint.MaxValue)
                {
                    missing.Add(new XcpMissingField("TIME_CYCLE", timeCycleToken.Line,
                        $"TIME_CYCLE × TIME_UNIT = {total}µs overflows uint — period not computed"));
                }
                else
                {
                    periodMicroseconds = (uint)total;
                }
            }
        }

        ExpectBlockEnd("EVENT");
        return new XcpEventChannel(name, shortName, number, typeToken.Text, maxDaqList,
            timeCycle, timeUnitCode, priority, periodMicroseconds, timeUnitBasis);
    }

    /// <summary>A2ML EVENT.TIME_UNIT 编号 → 周期系数（µs）：UNIT_1US=3 → 1 … UNIT_1S=9 → 10^6。</summary>
    private static uint TimeUnitMicrosecondsFactor(uint code) => code switch
    {
        3 => 1, 4 => 10, 5 => 100, 6 => 1_000, 7 => 10_000, 8 => 100_000, 9 => 1_000_000,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code,
            "TIME_UNIT code below UNIT_1US cannot be expressed in whole microseconds"),
    };

    private XcpPag ParseXcpPag()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        int maxSegmentsLine = Current.Line;   // §4.7-c 报警 Lines 的 PAG 侧 token 行
        var maxSegments = ReadBoundedPositionalUint("PAG", 1);   // 真机 809
        var freeze = ReadTaggedWord("FREEZE_SUPPORTED").Length > 0;   // 无值旗标（真机未用）
        ConsumeTaggedTail("PAG");           // 其余 tagged 项（schema 未配 → 原样消费）
        ExpectBlockEnd("PAG");
        return new XcpPag(maxSegments, freeze, maxSegmentsLine, missing,
            CaptureObjectRaw(beginLine, beginCol));
    }

    private XcpPgm ParseXcpPgm()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();

        // PGM_MODE（真机 812）：枚举值对 XcpSchema.EnumOf("PGM","PGM_MODE") 自检，
        // 未知值 → 整块降级（§4.8 不猜），与 DAQ 的 STATIC/DYNAMIC 同一口径。
        var modeToken = ReadPositional("PGM", 1);
        var mode = modeToken.Text;
        if (!XcpSchema.EnumOf("PGM", "PGM_MODE")
                .Any(e => e.Name.Equals(mode, StringComparison.OrdinalIgnoreCase)))
            throw new XcpPositionalMismatchException("PGM_MODE", modeToken.Line,
                $"'{mode}' is not in PGM.PGM_MODE enum table");
        var maxSectors = ReadBoundedPositionalUint("PGM", 2);    // 真机 813
        var ctoSpec = XcpSchema.Field("PGM", 3);
        var ctoToken = ReadPositional("PGM", 3);                 // 真机 814（=0 是生成缺陷，原样保留）
        var maxCtoPgm = ParseXcpUint(ctoSpec.Name, ctoToken.Text, ctoToken.Line);
        if (maxCtoPgm > byte.MaxValue)
            throw new XcpPositionalMismatchException(ctoSpec.Name, ctoToken.Line,
                $"value {maxCtoPgm} does not fit uchar (schema: {ctoSpec.Name} is Uchar)");

        var sectors = new List<XcpSector>();
        while (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
        {
            Consume();
            var sub = ReadSubName();
            if (sub != "SECTOR")
                throw new XcpPositionalMismatchException(sub, Current.Line,
                    $"unexpected sub-block {sub} in PGM");
            sectors.Add(ParseXcpSector());
        }
        ConsumeTaggedTail("PGM");           // COMMUNICATION_MODE_SUPPORTED（真机未用）
        ExpectBlockEnd("PGM");
        return new XcpPgm(mode, maxSectors, maxCtoPgm, sectors, ctoToken.Line,
            missing, CaptureObjectRaw(beginLine, beginCol));
    }

    private XcpSector ParseXcpSector()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        var name = ReadPositional("SECTOR", 1).Text;             // 真机 816-822，全位置
        var number = ReadBoundedPositionalUint("SECTOR", 2);
        // A2ML 注释：SECTOR_ADDRESS/SECTOR_LENGTH 语义是 ulong——按 ulong 收，
        // 超出 uint 的合法地址不能在这里降级（值域按 A2ML，不按 schema 枚举形态）。
        var addrTok = ReadPositional("SECTOR", 3);
        var address = ParseXcpUlong(XcpSchema.Field("SECTOR", 3).Name, addrTok.Text, addrTok.Line);
        var lenTok = ReadPositional("SECTOR", 4);
        var length = ParseXcpUlong(XcpSchema.Field("SECTOR", 4).Name, lenTok.Text, lenTok.Line);
        var clear = ReadBoundedPositionalUint("SECTOR", 5);
        var programming = ReadBoundedPositionalUint("SECTOR", 6);
        var coding = ReadBoundedPositionalUint("SECTOR", 7);
        ExpectBlockEnd("SECTOR");
        return new XcpSector(name, number, address, length, clear, programming, coding,
            missing, CaptureObjectRaw(beginLine, beginCol));
    }

    private XcpOnCan ParseXcpOnCan()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();

        // CAN_VERSION（真机 826，唯一位置项）
        var verToken = ReadPositional("XCP_ON_CAN", 1);
        var canVersion = ParseXcpUint("CAN_VERSION", verToken.Text, verToken.Line);

        // tagged 项（真机 827-834，A2ML CAN_Parameters）：按 tag 名匹配、顺序无关
        //（第三方文件可能换序），值域/枚举对 XcpSchema 自检——Uchar 超 255 或枚举值
        // 不在码表 → 整块降级（§4.8 不猜）。CAN_ID_MASTER/SLAVE/BAUDRATE schema 声明
        // Ulong，uint 放得下真机值；真超 uint.MaxValue 属值形态不符 → 降级不截断。
        uint? Num(string tag, out int line)
        {
            line = 0;
            if (ReadTaggedWord(tag).Length == 0) return null;
            if (Current.Kind != TokenKind.Number)
                throw new XcpPositionalMismatchException(tag, Current.Line,
                    $"missing numeric value after {tag}");
            var t = Consume();
            line = t.Line;
            var value = ParseXcpUint(tag, t.Text, t.Line);
            var spec = XcpSchema.TaggedOf("XCP_ON_CAN").FirstOrDefault(s =>
                s.Name.Equals(tag, StringComparison.OrdinalIgnoreCase));
            if (spec.Kind == XcpTaggedKind.Uchar && value > byte.MaxValue)
                throw new XcpPositionalMismatchException(tag, t.Line,
                    $"value {value} does not fit uchar (schema: {tag} is Uchar)");
            return value;
        }
        string EnumVal(string tag, string enumKey)
        {
            if (ReadTaggedWord(tag).Length == 0) return "";
            var v = ReadOptionalEnum()
                ?? throw new XcpPositionalMismatchException(tag, Current.Line,
                    $"missing enum value after {tag}");
            if (!XcpSchema.EnumOf("XCP_ON_CAN", enumKey)
                    .Any(e => e.Name.Equals(v, StringComparison.OrdinalIgnoreCase)))
                throw new XcpPositionalMismatchException(tag, Current.Line,
                    $"'{v}' is not in {enumKey} enum table");
            return v;
        }

        uint? master = null, slave = null, baudrate = null, samplePoint = null, btlCycles = null, sjw = null;
        int masterLine = 0, slaveLine = 0;
        string? sampleRate = null, syncEdge = null;
        bool maxDlc = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (Current.Kind is TokenKind.Identifier or TokenKind.Keyword)
        {
            var name = Current.Text.ToUpperInvariant();
            switch (name)
            {
                case "CAN_ID_MASTER":   master = Num("CAN_ID_MASTER", out masterLine); break;
                case "CAN_ID_SLAVE":    slave = Num("CAN_ID_SLAVE", out slaveLine); break;
                case "BAUDRATE":        baudrate = Num("BAUDRATE", out _); break;
                case "SAMPLE_POINT":    samplePoint = Num("SAMPLE_POINT", out _); break;
                case "SAMPLE_RATE":     sampleRate = EnumVal("SAMPLE_RATE", "SAMPLE_RATE"); break;
                case "BTL_CYCLES":      btlCycles = Num("BTL_CYCLES", out _); break;
                case "SJW":             sjw = Num("SJW", out _); break;
                case "SYNC_EDGE":       syncEdge = EnumVal("SYNC_EDGE", "SYNC_EDGE"); break;
                case "MAX_DLC_REQUIRED": ReadTaggedWord("MAX_DLC_REQUIRED"); maxDlc = true; break;
                default:
                    // 未知 identifier（/end 或 CAN_ID_BROADCAST 等）→ 交 tagged 尾处理
                    goto flush;
            }
            seen.Add(name);
        }
    flush:
        ConsumeTaggedTail("XCP_ON_CAN");    // CAN_ID_BROADCAST/DAQ_LIST_CAN_ID 等（真机未用）
        ExpectBlockEnd("XCP_ON_CAN");

        // 非 flag 的已知 tag 缺席要留痕（§4.8 有迹可循，DAQ_LIST Absent 同口径）；
        // MAX_DLC_REQUIRED 是 flag，缺席合法 → 不进 Missing（FREEZE_SUPPORTED 先例）。
        void Absent(string tag)
        {
            if (!seen.Contains(tag))
                missing.Add(new XcpMissingField(tag, Current.Line,
                    $"absent (no {tag} tagged item in XCP_ON_CAN)"));
        }
        Absent("CAN_ID_MASTER"); Absent("CAN_ID_SLAVE"); Absent("BAUDRATE");
        Absent("SAMPLE_POINT"); Absent("SAMPLE_RATE"); Absent("BTL_CYCLES");
        Absent("SJW"); Absent("SYNC_EDGE");

        return new XcpOnCan(canVersion, master ?? 0, slave ?? 0, baudrate ?? 0,
            samplePoint, sampleRate ?? "", btlCycles, sjw, syncEdge ?? "", maxDlc,
            masterLine, slaveLine, missing, CaptureObjectRaw(beginLine, beginCol));
    }

    private XcpSegment ParseXcpSegment()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        // 5 个全位置项，schema 均 Uchar → 走 T16 的界限口径（>255 整块降级）。
        var number = ReadBoundedPositionalUint("SEGMENT", 1);   // 真机 846（内嵌份）
        int numberOfPagesLine = Current.Line;   // §4.7-c 报警 Lines 的 SEGMENT 侧 token 行
        var numberOfPages = ReadBoundedPositionalUint("SEGMENT", 2);
        var addressExtension = ReadBoundedPositionalUint("SEGMENT", 3);
        var compression = ReadBoundedPositionalUint("SEGMENT", 4);
        var encryption = ReadBoundedPositionalUint("SEGMENT", 5);
        var mappings = new List<XcpAddressMapping>();
        while (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
        {
            Consume();
            var sub = ReadSubName();
            switch (sub)
            {
                case "ADDRESS_MAPPING":
                    mappings.Add(ParseXcpAddressMapping());   // 位置项 schema 自检 + 三元组入模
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
        return new XcpSegment(number, numberOfPages, addressExtension, compression, encryption,
            mappings, numberOfPagesLine, missing, CaptureObjectRaw(beginLine, beginCol));
    }

    private XcpAddressMapping ParseXcpAddressMapping()
    {
        int beginLine = Current.Line, beginCol = Current.Column;
        var missing = new List<XcpMissingField>();
        // A2ML 注释口径：三个地址/长度项都是 ulong（ReadPositional 的 Uint 形态只约束
        // token 是数字）；越 ulong 由 ParseXcpUlong 统一抛 → 整块降级（T17 先例）。
        var logical = ReadUlongPositional("ADDRESS_MAPPING", 1);    // 真机 852
        var physical = ReadUlongPositional("ADDRESS_MAPPING", 2);   // 真机 853
        var length = ReadUlongPositional("ADDRESS_MAPPING", 3);     // 真机 854
        ExpectBlockEnd("ADDRESS_MAPPING");
        return new XcpAddressMapping(logical, physical, length, missing,
            CaptureObjectRaw(beginLine, beginCol));
    }

    /// <summary>
    /// ulong 位置项：token 形态仍按 schema（Uint → Number），值域按 A2ML ulong 收。
    /// 与 ReadBoundedPositionalUint 同构，只是上限到 ulong.MaxValue（T18）。
    /// </summary>
    private ulong ReadUlongPositional(string block, int position)
    {
        var t = ReadPositional(block, position);
        return ParseXcpUlong(XcpSchema.Field(block, position).Name, t.Text, t.Line);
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
