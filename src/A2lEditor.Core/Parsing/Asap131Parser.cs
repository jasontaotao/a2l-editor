using System.Globalization;
using System.Text;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Model;
using A2lEditor.Core.Serialization;

namespace A2lEditor.Core.Parsing;

public sealed partial class Asap131Parser
{
    private readonly IReadOnlyList<Token> _tokens;
    private int _pos;
    private readonly List<ParseError> _errors = new();
    private readonly string _rawText;
    private readonly int[] _lineStarts;

    private Asap131Parser(string text)
    {
        _rawText = text;
        _lineStarts = BuildLineStarts(text);
        var lexer = new Asap131Lexer(text);
        _tokens = lexer.Tokenize();
    }

    private static int[] BuildLineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\n') starts.Add(i + 1);
        return starts.ToArray();
    }

    // v0.21 B1: token (line,col) → _rawText 偏移。依赖 B3 修复后的精确行列。
    private int OffsetOf(int line, int col)
    {
        int lineIndex = Math.Clamp(line - 1, 0, _lineStarts.Length - 1);
        return Math.Min(_lineStarts[lineIndex] + Math.Max(col, 1) - 1, _rawText.Length);
    }

    // SkipToMatchingEnd 之后调用：Current 是块后的第一个 token（或 Eof）。
    private A2lUnknownBlock CaptureRawBlock(string blockType, int startLine, int startCol)
    {
        // "/end <NAME>" 的 NAME 不在关键字表时是 Identifier。
        // S1-T9 起 SkipToMatchingEnd 已自己补吃 Identifier 块名，这里保留为双保险
        //（防 /end 名为 Keyword 形态等残余路径），保证 span 完整。
        if (Current.Kind == TokenKind.Identifier && Current.Text == blockType)
            Consume();
        int start = OffsetOf(startLine, startCol);
        int end = Current.Kind == TokenKind.Eof
            ? _rawText.Length
            : OffsetOf(Current.Line, Current.Column);
        var raw = _rawText.Substring(start, Math.Clamp(end - start, 0, _rawText.Length - start));
        return new A2lUnknownBlock(blockType, raw.TrimEnd(), new LineRange(startLine, Current.Line));
    }

    // S1-T11: 与 CaptureRawBlock 同源，但服务于"已建模对象"——把整块原文留在
    // 模型里，语义保存才不至于销毁未建模属性（spec §8.3）。起点取 /begin 坐标，
    // Current 必须已越过 "/end BLOCK_NAME"。
    private string CaptureObjectRaw(int beginLine, int beginCol)
    {
        int start = OffsetOf(beginLine, beginCol);
        int end = Current.Kind == TokenKind.Eof ? _rawText.Length : OffsetOf(Current.Line, Current.Column);
        return _rawText.Substring(start, Math.Clamp(end - start, 0, _rawText.Length - start)).TrimEnd();
    }

    // S1-T11: 未建模尾巴——token 拼行、原样子块独立成行，存成单串（spec §8.3
    // 的简单口径，与 Task 10 的 UnsupportedBody 同一手法；写回时整段 WriteLine）。
    private static string? JoinTail(List<string> tail)
    {
        if (tail.Count == 0) return null;
        var sb = new StringBuilder();
        var line = new List<string>();
        void Flush()
        {
            if (line.Count == 0) return;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(string.Join(" ", line));
            line.Clear();
        }
        foreach (var entry in tail)
        {
            if (entry.Contains('\n'))
            {
                Flush();
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(entry);
            }
            else
            {
                line.Add(entry);
            }
        }
        Flush();
        return sb.ToString();
    }

    // S1-T11: 对象体里模型没吃的 token/子块——原样进尾巴，绝不静默吃。
    // /begin 子块走 SkipToMatchingEnd + CaptureRawBlock 保结构（Task 10 同手法）。
    private void ConsumeUnmodeledTail(List<string> tail)
    {
        while (Current.Kind != TokenKind.Eof &&
               !(Current.Kind == TokenKind.Keyword && Current.Text == "/end"))
        {
            if (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
            {
                int beginLine = Current.Line, beginCol = Current.Column;
                Consume();
                var sub = Current.Kind == TokenKind.Keyword || Current.Kind == TokenKind.Identifier
                    ? Consume().Text : "?";
                _errors.Add(Error($"Unknown block {sub}, preserved verbatim", ErrorSeverity.Warning));
                SkipToMatchingEnd();
                tail.Add(CaptureRawBlock(sub, beginLine, beginCol).RawText);
                continue;
            }
            tail.Add(TailText(Consume()));
            // S1-T12 ledger：尾巴超过合理规模 ⇒ 很可能是 /end 边界错位（畸形输入）。
            // 只提醒不截断——原样保真优先（§8.3），但要让操作者知道解析已不可信。
            if (tail.Count == UnmodeledTailSanityLimit)
                _errors.Add(Error(
                    $"Unmodeled tail exceeded {UnmodeledTailSanityLimit} tokens — possible malformed /end boundary shift",
                    ErrorSeverity.Warning));
        }
    }

    // S1-T12 ledger：未建模尾巴的规模警戒线。真机尾巴（标志/FORMAT 等）都在个位数，
    // 畸形 /end 错位会让尾巴吞掉半份文件——到线即报，宁可误报也不静默。
    private const int UnmodeledTailSanityLimit = 64;

    public static ParseResult<A2lDocument> ParseText(string text)
    {
        var p = new Asap131Parser(text);
        return p.Parse();
    }

    /// <summary>v0.21 C2-1: 解析在后台线程执行（CPU 密集），不阻塞调用线程。</summary>
    public static Task<ParseResult<A2lDocument>> ParseTextAsync(string text, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.Run(() => ParseText(text), ct);
    }

    public static ParseResult<A2lDocument> ParseFile(string path)
    {
        // v0.21 B5: 统一编码入口（UtfUnknown 检测）。旧回退块是死代码 ——
        // Encoding.UTF8.GetString 对非法字节从不抛出（替换为 U+FFFD），
        // 且 GetEncoding("GB18030") 在无 CodePages provider 的 .NET 上会抛异常。
        var (text, encodingWebName, hasBom) = A2lTextFileReader.ReadText(path);
        var parseResult = ParseText(text);
        return parseResult.Value is null
            ? parseResult
            : parseResult with { Value = parseResult.Value with { SourceEncoding = encodingWebName, SourceHasBom = hasBom } };
    }

    private ParseResult<A2lDocument> Parse()
    {
        var version = A2lVersion.V1_31;
        // S1-fix5b: 源版本数值原文（minor token 文本）与文件前导（首个 ASAP2_VERSION 行
        // 之前、无版本行时 /begin PROJECT 行之前的全部原文）——语义 emit 保真用。
        string? sourceVersionText = null;
        string? sourcePreamble = null;
        var hasVersionLine = false;
        string projectName = "", projectComment = "", headerComment = "";
        var modules = new List<A2lModule>();
        var projectUnknownBlocks = new List<A2lUnknownBlock>();  // v0.21 B1
        A2lModCommon? modCommon = null;  // v0.3: track MOD_COMMON block

        // ASAP2_VERSION line
        if (Current.Kind == TokenKind.Keyword && Current.Text == "ASAP2_VERSION")
        {
            hasVersionLine = true;
            sourcePreamble = CapturePreambleUpTo(Current.StartOffset);
            Consume();
            // 期望两个数字（major minor）
            ExpectNumber(out var major);
            var minorToken = Current;
            ExpectNumber(out var minor);
            // S1-fix5b: 记录源文件声明的 minor 原文（如 "40"），emit 时优先回写，
            // 避免 enum 映射把 1 40 降级成 1 31。
            // S1-fix5-polish: 切片止于 minor token 的 EndOffset——行尾注释
            // （如 "/* vhdr */"）属于 token 层装饰，不得吞进版本号原文。
            if (minor > 0 && _rawText is { Length: > 0 })
                sourceVersionText = _rawText[minorToken.StartOffset..minorToken.EndOffset];
            if (major != 1 || minor > 70)
                _errors.Add(Error($"Unsupported ASAP2 version {major}.{minor}", ErrorSeverity.Fatal));
            else if (minor >= 60)
                version = A2lVersion.V1_6x;
        }

        // PROJECT block
        // S1-fix5b: 无版本行时，前导取 /begin PROJECT 之前的全部原文；
        // 有版本行时绝不再截 /begin 之前的文本（否则版本行会被误当前导重复输出）。
        if (!hasVersionLine && Current.Text == "/begin")
            sourcePreamble = CapturePreambleUpTo(Current.StartOffset);
        if (TryConsumeKeyword("/begin"))
        {
            if (TryConsumeKeyword("PROJECT"))
            {
                if (Current.Kind == TokenKind.Identifier) { projectName = Consume().Text; }
                if (Current.Kind == TokenKind.StringLiteral) { projectComment = Consume().Text; }

                // HEADER (optional) — peek before consume to avoid speculative /begin consumption
                if (Current.Kind == TokenKind.Keyword && Current.Text == "/begin" &&
                    _pos + 1 < _tokens.Count && _tokens[_pos + 1].Text == "HEADER")
                {
                    Consume(); // /begin
                    Consume(); // HEADER
                    if (Current.Kind == TokenKind.StringLiteral)
                        headerComment = Consume().Text;
                    TryConsumeKeyword("/end");
                }

                // v0.3: MOD_COMMON (project-level config, e.g. BYTE_ORDER)
                // appears in PROJECT block, BEFORE any MODULE block.
                // 2026-09-27 评审 P0-3：原实现是"前导未知块循环 + MODULE 循环"两段式，
                // MODULE 循环遇到非 MODULE 的 /begin 直接 break——排在 MODULE 之后
                // 的项目级未知块（IF_DATA 变体等）被静默丢弃。合并为单一分派循环：
                // 未知块在 MODULE 前后任意位置都原样捕获。
                while (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
                {
                    var isModule = _pos + 1 < _tokens.Count && _tokens[_pos + 1].Text == "MODULE";
                    int beginLine = Current.Line, beginCol = Current.Column;  // v0.21 B1
                    Consume(); // /begin

                    if (isModule && Current.Kind == TokenKind.Keyword && Current.Text == "MODULE")
                    {
                        Consume(); // MODULE
                        var module = ParseModule(out var moduleRange);
                        TryConsumeKeyword("/end");
                        // S1-T11: MODULE 整块原文随模型走（spec §8.3 对象级保真的模块级数据）。
                        modules.Add(module with { SourceText = CaptureObjectRaw(beginLine, beginCol) });
                        continue;
                    }

                    if (TryConsumeKeyword("MOD_COMMON"))
                    {
                        modCommon = ParseModCommonBody(beginLine, beginCol);
                        continue;
                    }

                    // Other project-level blocks (FUNCTION, COMPU_VTAB, IF_DATA, …)
                    // v0.21 B1: 原样捕获，不再静默丢弃。块名不在关键字表时是 Identifier。
                    var unknownName = Current.Kind == TokenKind.Keyword || Current.Kind == TokenKind.Identifier
                        ? Consume().Text
                        : "?";
                    SkipToMatchingEnd();
                    projectUnknownBlocks.Add(CaptureRawBlock(unknownName, beginLine, beginCol));
                }

                // v0.3 PATCH: if a MODULE-level MOD_COMMON was found (v1.61 layout like
                // samples/BmsModel.a2l), and no PROJECT-level MOD_COMMON was set, lift
                // it to document scope so the v0.3 acceptance gate (ModCommon non-null)
                // passes. PROJECT-level precedence — once set, never overwritten.
                if (modCommon is null && _moduleModCommon is not null)
                {
                    modCommon = _moduleModCommon;
                }
            }
        }

        var doc = new A2lDocument(
            version, projectName, projectComment, headerComment,
            modCommon, modules, _rawText, _rawText.Count(c => c == '\n') + 1,
            projectUnknownBlocks,
            SourceVersionText: sourceVersionText,
            SourcePreamble: sourcePreamble);

        return _errors.Any(e => e.Severity == ErrorSeverity.Fatal)
            ? ParseResult<A2lDocument>.Failure(_errors)
            : ParseResult<A2lDocument>.Partial(doc, _errors);
    }

    // S1-fix5b: 截取 RawText 开头到指定 token 偏移（该 token 所在行行首）之间的原文，
    // 作为文件前导逐字保留。RawText 为空（不可能走 ParseText）或偏移为 0 时返回 null，
    // 语义 emit 行为与旧版一致。
    private string? CapturePreambleUpTo(int tokenStartOffset)
    {
        if (_rawText.Length == 0 || tokenStartOffset <= 0)
            return null;
        // 回退到 token 所在行的行首，把行前缩进留在前导内、行本身交给语义 emit。
        var lineStart = _rawText.LastIndexOf('\n', Math.Min(tokenStartOffset, _rawText.Length) - 1);
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        return _rawText[..lineStart];
    }
    private A2lModule ParseModule(out LineRange range)
    {
        int startLine = Current.Line;
        string name = Current.Kind == TokenKind.Identifier ? Consume().Text : "<unnamed>";
        string comment = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";

        var measurements = new List<A2lMeasurement>();
        var characteristics = new List<A2lCharacteristic>();
        var axisPts = new List<A2lAxisPts>();
        var compuMethods = new List<A2lCompuMethod>();
        var recordLayouts = new List<A2lRecordLayout>();
        var groups = new List<A2lGroup>();
        var axisDescr = new List<A2lAxisDescr>();
        var userRights = new List<A2lUserRights>();
        var versionInfo = new List<A2lVersionInfo>();
        var axisPtsX = new List<A2lAxisPtsX>();  // v0.6: AXIS_PTS_X list
        var unknownBlocks = new List<A2lUnknownBlock>();  // v0.21 B1: 未知块逐字保留
        var memorySegments = new List<A2lMemorySegment>();  // S1-T5: MOD_PAR 容器内的段
        A2lEditor.Core.IfData.XcpIfData? ifDataXcp = null;  // S1-T13: 模块级 IF_DATA XCP 挂载点
        string? moduleModPar = null;  // v0.3: track MOD_PAR comment

        // P0-A fix: only "/end MODULE" (with the matching block-name) terminates
        // a MODULE. A bare "/end" from ANY inner block — e.g. EB-tresos v1.71
        // "/end CHARACTERISTIC" — must NOT be read as the MODULE end. Before this
        // fix, ParseCharacteristic's field-order mismatch (see P0-B, known gap)
        // left the parser sitting on an inner "/end CHARACTERISTIC", which this
        // while-loop consumed as MODULE end → silently truncating the module at
        // the first CHARACTERISTIC (M=0/C=1 with ZERO parse errors on BmsModel.a2l).
        while (!IsModuleEnd(out bool isLoneEnd))
        {
            // A bare "/end <not MODULE>" at MODULE scope is malformed (unmatched
            // closer). Recover by consuming the "/end" + its trailing block-name
            // token and continuing — never silently treat it as MODULE end.
            if (isLoneEnd)
            {
                Consume(); // /end
                if (_pos < _tokens.Count && Current.Kind == TokenKind.Keyword &&
                    Current.Text != "/begin" && Current.Text != "/end")
                    Consume(); // trailing BLOCK_NAME (if any)
                continue;
            }
            if (Current.Kind == TokenKind.Eof)
            {
                _errors.Add(Error("Unexpected EOF inside MODULE", ErrorSeverity.Fatal));
                break;
            }
            if (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
            {
                int beginLine = Current.Line, beginCol = Current.Column;  // v0.21 B1: /begin 坐标
                Consume();
                // v0.21 B1: 未知块名（IF_DATA 等）不在关键字表，是 Identifier —— 同样接受。
                var blockName = Current.Kind == TokenKind.Keyword || Current.Kind == TokenKind.Identifier
                    ? Consume().Text
                    : "?";
                switch (blockName)
                {
                    case "MEASUREMENT":
                        measurements.Add(ParseMeasurement(beginLine, beginCol));
                        break;
                    case "CHARACTERISTIC":
                        characteristics.Add(ParseCharacteristic(beginLine, beginCol));
                        break;
                    case "AXIS_PTS":
                        axisPts.Add(ParseAxisPts(beginLine, beginCol));
                        break;
                    case "COMPU_METHOD":
                        compuMethods.Add(ParseCompuMethod());
                        break;
                    case "RECORD_LAYOUT":
                        recordLayouts.Add(ParseRecordLayout(beginLine, beginCol));
                        break;
                    case "GROUP":
                        groups.Add(ParseGroup(beginLine, beginCol));
                        break;
                    case "MOD_PAR":
                    {
                        // S1-T5: MOD_PAR 是容器，内含 0..n 个 MEMORY_SEGMENT；
                        // 旧实现只取注释就收尾，段块全部漏到 MODULE 层。
                        string mpComment = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
                        moduleModPar = mpComment;
                        ParseModParBody(memorySegments, unknownBlocks);
                        break;
                    }
                    case "MOD_COMMON":
                    {
                        // v0.3 PATCH: MOD_COMMON may appear inside a MODULE block (ASAP2 v1.61
                        // legacy layout, e.g. samples/BmsModel.a2l). Bubbles up to Parse() via
                        // _moduleModCommon so doc.ModCommon is populated. PROJECT-level MOD_COMMON
                        // wins precedence (set first by Parse()).
                        _moduleModCommon = ParseModCommonBody(beginLine, beginCol);
                        break;
                    }
                    case "AXIS_DESCR":
                        axisDescr.Add(ParseAxisDescr(beginLine, beginCol));
                        break;
                    case "USER_RIGHTS":
                        userRights.Add(ParseUserRights());
                        break;
                    case "VERSION":
                        versionInfo.Add(ParseVersionInfo());
                        break;
                    case "AXIS_PTS_X":
                        axisPtsX.Add(ParseAxisPtsX());
                        break;
                    case "IF_DATA" when Current.Kind == TokenKind.Identifier &&
                        string.Equals(Current.Text, "XCP", StringComparison.OrdinalIgnoreCase):
                    {
                        // S1-T13: 模块级 IF_DATA XCP 建模挂载；tag 非 XCP 的 IF_DATA
                        //（CANAPE_ADDRESS_UPDATE 等）仍走 default 原样保真。
                        Consume();   // tag: XCP
                        ifDataXcp = ParseXcpIfData(XcpIfDataScope.ModuleLevel, beginLine, beginCol);
                        break;
                    }
                    default:
                    {
                        // v0.21 B1: 未知块原样捕获（不再仅丢弃），语义保存后仍可回写。
                        _errors.Add(Error($"Unknown block {blockName}, preserved verbatim", ErrorSeverity.Warning));
                        SkipToMatchingEnd();
                        unknownBlocks.Add(CaptureRawBlock(blockName, beginLine, beginCol));
                        break;
                    }
                }
            }
            else
            {
                Consume();
            }
        }

        int endLine = Current.Line;
        range = new LineRange(startLine, endLine);
        return new A2lModule(name, comment, measurements, characteristics, axisPts,
            compuMethods, recordLayouts, groups, moduleModPar,
            axisDescr, userRights, versionInfo, axisPtsX, range, unknownBlocks,
            memorySegments,
            IfDataXcp: ifDataXcp);
    }

    // S1-T5: MOD_PAR 在 ASAP2 里是容器：内含 0..n 个 MEMORY_SEGMENT。旧实现只取
    // 注释就 TryConsumeKeyword("/end") 收尾，导致段块漏到 MODULE 层（spec §1.2
    // 的 MEMORY_SEGMENT 警告成因）。
    private void ParseModParBody(List<A2lMemorySegment> sink, List<A2lUnknownBlock> unknownSink)
    {
        while (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
        {
            int beginLine = Current.Line, beginCol = Current.Column;
            Consume();
            var inner = Current.Kind == TokenKind.Keyword || Current.Kind == TokenKind.Identifier
                ? Consume().Text : "?";
            if (inner == "MEMORY_SEGMENT")
            {
                var seg = TryParseMemorySegment(beginLine, beginCol, unknownSink);
                if (seg is not null) sink.Add(seg);
            }
            else
            {
                _errors.Add(Error($"Unknown block {inner}, preserved verbatim", ErrorSeverity.Warning));
                SkipToMatchingEnd();
                unknownSink.Add(CaptureRawBlock(inner, beginLine, beginCol));
            }
        }
        TryConsumeKeyword("/end");   // MOD_PAR
    }

    // S1-T5: MEMORY_SEGMENT 位置头 7 个 token（name longId memType bank dist
    // addr size）必填。缺任何一项 → 整块降级为原样保真、进 UnknownBlockList
    //（spec §9 "位置项缺失 → 整块不建模"），不拿 0/空值凑。
    private A2lMemorySegment? TryParseMemorySegment(int beginLine, int beginCol,
        List<A2lUnknownBlock> unknownSink)
    {
        int headStart = _pos;
        string name = Current.Kind == TokenKind.Identifier || Current.Kind == TokenKind.StringLiteral
            ? Consume().Text : "";
        string longId = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
        string memType = ConsumeWordOrEmpty();
        string bank = ConsumeWordOrEmpty();
        string dist = ConsumeWordOrEmpty();
        ulong addr = ConsumeNumberOr(0);
        ulong size = ConsumeNumberOr(0);

        // 用消费计数判断缺项而非值判空 —— longId 的合法值可以是空串 ""。
        if (_pos - headStart < 7)
        {
            _errors.Add(Error($"MEMORY_SEGMENT '{name}': positional head incomplete, preserved verbatim",
                ErrorSeverity.Warning));
            _pos = headStart;
            SkipToMatchingEnd();
            unknownSink.Add(CaptureRawBlock("MEMORY_SEGMENT", beginLine, beginCol));
            return null;
        }

        // 尾随标志 ×5：原样存 token 文本（真机是 5 个 "-1"），不猜含义。
        // lexer 把 "-1" 读成 Number token；Symbol '-' 分支仅作防御。
        var tail = new List<string>();
        while (Current.Kind == TokenKind.Number ||
               (Current.Kind == TokenKind.Symbol && Current.Text == "-"))
            tail.Add(Consume().Text);

        // 内嵌块（真机是 /begin IF_DATA XCP /begin SEGMENT，845-856 行）：S1-T18 起
        // IF_DATA XCP 结构化挂进 IfDataXcp；tag 非 XCP 的 IF_DATA 及其他未知内嵌块
        // 仍原样保真进 IfDataBlocks（§8：未建模的东西不丢）。降级路径由 ParseXcpIfData
        // 内部兜（TryBlock），此处不需要额外恢复逻辑。
        A2lEditor.Core.IfData.XcpIfData? ifDataXcp = null;
        var ifData = new List<A2lUnknownBlock>();
        while (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
        {
            int bl = Current.Line, bc = Current.Column;
            Consume();
            string bname = Current.Kind == TokenKind.Keyword || Current.Kind == TokenKind.Identifier
                ? Consume().Text : "?";
            if (bname.Equals("IF_DATA", StringComparison.OrdinalIgnoreCase) &&
                Current.Kind == TokenKind.Identifier &&
                Current.Text.Equals("XCP", StringComparison.OrdinalIgnoreCase))
            {
                Consume();   // tag: XCP
                ifDataXcp = ParseXcpIfData(XcpIfDataScope.MemorySegmentLevel, bl, bc);
            }
            else
            {
                SkipToMatchingEnd();
                ifData.Add(CaptureRawBlock(bname, bl, bc));
            }
        }
        var bodyTail = new List<string>();   // S1-T11: 标志/IF_DATA 之外的未建模项
        ConsumeUnmodeledTail(bodyTail);
        TryConsumeKeyword("/end");
        return new A2lMemorySegment(name, longId, memType, bank, dist, addr, size, tail,
            new LineRange(beginLine, Current.Line),
            IfDataXcp: ifDataXcp, IfDataBlocks: ifData,
            SourceText: CaptureObjectRaw(beginLine, beginCol), BodyTail: JoinTail(bodyTail));
    }

    // S1-T5: 位置项助手 —— 只在 token 类型匹配时消费；不匹配交空值，由调用方
    // 按"位置项缺失 → 整块降级"处理（spec §4.8：读不到就留空，不拿默认值凑）。
    private string ConsumeWordOrEmpty()
    {
        return Current.Kind == TokenKind.Keyword || Current.Kind == TokenKind.Identifier
            ? Consume().Text : "";
    }

    private ulong ConsumeNumberOr(ulong fallback)
    {
        if (Current.Kind != TokenKind.Number) return fallback;
        var (value, _) = ParseEcuAddress(Consume().Text);  // 0x/十进制/字母十六进制同 ECU_ADDRESS 规则
        return value;
    }

    // v0.3 PATCH: stash for MOD_COMMON found inside a MODULE block (v1.61 layout).
    // Bubbles up to Parse() so doc.ModCommon is populated even when BmsModel.a2l-style
    // files place MOD_COMMON inside the only MODULE instead of at PROJECT level.
    private A2lModCommon? _moduleModCommon;

    // v0.3 PATCH: shared MOD_COMMON body parser. Used by both PROJECT-level (Parse())
    // and MODULE-level (ParseModule()) contexts. Assumes the leading "MOD_COMMON" token
    // has already been consumed by the caller.
    private A2lModCommon ParseModCommonBody(int beginLine, int beginCol)
    {
        int mcStartLine = Current.Line;
        string mcComment = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
        A2lByteOrder byteOrder = A2lByteOrder.MSB_LAST;
        ulong? dataSize = null;
        A2lByteOrder? alignmentByteOrder = null;
        ulong? alignmentOffset = null;

        if (TryConsumeKeyword("BYTE_ORDER"))
        {
            if (Current.Kind == TokenKind.Keyword && Current.Text == "MSB_FIRST")
            { byteOrder = A2lByteOrder.MSB_FIRST; Consume(); }
            else if (Current.Kind == TokenKind.Keyword && Current.Text == "MSB_LAST")
            { byteOrder = A2lByteOrder.MSB_LAST; Consume(); }
            else
                _errors.Add(Error("Expected MSB_FIRST or MSB_LAST after BYTE_ORDER",
                                   ErrorSeverity.Warning));
        }
        if (TryConsumeKeyword("DATA_SIZE"))
        {
            if (Current.Kind == TokenKind.Number && ulong.TryParse(Consume().Text, out var n))
            {
                dataSize = n;
            }
        }
        if (TryConsumeKeyword("ALIGNMENT_BYTE_ORDER"))
        {
            if (Current.Kind == TokenKind.Keyword && Current.Text == "MSB_FIRST")
            { alignmentByteOrder = A2lByteOrder.MSB_FIRST; Consume(); }
            else if (Current.Kind == TokenKind.Keyword && Current.Text == "MSB_LAST")
            { alignmentByteOrder = A2lByteOrder.MSB_LAST; Consume(); }
            else
                _errors.Add(Error("Expected MSB_FIRST or MSB_LAST after ALIGNMENT_BYTE_ORDER",
                                   ErrorSeverity.Warning));
        }
        if (TryConsumeKeyword("ALIGNMENT_OFFSET"))
        {
            if (Current.Kind == TokenKind.Number && ulong.TryParse(Consume().Text, out var ao))
                alignmentOffset = ao;
        }
        var mcTail = new List<string>();
        ConsumeUnmodeledTail(mcTail);   // S1-T11: ALIGNMENT_FLOAT 等未建模项原样保留
        TryConsumeKeyword("/end");
        return new A2lModCommon(mcComment, byteOrder, dataSize, alignmentByteOrder, alignmentOffset,
            new LineRange(mcStartLine, Current.Line),
            CaptureObjectRaw(beginLine, beginCol), JoinTail(mcTail));
    }

    private A2lMeasurement ParseMeasurement(int beginLine, int beginCol)
    {
        int startLine = Current.Line;
        string name;
        if (ConsumeIdentifierOrString(out var nameStr))
        {
            name = nameStr;
        }
        else
        {
            _errors.Add(Error("Expected MEASUREMENT name", ErrorSeverity.Error));
            name = "<error>";
        }

        string longId = "";
        if (Current.Kind == TokenKind.StringLiteral) longId = Consume().Text;

        var dataType = ParseDataType(out var dt, out var rawDataType) ? dt : A2lDataType.UBYTE;
        var compuMethod = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        var resolution = ParseNumber();
        var accuracy = ParseNumber();
        var lowerLimit = ParseNumber();
        var upperLimit = ParseNumber();

        ulong ecuAddress = 0;
        string? ecuAddressText = null;
        if (TryConsumeKeyword("ECU_ADDRESS"))
        {
            // v0.21 B2: 无前缀 hex（如 F000）被词法器识别为 Identifier ——
            // 全 hex 字符的 Identifier 也接受为地址。
            if (Current.Kind == TokenKind.Number ||
                (Current.Kind == TokenKind.Identifier && IsAllHexDigits(Current.Text)))
            {
                (ecuAddress, ecuAddressText) = ParseEcuAddress(Current.Text);
                Consume();
            }
        }

        // S1-T11b: 卡片四属性（FORMAT/EXTENDED_LIMITS/READONLY/CAL_ACCESS）建强类型
        // （spec §5.6 断链 1–3 条）；没吃到的交给尾巴（§8.3 同一规矩）。
        var attrs = new ObjectAttrs();
        var tail = new List<string>();
        ConsumeObjectAttributes(attrs, tail);
        // Fix round 1 IMPORTANT-1: MEASUREMENT has no CAL_ACCESS field——helper has already
        // consumed kind/flags into attrs; if not forwarded back to tail it would be a double loss
        // (neither in the model nor in the tail). Same handling as AXIS_PTS.
        if (attrs.CalKind is not null || attrs.CalFlags.Count > 0)
            tail.Add("CAL_ACCESS " + attrs.CalKind +
                     (attrs.CalFlags.Count > 0 ? " " + string.Join(" ", attrs.CalFlags) : ""));
        TryConsumeKeyword("/end");
        return new A2lMeasurement(name, longId, dataType, compuMethod,
            resolution, accuracy, lowerLimit, upperLimit, ecuAddress,
            new LineRange(startLine, Current.Line), ecuAddressText,
            CaptureObjectRaw(beginLine, beginCol), JoinTail(tail),
            Format: attrs.Format,
            ExtLowerLimit: attrs.ExtLower,
            ExtUpperLimit: attrs.ExtUpper,
            IsReadOnly: attrs.ReadOnly ? true : null)
        {
            RawDataType = rawDataType,
        };
    }

    private A2lCharacteristic ParseCharacteristic(int beginLine, int beginCol)
    {
        int startLine = Current.Line;
        var name = Current.Kind == TokenKind.Identifier ? Consume().Text : "<error>";
        string longId = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
        var type = Current.Kind == TokenKind.Identifier ? Consume().Text : "VALUE";

        // S1-T4: 真机（EB/CANape 合并产物，samples/BmsModel.a2l、App_merge_INCA.a2l）书写序：
        //   Type EcuAddress RecordLayout [MaxDiff] [Conversion] LowerLimit UpperLimit
        // 模型声明序是 Type RecordLayout EcuAddress ...——书写序由解析器翻译，字段声明序不动。
        // 两种顺序都可能出现在野外，靠"是不是数值"分派，不靠位置硬吃。
        // 地址允许纯 hex 无 0x 前缀（如 F000）——词法器会识别为 Identifier，
        // 与 ParseMeasurement 的 v0.21 B2 修复同源。
        // S1-T12（§4.8）：位置项读不到就留空（null）+ 警告，不拿 0 凑数。
        ulong? addr = null;
        string? addrText = null;
        if (Current.Kind == TokenKind.Number ||
            (Current.Kind == TokenKind.Identifier && IsAllHexDigits(Current.Text)))
        {
            (addr, addrText) = ParseEcuAddress(Current.Text);
            Consume();
        }
        else
        {
            _errors.Add(Error($"CHARACTERISTIC '{name}': ECU_ADDRESS missing, left empty (no zero-fill)",
                ErrorSeverity.Warning));
        }
        var recordLayout = Current.Kind == TokenKind.Identifier ? Consume().Text : "";

        // MaxDiff 只在"是数值"时吃、Conversion 只在"是标识符"时吃——原实现用
        // Current.Kind != Keyword 判，会把 /end 之后的模块内容吃掉。
        // 附加歧义消解：真机文件（1377/1377）RecordLayout 后固定是
        // MaxDiff Conversion Lower Upper，但无 MaxDiff/Conversion 的简写
        // （RecordLayout Lower Upper，如 "Scalar_UBYTE 0 255"）同样合法。
        // 因此数值仅在后面跟着标识符（即 Conversion 在场）时才按 MaxDiff 吃，
        // 否则留给下面的 LowerLimit，避免把真机下限错吃成 MaxDiff。
        string? maxDiff = null;
        if (Current.Kind == TokenKind.Number && Peek(1).Kind == TokenKind.Identifier)
            maxDiff = Consume().Text;
        string? conversion = null;
        if (Current.Kind == TokenKind.Identifier)
            conversion = Consume().Text;
        var lo = ParseNumber();
        var hi = ParseNumber();

        // S1-T9b: 位置参数读完不提前返回——EXTENDED_LIMITS/MATRIX_DIM/FORMAT 与
        // /begin AXIS_DESCR 子块都归属本对象。旧实现读完上下限就
        // TryConsumeKeyword("/end") 返回，子块被 MODULE 主循环接走挂到
        // module.AxisDescr，对象与轴的对应关系一声不响地丢失。
        var tail = new CharacteristicTail();
        ConsumeCharacteristicTail(tail);
        TryConsumeKeyword("/end");
        ConsumeBlockName(BlockTypes.Characteristic.Keyword);
        return new A2lCharacteristic(name, longId, type, recordLayout, addr, lo, hi,
            maxDiff, conversion, new LineRange(startLine, Current.Line), addrText,
            tail.AxisDescrs,
            tail.MatrixDim.Count > 0 ? tail.MatrixDim.ToArray() : null,
            tail.Format,
            tail.BodyTail.Count > 0 ? tail.BodyTail : null,
            CaptureObjectRaw(beginLine, beginCol),
            ExtLowerLimit: tail.ExtLower,
            ExtUpperLimit: tail.ExtUpper,
            CalAccessKind: tail.CalKind,
            CalAccessFlags: tail.CalFlags.Count > 0 ? tail.CalFlags : null);
    }

    private A2lAxisPts ParseAxisPts(int beginLine, int beginCol)
    {
        int startLine = Current.Line;
        var name = Current.Kind == TokenKind.Identifier ? Consume().Text : "<error>";
        string longId = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";

        // S1-T4: 真机书写序（两个样本一致；samples/BmsModel.a2l 的字段注释可直接对照）：
        //   EcuAddress InputQuantity RecordLayout [MaxDiff] CompuMethod NumberOfAxisPts Lower Upper
        // 模型声明序是 RecordLayout EcuAddress InputQuantity ...——书写序由解析器翻译。
        // 与 ParseCharacteristic 同形：地址靠"是不是数值"分派；无前缀纯 hex 同样接受。
        // S1-T12（§4.8）：位置项读不到就留空（null）+ 警告，不拿 0 凑数。
        ulong? addr = null;
        string? addrText = null;
        if (Current.Kind == TokenKind.Number ||
            (Current.Kind == TokenKind.Identifier && IsAllHexDigits(Current.Text)))
        {
            (addr, addrText) = ParseEcuAddress(Current.Text);
            Consume();
        }
        else
        {
            _errors.Add(Error($"AXIS_PTS '{name}': ECU_ADDRESS missing, left empty (no zero-fill)",
                ErrorSeverity.Warning));
        }
        var inputQty = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        var recordLayout = Current.Kind == TokenKind.Identifier ? Consume().Text : "";

        // MaxDiff 与 ParseCharacteristic 同一歧义规则：数值仅在后面跟标识符时才吃。
        // 2026-09-27 评审 P1-5（§7-1）：MaxDiff 槽位建模范——此前被跳过，编辑入口
        // 落地后语义 emit 会丢位置项。
        string? maxDiff = null;
        if (Current.Kind == TokenKind.Number && Peek(1).Kind == TokenKind.Identifier)
            maxDiff = Consume().Text;
        var compuMethod = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        // S1-T12（§4.8）：点数缺失/溢出时留空（null）+ 警告，不拿 0 凑数。
        int? n = null;
        if (Current.Kind == TokenKind.Number)
        {
            if (int.TryParse(Current.Text, out var parsed)) n = parsed;
            else _errors.Add(Error($"AXIS_PTS '{name}': NUMBER_OF_AXIS_POINTS malformed, left empty (no zero-fill)",
                ErrorSeverity.Warning));
            Consume();
        }
        else
        {
            _errors.Add(Error($"AXIS_PTS '{name}': NUMBER_OF_AXIS_POINTS missing, left empty (no zero-fill)",
                ErrorSeverity.Warning));
        }
        var lo = ParseNumber();
        var hi = ParseNumber();
        // S1-T11b: 普查实测 AXIS_PTS 上 FORMAT/EXTENDED_LIMITS 各 49 处，建强类型；
        // READONLY/CAL_ACCESS 真机 0 处且本轮不建字段——原样转进尾巴，绝不静默吃。
        var attrs = new ObjectAttrs();
        var tail = new List<string>();
        ConsumeObjectAttributes(attrs, tail);
        if (attrs.ReadOnly) tail.Add("READONLY");
        if (attrs.CalKind is not null || attrs.CalFlags.Count > 0)
            tail.Add("CAL_ACCESS " + attrs.CalKind +
                     (attrs.CalFlags.Count > 0 ? " " + string.Join(" ", attrs.CalFlags) : ""));
        TryConsumeKeyword("/end");
        return new A2lAxisPts(name, longId, recordLayout, addr, inputQty, compuMethod,
            n, lo, hi, new LineRange(startLine, Current.Line), addrText,
            CaptureObjectRaw(beginLine, beginCol), JoinTail(tail),
            Format: attrs.Format,
            ExtLowerLimit: attrs.ExtLower,
            ExtUpperLimit: attrs.ExtUpper,
            MaxDiff: maxDiff);
    }

    private A2lAxisPtsX ParseAxisPtsX()
    {
        int startLine = Current.Line;
        string name = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        string longId = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
        string recordLayout = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        // S1-T12（§4.8）：位置项读不到就留空（null）+ 警告，不拿 0 凑数。
        ulong? ecuAddress = null;
        string? ecuAddressText = null;
        if (Current.Kind == TokenKind.Number)
        {
            // v0.21 B2: 按前缀解析并保留原文（与 ParseMeasurement 一致）
            (ecuAddress, ecuAddressText) = ParseEcuAddress(Current.Text);
            Consume();
        }
        else
        {
            _errors.Add(Error($"AXIS_PTS_X '{name}': ECU_ADDRESS missing, left empty (no zero-fill)",
                ErrorSeverity.Warning));
        }
        string inputQty = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        string compuMethod = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        // S1-T12（§4.8）：点数缺失/溢出时留空（null）+ 警告，不拿 0 凑数。
        int? maxAxis = null;
        if (Current.Kind == TokenKind.Number)
        {
            if (int.TryParse(Consume().Text, out var parsed)) maxAxis = parsed;
            else _errors.Add(Error($"AXIS_PTS_X '{name}': MAX_AXIS_POINTS malformed, left empty (no zero-fill)",
                ErrorSeverity.Warning));
        }
        else
        {
            _errors.Add(Error($"AXIS_PTS_X '{name}': MAX_AXIS_POINTS missing, left empty (no zero-fill)",
                ErrorSeverity.Warning));
        }
        string lower = ParseNumber();
        string upper = ParseNumber();
        TryConsumeKeyword("/end");
        return new A2lAxisPtsX(name, longId, recordLayout, ecuAddress, inputQty, compuMethod,
            maxAxis, lower, upper, new LineRange(startLine, Current.Line), ecuAddressText);
    }

    private A2lCompuMethod ParseCompuMethod()
    {
        int startLine = Current.Line;
        // S1-T10 ledger 防御：名字槽不能吃掉 /end（畸形头部双坏时保护块边界）；
        // 不动共享的 ConsumeWordOrEmpty，就地内联守卫。
        var name = Current.Kind is TokenKind.Keyword or TokenKind.Identifier &&
                   !Current.Text.Equals("/end", StringComparison.OrdinalIgnoreCase) &&
                   !Current.Text.Equals("/begin", StringComparison.OrdinalIgnoreCase)
            ? Consume().Text : "<error>";
        string longId = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
        // 换算类型是关键字（RAT_FUNC/IDENTICAL/TAB_VERB/TAB_INH/TAB_NOINTP/FORM）：
        // Keyword 与 Identifier 都得接受，否则整块头部错位且零警告。
        // 防御：畸形头部绝不能吃掉 /begin 或 /end，否则会吞掉外层块边界且零警告。
        var type = Current.Kind is TokenKind.Keyword or TokenKind.Identifier &&
                   !Current.Text.Equals("/begin", StringComparison.OrdinalIgnoreCase) &&
                   !Current.Text.Equals("/end", StringComparison.OrdinalIgnoreCase)
            ? Consume().Text : "";
        var fmt = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
        var unit = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";

        // S1-T20: 表体按类型建模成 CompuConversion（RAT_FUNC/IDENTICAL/FORM/TAB_VERB），
        // 剩余尾巴仍走 UnsupportedBody（如 EXTENDED_LIMITS）；未建模语义的类型
        // （TAB_INH、缺/残 COEFFS、未知类型）落 UnsupportedConversion + 提醒，
        // 绝不静默丢表体、绝不静默返回 0（spec §4.8/§5.3-3）。
        CompuConversion? conversion = null;
        var sawCoeffsKeyword = false;
        string? coeffsProblem = null;   // 残缺 COEFFS/COEFFS_LINEAR 的 §4.8 问题描述
        var body = new StringBuilder();
        var tabLike = type.Equals("TAB_VERB", StringComparison.OrdinalIgnoreCase) ||
                      type.Equals("TAB_NOINTP", StringComparison.OrdinalIgnoreCase);

        while (!(Current.Kind == TokenKind.Keyword &&
                 Current.Text.Equals("/end", StringComparison.OrdinalIgnoreCase)) &&
               Current.Kind != TokenKind.Eof)
        {
            // TAB_VERB/TAB_NOINTP 表体两种书写形态：`COEFFS n` 前缀计数 与 裸
            // `n v1 t1 v2 t2…`。先试结构化读，失败就回退原文尾巴（不吞 token）。
            if (tabLike && conversion is null &&
                (Current.Kind == TokenKind.Number ||
                 (Current.Kind is TokenKind.Keyword or TokenKind.Identifier &&
                  Current.Text.Equals("COEFFS", StringComparison.OrdinalIgnoreCase))))
            {
                int save = _pos;
                var table = TryParseTabVerb(type);
                if (table is not null) { conversion = table; continue; }
                _pos = save;
            }
            // FORM "<formula>"——公式串入模（求值器在 Layout/FormExpression）。
            if (conversion is null &&
                Current.Kind is TokenKind.Keyword or TokenKind.Identifier &&
                Current.Text.Equals("FORM", StringComparison.OrdinalIgnoreCase) &&
                Peek(1).Kind == TokenKind.StringLiteral)
            {
                Consume();
                conversion = new FormConversion(Consume().Text);
                continue;
            }
            if (Current.Kind is TokenKind.Keyword or TokenKind.Identifier &&
                (Current.Text.Equals("COEFFS", StringComparison.OrdinalIgnoreCase) ||
                 Current.Text.Equals("COEFFS_LINEAR", StringComparison.OrdinalIgnoreCase)))
            {
                var isLinearKeyword = Current.Text.Equals("COEFFS_LINEAR", StringComparison.OrdinalIgnoreCase);
                Consume();
                sawCoeffsKeyword = true;
                // F1 fix：按关键字需求数截断消费——linear 只吃 2 个，多余数字落回
                // "未消费尾"（下一圈走 body.Append），绝不静默吞（评审 F1.2）。
                var need = isLinearKeyword ? 2 : 6;
                var nums = new double[6];
                int read = 0;
                for (int i = 0; i < need && Current.Kind == TokenKind.Number; i++)
                    if (double.TryParse(Consume().Text, NumberStyles.Float,
                            CultureInfo.InvariantCulture, out var d)) { nums[i] = d; read++; }
                if (isLinearKeyword && read == 2)
                    conversion = new CoeffsLinearConversion(nums[0], nums[1]);
                else if (!isLinearKeyword && read == 6)
                    conversion = new RatFuncConversion(nums[0], nums[1], nums[2], nums[3], nums[4], nums[5]);
                else
                {
                    // F1 fix（§4.8 不说谎）：残缺 COEFFS 静默补零 = 伪造换算，
                    // 报 degenerate 并降级 UnsupportedConversion（D2 同口径）。
                    coeffsProblem = isLinearKeyword
                        ? $"COEFFS_LINEAR conversion (expected 2 coefficients, got {read})"
                        : $"COEFFS conversion (expected 6 coefficients, got {read})";
                }
            }
            else { body.Append(TailText(Current)).Append(' '); Consume(); }   // S1-T10: 收口成尾巴
        }
        if (Current.Kind == TokenKind.Eof)
            _errors.Add(Error("Unterminated COMPU_METHOD", ErrorSeverity.Error));
        TryConsumeKeyword("/end");

        // S1-T10: 建模换算之外剩下的表体尾巴（TAB_VERB 已入模后的残留、RAT_FUNC 后的
        // EXTENDED_LIMITS 等）原样保真 + 报警，绝不静默吃。
        var unsupportedBody = body.Length > 0 ? body.ToString().Trim() : null;

        if (conversion is null && !sawCoeffsKeyword &&
            type.Equals("IDENTICAL", StringComparison.OrdinalIgnoreCase) && unsupportedBody is null)
        {
            conversion = new IdenticalConversion();
        }
        else if (conversion is null)
        {
            // 换算主体缺位：TAB_INH（本轮不建语义，spec §5.3-3/§5.5-3）、RAT_FUNC 没写
            // COEFFS、残缺 COEFFS、未知类型——原样保真；有表体或显式类型就报提醒。
            conversion = new UnsupportedConversion(type, unsupportedBody ?? "");
            if (coeffsProblem is not null)
                _errors.Add(Error(
                    $"COMPU_METHOD {name}: degenerate {coeffsProblem}, cannot convert — preserved verbatim",
                    ErrorSeverity.Error));
            else if (unsupportedBody is not null || type.Length > 0)
                _errors.Add(Error(UnmodelledMessage(name, type, hasBody: unsupportedBody is not null),
                    ErrorSeverity.Warning));
            // RawBody 已承载表体原文，UnsupportedBody 置空避免模型内双份（writer 只贴一份）
            unsupportedBody = null;
        }
        else if (conversion is RatFuncConversion { } rf && CompuFormula.IsDegenerate(rf))
        {
            // §4.8 不说谎：分子/分母恒 0 不许伪装成可用换算，更不许静默返 0。
            conversion = new UnsupportedConversion(type,
                $"COEFFS {Num(rf.A)} {Num(rf.B)} {Num(rf.C)} {Num(rf.D)} {Num(rf.E)} {Num(rf.F)}");
            _errors.Add(Error(
                $"COMPU_METHOD {name}: degenerate RAT_FUNC conversion (identically-zero numerator or denominator), cannot convert — preserved verbatim",
                ErrorSeverity.Error));
        }
        else if (unsupportedBody is not null)
        {
            _errors.Add(Error(
                $"COMPU_METHOD {name}: conversion body of type {type} not modelled, preserved verbatim",
                ErrorSeverity.Warning));
        }

        return new A2lCompuMethod(name, longId, type, fmt, unit,
            conversion,
            new LineRange(startLine, Current.Line), unsupportedBody);
    }

    // TAB_VERB/TAB_NOINTP 表体：`COEFFS n` 前缀 或 裸 `n v1 t1 …`；失败返回 null
    //（调用方负责回退 _pos，一个 token 都不吃）。
    private TabVerbConversion? TryParseTabVerb(string type)
    {
        if (Current.Kind is TokenKind.Keyword or TokenKind.Identifier &&
            Current.Text.Equals("COEFFS", StringComparison.OrdinalIgnoreCase))
            Consume();
        if (Current.Kind != TokenKind.Number ||
            !double.TryParse(Current.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var count) ||
            count < 0 || count != Math.Floor(count) || count > 100_000)
            return null;
        Consume();
        var points = new List<CompuAxisPoint>((int)count);
        for (int i = 0; i < (int)count; i++)
        {
            if (Current.Kind != TokenKind.Number ||
                !double.TryParse(Consume().Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var raw))
                return null;
            if (Current.Kind != TokenKind.StringLiteral)
                return null;
            points.Add(new CompuAxisPoint(raw, Consume().Text));
        }
        return new TabVerbConversion(
            type.Equals("TAB_NOINTP", StringComparison.OrdinalIgnoreCase),
            points,
            false);
    }

    private static string Num(double d) => d.ToString(CultureInfo.InvariantCulture);

    private static string UnmodelledMessage(string name, string type, bool hasBody) =>
        hasBody
            ? $"COMPU_METHOD {name}: conversion body of type {type} not modelled, preserved verbatim"
            : $"COMPU_METHOD {name}: conversion of type {type} not modelled this round (spec §5.3-3), preserved verbatim";

    private A2lRecordLayout ParseRecordLayout(int beginLine, int beginCol)
    {
        int startLine = Current.Line;
        var name = Current.Kind == TokenKind.Identifier ? Consume().Text : "<error>";
        var entries = new List<RecordLayoutEntry>();
        var tail = new List<string>();   // S1-T11: 模型没吃的行原样保留
        while (!(Current.Kind == TokenKind.Keyword && Current.Text == "/end") &&
               Current.Kind != TokenKind.Eof)
        {
            if (Current.Kind == TokenKind.Identifier || Current.Kind == TokenKind.Keyword)
            {
                var kw = Consume().Text;
                var pos = 0;
                var dt = "";
                var idx = "";
                var addr = "";
                if (Current.Kind == TokenKind.Number) { pos = int.Parse(Consume().Text); }
                if (Current.Kind == TokenKind.Identifier) { dt = Consume().Text; }
                if (Current.Kind == TokenKind.Identifier) { idx = Consume().Text; }
                if (Current.Kind == TokenKind.Identifier) { addr = Consume().Text; }
                ulong? indexIncr = null;
                ulong? indexDecr = null;
                if (TryConsumeKeyword("INDEX_INCR"))
                {
                    if (Current.Kind == TokenKind.Number && ulong.TryParse(Consume().Text, out var ii))
                        indexIncr = ii;
                }
                if (TryConsumeKeyword("INDEX_DECR"))
                {
                    if (Current.Kind == TokenKind.Number && ulong.TryParse(Consume().Text, out var id))
                        indexDecr = id;
                }
                entries.Add(new RecordLayoutEntry(kw, pos, dt, idx, addr, indexIncr, indexDecr));
            }
            else tail.Add(TailText(Consume()));
        }
        TryConsumeKeyword("/end");
        return new A2lRecordLayout(name, entries, new LineRange(startLine, Current.Line),
            CaptureObjectRaw(beginLine, beginCol), JoinTail(tail));
    }

    private A2lGroup ParseGroup(int beginLine, int beginCol)
    {
        int startLine = Current.Line;
        // "Root" 这种组名会被 lexer 判成 ROOT 关键字（OrdinalIgnoreCase）；
        // 按语法 ROOT 标志固定出现在 name longId 之后，所以名字后跟 StringLiteral
        // 时它只能是组名，不是 ROOT 标志。
        string name =
            Current.Kind == TokenKind.Identifier ||
            (Current.Kind == TokenKind.Keyword &&
             Current.Text.Equals("ROOT", StringComparison.OrdinalIgnoreCase) &&
             Peek(1).Kind == TokenKind.StringLiteral)
                ? Consume().Text : "<error>";
        string longId = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
        bool isRoot = TryConsumeKeyword("ROOT");

        var refMeasurements = new List<string>();
        var refCharacteristics = new List<string>();
        var subGroups = new List<A2lGroup>();   // S1-T9：自带 REF_* 的命名 SUB_GROUP
        var refGroups = new List<string>();     // S1-T9：只列子组名的 SUB_GROUP
        while (TryConsumeKeyword("/begin"))
        {
            bool isSubGroup = false;
            if (TryConsumeKeyword("REF_MEASUREMENT"))
                while (Current.Kind == TokenKind.Identifier || Current.Kind == TokenKind.StringLiteral)
                    refMeasurements.Add(Consume().Text);
            else if (TryConsumeKeyword("REF_CHARACTERISTIC"))
                while (Current.Kind == TokenKind.Identifier || Current.Kind == TokenKind.StringLiteral)
                    refCharacteristics.Add(Consume().Text);
            // SUB_GROUP 不在关键字表（真机上是 Identifier），TryConsumeKeyword 只认
            // Keyword 形态 —— 按文本匹配两种形态都接住。
            else if ((Current.Kind == TokenKind.Keyword || Current.Kind == TokenKind.Identifier) &&
                     string.Equals(Current.Text, "SUB_GROUP", StringComparison.OrdinalIgnoreCase))
            {
                Consume();
                ParseSubGroup(refGroups, subGroups);
                isSubGroup = true;
            }
            else
                SkipToMatchingEnd();
            TryConsumeKeyword("/end");
            // SUB_GROUP 的收尾块名是 Identifier，TryConsumeKeyword 吃不掉；残留会让
            // 本循环提前结束、REF_* 漏到模块层 —— 仅在刚收过 SUB_GROUP 时补吃。
            if (isSubGroup && Current.Kind == TokenKind.Identifier &&
                string.Equals(Current.Text, "SUB_GROUP", StringComparison.OrdinalIgnoreCase))
                Consume();
        }
        var tail = new List<string>();   // S1-T11
        ConsumeUnmodeledTail(tail);
        TryConsumeKeyword("/end");
        return new A2lGroup(name, longId, isRoot, refMeasurements, refCharacteristics,
            new LineRange(startLine, Current.Line), subGroups, refGroups,
            CaptureObjectRaw(beginLine, beginCol), JoinTail(tail));
    }

    // S1-T9：SUB_GROUP 两种形态都要活——
    // ① 只列子组名：/begin SUB_GROUP \n Child_A Child_B \n /end SUB_GROUP（真机形状）；
    // ② 命名形态：/begin SUB_GROUP Name "longId" [/begin REF_* … /end] \n /end SUB_GROUP。
    // 判据是"SUB_GROUP 块内有没有 /begin"，不是猜名字个数。
    private void ParseSubGroup(List<string> refGroups, List<A2lGroup> subGroups)
    {
        int startLine = Current.Line;
        if (!SubGroupBlockContainsBegin())
        {
            // 形态①：全部是子组名（StringLiteral 在块内出现即形态②信号，见
            // SubGroupBlockContainsBegin），塞进父组 RefGroups；/end 交给 ParseGroup 的循环收。
            while (Current.Kind == TokenKind.Identifier)
                refGroups.Add(Consume().Text);
            return;
        }

        // 形态②：name longId 后跟自带 REF_* 子块。
        string subName = Current.Kind == TokenKind.Identifier ? Consume().Text : "<error>";
        string subLongId = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
        var subRefsM = new List<string>();
        var subRefsC = new List<string>();
        while (TryConsumeKeyword("/begin"))
        {
            if (TryConsumeKeyword("REF_MEASUREMENT"))
                while (Current.Kind == TokenKind.Identifier || Current.Kind == TokenKind.StringLiteral)
                    subRefsM.Add(Consume().Text);
            else if (TryConsumeKeyword("REF_CHARACTERISTIC"))
                while (Current.Kind == TokenKind.Identifier || Current.Kind == TokenKind.StringLiteral)
                    subRefsC.Add(Consume().Text);
            else
                SkipToMatchingEnd();
            TryConsumeKeyword("/end");
        }
        subGroups.Add(new A2lGroup(subName, subLongId, false, subRefsM, subRefsC,
            new LineRange(startLine, Current.Line)));
        // /end 与 Identifier 块名由 ParseGroup 的循环统一收。
    }

    // 从当前位置（SUB_GROUP 名之后）向前扫到本块的 /end：中途出现 /begin（子 REF_* 块）
    // 或 StringLiteral（命名形态的 longId）即形态②。
    // 边界：畸形输入缺 /end 时会一路只读预扫到 Eof —— 不消费 token，最坏 O(块长)。
    private bool SubGroupBlockContainsBegin()
    {
        for (int i = _pos; i < _tokens.Count; i++)
        {
            var tok = _tokens[i];
            if (tok.Kind == TokenKind.StringLiteral) return true;
            if (tok.Kind != TokenKind.Keyword) continue;
            if (tok.Text == "/begin") return true;
            if (tok.Text == "/end") return false;
        }
        return false;
    }

    private A2lAxisDescr ParseAxisDescr(int beginLine, int beginCol)
    {
        int startLine = Current.Line;
        // S1-T9b: 真机 attribute 是 COM_AXIS 这类词（不在 lexer 关键字表 →
        // Identifier）。旧实现只认 StringLiteral，一旦泄漏到模块级就是字段
        // 整体错位；两种形态都接受，模块级解析路径同样受益。
        string attribute = Current.Kind switch
        {
            TokenKind.StringLiteral => Consume().Text,
            TokenKind.Identifier => Consume().Text,
            _ => ""
        };
        string inputQty = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        string conversion = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        // S1-T12（§4.8）：截断/畸形块 ⇒ null + 警告，绝不伪造 0（DefaultFallbackGuard）。
        ulong? maxAxis = null;
        if (Current.Kind == TokenKind.Number && ulong.TryParse(Consume().Text, out var n))
        {
            maxAxis = n;
        }
        else
        {
            _errors.Add(Error($"AXIS_DESCR '{attribute}': MAX_AXIS_POINTS missing or malformed, left empty (no zero-fill)",
                ErrorSeverity.Warning));
        }
        string lower = ParseNumber();
        string upper = ParseNumber();

        // 六个位置参数之后读到 /end 为止。只认 EXTENDED_LIMITS（上下限槽位，
        // 本轮不建强类型，token 进尾巴）、DEPOSIT <词>、FORMAT "<串>"、
        // AXIS_PTS_REF <标识符>；/begin 子块（VERIFY_TABLE/IF_DATA/AXIS_PTS_X）
        // 原样捕获进尾巴 + 提醒；其余 token 进尾巴，绝不静默吃。
        string? deposit = null, axisPtsRef = null, format = null;
        var tail = new List<string>();
        while (true)
        {
            if (Current.Kind == TokenKind.Eof)
            {
                _errors.Add(Error("Unexpected EOF inside AXIS_DESCR", ErrorSeverity.Fatal));
                break;
            }
            if (Current.Kind == TokenKind.Keyword && Current.Text == "/end")
                break;
            if (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
            {
                int subLine = Current.Line, subCol = Current.Column;
                Consume();
                var sub = Current.Kind == TokenKind.Keyword || Current.Kind == TokenKind.Identifier
                    ? Consume().Text : "?";
                _errors.Add(Error($"Unknown block {sub}, preserved verbatim (inside AXIS_DESCR)",
                    ErrorSeverity.Warning));
                SkipToMatchingEnd();
                tail.Add(CaptureRawBlock(sub, subLine, subCol).RawText);
                continue;
            }
            if (IsTailKeyword("EXTENDED_LIMITS"))
            {
                Consume();
                tail.Add("EXTENDED_LIMITS");
                tail.Add(ParseNumber());
                tail.Add(ParseNumber());
                continue;
            }
            if (IsTailKeyword("DEPOSIT"))
            {
                Consume();
                if (Current.Kind is TokenKind.Identifier or TokenKind.StringLiteral)
                    deposit = Consume().Text;
                continue;
            }
            if (IsTailKeyword("FORMAT"))
            {
                Consume();
                if (Current.Kind == TokenKind.StringLiteral)
                    format = Consume().Text;
                continue;
            }
            if (IsTailKeyword("AXIS_PTS_REF"))
            {
                Consume();
                if (Current.Kind is TokenKind.Identifier or TokenKind.StringLiteral)
                    axisPtsRef = Consume().Text;
                continue;
            }
            tail.Add(TailText(Consume()));
        }
        TryConsumeKeyword("/end");
        ConsumeBlockName("AXIS_DESCR");
        return new A2lAxisDescr(attribute, inputQty, conversion, maxAxis, lower, upper,
            new LineRange(startLine, Current.Line), deposit, axisPtsRef, format,
            tail.Count > 0 ? tail : null,
            CaptureObjectRaw(beginLine, beginCol));
    }

    // S1-T9b: CHARACTERISTIC 位置参数之后的循环——直到 /end 才返回。
    // MATRIX_DIM <n> [<m> [<k>]] 是 VAL_BLK 元素数的唯一来源；FORMAT "<串>"
    // 是对象级显示格式（Task 11b 的属性口子，先保证不被吃丢）；
    // /begin AXIS_DESCR 归属本对象；未知子块（IF_DATA 等）原样捕获进尾巴 +
    // 提醒；其余 token 进尾巴，绝不静默吃。S1-T11b 往本方法追加
    // EXTENDED_LIMITS / CAL_ACCESS 强类型 case（READONLY 真机 0 处，走默认进尾巴）。
    private void ConsumeCharacteristicTail(CharacteristicTail tail)
    {
        while (true)
        {
            if (Current.Kind == TokenKind.Eof)
            {
                _errors.Add(Error("Unexpected EOF inside CHARACTERISTIC", ErrorSeverity.Fatal));
                return;
            }
            if (Current.Kind == TokenKind.Keyword && Current.Text == "/end")
                return;

            if (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
            {
                int beginLine = Current.Line, beginCol = Current.Column;
                Consume();
                var blockName = Current.Kind == TokenKind.Keyword || Current.Kind == TokenKind.Identifier
                    ? Consume().Text
                    : "?";
                if (blockName.Equals("AXIS_DESCR", StringComparison.OrdinalIgnoreCase))
                {
                    tail.AxisDescrs.Add(ParseAxisDescr(beginLine, beginCol));
                }
                else
                {
                    _errors.Add(Error($"Unknown block {blockName}, preserved verbatim (inside CHARACTERISTIC)",
                        ErrorSeverity.Warning));
                    SkipToMatchingEnd();
                    tail.BodyTail.Add(CaptureRawBlock(blockName, beginLine, beginCol).RawText);
                }
                continue;
            }

            if (IsTailKeyword("MATRIX_DIM"))
            {
                Consume();
                while (Current.Kind == TokenKind.Number && tail.MatrixDim.Count < 3 &&
                       uint.TryParse(Current.Text, NumberStyles.Integer,
                           CultureInfo.InvariantCulture, out var dim))
                {
                    tail.MatrixDim.Add(dim);
                    Consume();
                }
                continue;
            }
            if (IsTailKeyword("FORMAT"))
            {
                Consume();
                if (Current.Kind == TokenKind.StringLiteral)
                    tail.Format = Consume().Text;
                continue;
            }
            // S1-T11b: EXTENDED_LIMITS 建强类型，收回 T9b 留在尾巴里的 emit 槽位。
            // Fix round 1 MINOR-1: all-or-nothing——partial parse restores raw text into tail, not typed.
            if (IsTailKeyword("EXTENDED_LIMITS"))
            {
                TryConsumeExtendedLimits(out var extLo, out var extHi, tail.BodyTail);
                if (extLo is not null && extHi is not null)
                {
                    tail.ExtLower = extLo;
                    tail.ExtUpper = extHi;
                }
                continue;
            }
            // S1-T11b: CAL_ACCESS 旗标原样收下，不解释语义（§4.8：读不到就留空，不猜）。
            // 旗标集合在下一个已知属性词/子块处收口，防止吃掉后续属性。
            if (IsTailKeyword("CAL_ACCESS"))
            {
                Consume();
                // S1-T12 ledger：kind 槽加边界守卫——畸形 `CAL_ACCESS /end` 不得吞掉 /end。
                if (Current.Kind is TokenKind.Identifier or TokenKind.Keyword &&
                    !IsObjectAttrBoundary())
                    tail.CalKind = Consume().Text;
                while (Current.Kind is TokenKind.Identifier or TokenKind.Keyword &&
                       !IsObjectAttrBoundary())
                    tail.CalFlags.Add(Consume().Text);
                continue;
            }
            // READONLY 在 CHARACTERISTIC 上真机 0 处且模型本轮不建字段——
            // 走默认分支原样进尾巴，绝不静默吃。

            tail.BodyTail.Add(TailText(Consume()));
        }
    }

    // 尾巴里的 token 原样保文本；字符串重新加引号（lexer 已去引号并反转义，
    // 写回时用同一套 escaper，保证语义 emit 路径不失真）。
    private static string TailText(Token token) => token.Kind == TokenKind.StringLiteral
        ? "\"" + StringLiteralEscaper.Escape(token.Text) + "\""
        : token.Text;

    // MATRIX_DIM/FORMAT 这类属性词不在 lexer 关键字表，真机上是 Identifier；
    // Keyword/Identifier 两种形态都接（与 GROUP 的 SUB_GROUP 同一处理）。
    private bool IsTailKeyword(string word) =>
        Current.Kind is TokenKind.Identifier or TokenKind.Keyword &&
        Current.Text.Equals(word, StringComparison.OrdinalIgnoreCase);

    // /end 之后补吃块名（CHARACTERISTIC/AXIS_DESCR 都是 lexer Keyword），
    // 残留会让上层循环多走一圈。
    private void ConsumeBlockName(string blockName)
    {
        if (Current.Kind is TokenKind.Keyword or TokenKind.Identifier &&
            Current.Text.Equals(blockName, StringComparison.OrdinalIgnoreCase))
            Consume();
    }

    /// <summary>ParseCharacteristic 尾部的局部可变收集器（S1-T9b）。</summary>
    private sealed class CharacteristicTail
    {
        public List<A2lAxisDescr> AxisDescrs { get; } = new();
        public List<uint> MatrixDim { get; } = new();
        public string? Format { get; set; }
        // S1-T11b: EXTENDED_LIMITS / CAL_ACCESS 强类型槽位。
        public double? ExtLower { get; set; }
        public double? ExtUpper { get; set; }
        public string? CalKind { get; set; }
        public List<string> CalFlags { get; } = new();
        public List<string> BodyTail { get; } = new();
    }

    // S1-T11b: MEASUREMENT / AXIS_PTS 共用的对象属性收集器——只为让两个 Parse*
    // 共用一次循环；调用点统一放在 ECU_ADDRESS（或等价位置参数）之后。
    internal sealed class ObjectAttrs
    {
        public string? Format { get; set; }
        public double? ExtLower { get; set; }
        public double? ExtUpper { get; set; }
        public bool ReadOnly { get; set; }
        public string? CalKind { get; set; }
        public List<string> CalFlags { get; } = new();
    }

    // S1-T11b: 只收 S1 要用的四个属性（spec §5.6 断链 1–3 条），扫到 /end 为止；
    // 其余 token/子块按 ConsumeUnmodeledTail 同一规矩原样进 tail，绝不静默吃。
    // 不能"见不认识的就 break"——真机属性无序（AXIS_PTS 上 DEPOSIT 夹在
    // EXTENDED_LIMITS 与 FORMAT 中间，49/49），break 会把 FORMAT 漏进尾巴。
    private void ConsumeObjectAttributes(ObjectAttrs a, List<string> tail)
    {
        while (Current.Kind != TokenKind.Eof &&
               !(Current.Kind == TokenKind.Keyword && Current.Text == "/end"))
        {
            if (Current.Kind is TokenKind.Keyword or TokenKind.Identifier)
            {
                switch (Current.Text)
                {
                    case "FORMAT" when Current.Kind is TokenKind.Identifier or TokenKind.Keyword:
                        Consume();
                        if (Current.Kind == TokenKind.StringLiteral) a.Format = Consume().Text;
                        continue;
                    case "EXTENDED_LIMITS" when Current.Kind is TokenKind.Identifier or TokenKind.Keyword:
                        // Fix round 1 MINOR-1: EXTENDED_LIMITS all-or-nothing——partial parse is not typed
                        // (to avoid emit fabricating a "0"), raw tokens are restored verbatim into tail.
                        TryConsumeExtendedLimits(out var extLo, out var extHi, tail);
                        if (extLo is not null && extHi is not null)
                        {
                            a.ExtLower = extLo;
                            a.ExtUpper = extHi;
                        }
                        continue;
                    case "READONLY" when Current.Kind is TokenKind.Identifier or TokenKind.Keyword:
                        // Reviewer note (fix round 1): ASAP2 spec keyword is READ_ONLY (underscored);
                        // brief/model field name uses READONLY — Task 21 ValueContract align here.
                        // READ_ONLY itself is not parsed this round: it hits the boundary stop set
                        // and stays verbatim in the tail (never lost).
                        Consume();
                        a.ReadOnly = true;
                        continue;
                    case "CAL_ACCESS" when Current.Kind is TokenKind.Identifier or TokenKind.Keyword:
                        // 旗标语义本轮不解释，原样收下（§4.8：读不到就留空，不猜）。
                        Consume();
                        // S1-T12 ledger：kind 槽加边界守卫——畸形 `CAL_ACCESS /end` 不得吞掉 /end。
                        if (Current.Kind is TokenKind.Identifier or TokenKind.Keyword &&
                            !IsObjectAttrBoundary())
                            a.CalKind = Consume().Text;
                        while (Current.Kind is TokenKind.Identifier or TokenKind.Keyword &&
                               !IsObjectAttrBoundary())
                            a.CalFlags.Add(Consume().Text);
                        continue;
                }
            }
            if (Current.Kind == TokenKind.Keyword && Current.Text == "/begin")
            {
                int beginLine = Current.Line, beginCol = Current.Column;
                Consume();
                var sub = Current.Kind == TokenKind.Keyword || Current.Kind == TokenKind.Identifier
                    ? Consume().Text : "?";
                _errors.Add(Error($"Unknown block {sub}, preserved verbatim", ErrorSeverity.Warning));
                SkipToMatchingEnd();
                tail.Add(CaptureRawBlock(sub, beginLine, beginCol).RawText);
                continue;
            }
            tail.Add(TailText(Consume()));
        }
    }

    // Fix round 1 MINOR-2: CAL_ACCESS 旗标集合的收口——
    // ① 词法器 Keyword 词全部停（旗标永远不该是 A2L 关键字，顺带覆盖 /end、/begin、
    //    ECU_ADDRESS 等）；② 已知对象属性词（含 ASAP2 规范拼写 READ_ONLY——
    //    brief/模型字段名用 READONLY，Task 21 对齐时注意这个别名）。
    // 残余（记录在案）：野生输入里不认识的 Identifier 属性词（如 DEPOSIT）仍可能被
    // 错收成旗标——但文本原样进模型并写回，永不丢失；真机 CAL_ACCESS 0 处。
    private bool IsObjectAttrBoundary()
    {
        if (Current.Kind == TokenKind.Keyword) return true;
        if (Current.Kind != TokenKind.Identifier) return true;
        return Current.Text.Equals("FORMAT", StringComparison.OrdinalIgnoreCase) ||
               Current.Text.Equals("EXTENDED_LIMITS", StringComparison.OrdinalIgnoreCase) ||
               Current.Text.Equals("READONLY", StringComparison.OrdinalIgnoreCase) ||
               Current.Text.Equals("READ_ONLY", StringComparison.OrdinalIgnoreCase) ||
               Current.Text.Equals("CAL_ACCESS", StringComparison.OrdinalIgnoreCase) ||
               Current.Text.Equals("MATRIX_DIM", StringComparison.OrdinalIgnoreCase);
    }

    // Fix round 1 MINOR-1: EXTENDED_LIMITS all-or-nothing——两个数值槽都解析成功才
    // 类型化；部分解析（如 `EXTENDED_LIMITS -5 INF`）时把已消费的原文 token 补回
    // overflow（未消费的由调用方默认分支接走），语义 emit 不再凭空补 "0"。
    private void TryConsumeExtendedLimits(out double? lower, out double? upper,
        List<string> overflow)
    {
        Consume(); // EXTENDED_LIMITS
        var loText = PeekRawNumberText();
        lower = ParseDoubleText(loText);
        if (loText is not null) Consume();
        var hiText = PeekRawNumberText();
        upper = ParseDoubleText(hiText);
        if (hiText is not null) Consume();
        if (lower is not null && upper is not null) return;
        overflow.Add("EXTENDED_LIMITS");
        if (loText is not null) overflow.Add(loText);
        if (hiText is not null) overflow.Add(hiText);
        lower = null;
        upper = null;
    }

    private string? PeekRawNumberText() =>
        Current.Kind == TokenKind.Number ? Current.Text : null;

    private static double? ParseDoubleText(string? text) =>
        text is not null &&
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private A2lUserRights ParseUserRights()
    {
        int startLine = Current.Line;
        // userId may be quoted ("X") or unquoted identifier per ASAP2 spec
        // (v1.31 sample 1 puts it in quotes; some v1.61 files omit quotes).
        string userId;
        if (Current.Kind == TokenKind.StringLiteral || Current.Kind == TokenKind.Identifier)
        {
            userId = Consume().Text;
        }
        else { userId = ""; }
        string readAccess = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        string writeAccess = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        string accessMethod = Current.Kind == TokenKind.Identifier ? Consume().Text : "";
        TryConsumeKeyword("/end");
        return new A2lUserRights(userId, readAccess, writeAccess, accessMethod,
            new LineRange(startLine, Current.Line));
    }

    private A2lVersionInfo ParseVersionInfo()
    {
        int startLine = Current.Line;
        string versionNo = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
        DateTime date = DateTime.MinValue;
        // Date is commonly written unquoted (e.g. 2024-01-15) — the lexer treats
        // '2024-01-15' as a single Number token (digits + '-' are allowed in number
        // bodies). Accept both StringLiteral and Number so we capture the source text
        // before invoking DateTime.TryParse with InvariantCulture.
        string dateStr = "";
        if (Current.Kind == TokenKind.StringLiteral || Current.Kind == TokenKind.Number)
        {
            dateStr = Consume().Text;
        }
        if (!string.IsNullOrEmpty(dateStr))
        {
            DateTime.TryParse(dateStr, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date);
        }
        // Vendor may be a quoted string (e.g. "ACME Corp" — common when vendor
        // name contains a space) or a bare identifier (e.g. ACME_Corp).
        string vendor;
        if (Current.Kind == TokenKind.StringLiteral || Current.Kind == TokenKind.Identifier)
        {
            vendor = Consume().Text;
        }
        else { vendor = ""; }
        string description = Current.Kind == TokenKind.StringLiteral ? Consume().Text : "";
        TryConsumeKeyword("/end");
        return new A2lVersionInfo(versionNo, date, vendor, description,
            new LineRange(startLine, Current.Line));
    }

    /// <summary>
    /// 数据类型读取（2026-09-27 评审三轮 ③）：不在 <see cref="A2lDataType"/> 表里的
    /// 类型名（真机存在 A_UINT / BYTE / S_LONG 这类厂商扩展名）一边按最接近的 UBYTE
    /// 建模型（可解码、可显示），一边把原文 token 交出去随模型走——语义 emit / 行级
    /// 补丁重建整块时按原文写回，不再出现"警告说保真、落盘改 UBYTE"的自相矛盾。
    /// 已知类型名一律 rawName = null（不新增第二事实源）。
    /// </summary>
    private bool ParseDataType(out A2lDataType dt, out string? rawName)
    {
        dt = A2lDataType.UBYTE;
        rawName = null;
        if (Current.Kind != TokenKind.Identifier) return false;
        switch (Current.Text)
        {
            case "UBYTE": dt = A2lDataType.UBYTE; break;
            case "SBYTE": dt = A2lDataType.SBYTE; break;
            case "UWORD": dt = A2lDataType.UWORD; break;
            case "SWORD": dt = A2lDataType.SWORD; break;
            case "ULONG": dt = A2lDataType.ULONG; break;
            case "SLONG": dt = A2lDataType.SLONG; break;
            case "FLOAT32_IEEE": dt = A2lDataType.FLOAT32_IEEE; break;
            case "FLOAT64_IEEE": dt = A2lDataType.FLOAT64_IEEE; break;
            // 2026-09-27 评审 P0：BOOLEAN 是 ASAP2 合法类型，不许再静默塌缩成 UBYTE
            //（真机 load→save 即改写，§10.3-2）。
            case "BOOLEAN": dt = A2lDataType.BOOLEAN; break;
            default:
                rawName = Current.Text;
                _errors.Add(Error(
                    $"Data type '{rawName}' is not modelled — decoded as UBYTE, " +
                    $"written back verbatim as {rawName}",
                    ErrorSeverity.Warning));
                break;
        }
        Consume();
        return true;
    }

    private bool ConsumeIdentifierOrString(out string s)
    {
        if (Current.Kind == TokenKind.Identifier || Current.Kind == TokenKind.StringLiteral)
        {
            s = Consume().Text;
            return true;
        }
        s = "";
        return false;
    }

    private string ParseNumber()
    {
        if (Current.Kind == TokenKind.Number) return Consume().Text;
        return "0";
    }

    // v0.21 B2: ECU_ADDRESS radix —— 0x 前缀 → hex；纯数字 → decimal；
    // 含 a-f 字母 → plain hex（ASAP2 文件常无前缀写 hex）。
    // 始终返回原文 token text，供 Writer 原样写回。
    private static (ulong Value, string Text) ParseEcuAddress(string tokenText)
    {
        if (tokenText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            ulong.TryParse(tokenText.Substring(2), NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out var hex);
            return (hex, tokenText);
        }
        if (ulong.TryParse(tokenText, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var dec))
            return (dec, tokenText);
        ulong.TryParse(tokenText, NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var plain);
        return (plain, tokenText);
    }

    private static bool IsAllHexDigits(string s) =>
        s.Length > 0 && s.All(Uri.IsHexDigit);

    private void ExpectNumber(out int value)
    {
        if (Current.Kind == TokenKind.Number && int.TryParse(Current.Text, out value))
            Consume();
        else { value = 0; _errors.Add(Error("Expected number", ErrorSeverity.Error)); }
    }

    private void SkipToMatchingEnd()
    {
        // 粘滞 EOF 下 _pos 钳在最后一个 token（Eof）——循环条件即"Current 不是 Eof"，
        // 否则 depth>0 的截断块会在 Eof 上永远自旋（原来靠越界异常退出，fuzz P2 修）。
        int depth = 1;
        while (_pos < _tokens.Count - 1 && depth > 0)
        {
            if (Current.Kind == TokenKind.Keyword)
            {
                if (Current.Text == "/begin") depth++;
                else if (Current.Text == "/end") depth--;
            }
            if (depth > 0) Consume();
        }
        // 关闭 Plan v0.1.1 verify-bug.md Risks #1（原注释保留）：吃掉把 depth 归零的那对 /end BLOCK_NAME。
        // S1-T9：块名大多是 **Identifier**（SUB_GROUP / MEMORY_SEGMENT / IF_DATA …），
        // TryConsumeKeyword 只吃 Keyword 形态，残留块名会让上层循环提前结束
        // （GROUP 那 29 条警告就是这么来的），所以这里补吃 Identifier 形态。
        if (depth == 0 && TryConsumeKeyword("/end") && Current.Kind == TokenKind.Identifier)
            Consume();
    }

    // P2 fuzz 修复（2026-09-27）：Eof 粘滞——Consume/Current 永不越过最后一个
    // token（lexer 只在末尾放一个 Eof）。此前任何"读到 Eof 还继续吃"的裸循环
    // （如 ParseRecordLayout 的尾巴循环，被字节翻转变异删掉 /end 后触发）都会
    // _tokens[_pos] 越界崩掉整个解析。粘滞 EOF 是流级硬地板，各循环的 Eof
    // 终止判据防自旋。
    private Token Current => _tokens[Math.Min(_pos, _tokens.Count - 1)];

    private Token Consume()
    {
        var token = _tokens[_pos];
        if (_pos < _tokens.Count - 1) _pos++;
        return token;
    }

    // S1-T4: 单步前视——MaxDiff vs LowerLimit 的歧义消解需要看下一个 token。
    private Token Peek(int offset)
    {
        var index = Math.Min(_pos + offset, _tokens.Count - 1);
        return _tokens[index];
    }

    // P0-A fix: returns true if the current token position marks the end of the
    // surrounding MODULE ("/end MODULE"). `isLoneEnd` is set true when the current
    // token IS "/end" but the following block-name is NOT "MODULE" — i.e. an
    // unmatched inner-block closer that must be consumed-and-skipped, never
    // treated as the MODULE end.
    private bool IsModuleEnd(out bool isLoneEnd)
    {
        isLoneEnd = false;
        if (Current.Kind != TokenKind.Keyword || Current.Text != "/end")
            return false;
        if (_pos + 1 < _tokens.Count && _tokens[_pos + 1].Kind == TokenKind.Keyword &&
            string.Equals(_tokens[_pos + 1].Text, "MODULE", StringComparison.OrdinalIgnoreCase))
            return true;
        isLoneEnd = true;
        return false;
    }
    private bool TryConsumeKeyword(string kw)
    {
        if (Current.Kind == TokenKind.Keyword &&
            string.Equals(Current.Text, kw, StringComparison.OrdinalIgnoreCase))
        {
            Consume();
            // A2L grammar: "/end BLOCK_NAME" is written as two tokens. After consuming
            // /end, also consume the matching block-name keyword when present (so callers
            // like TryConsumeKeyword("/end") don't leak the trailing BLOCK_NAME token).
            if (kw == "/end" && _pos < _tokens.Count &&
                Current.Kind == TokenKind.Keyword &&
                Current.Text != "/begin" && Current.Text != "/end")
            {
                Consume();
            }
            return true;
        }
        return false;
    }
    private ParseError Error(string msg, ErrorSeverity sev) =>
        new(Current.Line, Current.Column, msg, sev);
}



