namespace A2lEditor.Core.IfData;

/// <summary>A2ML 匿名位置字段的类型（A2ML 注释里的 uchar/uint/enum/char[n] 映射）。</summary>
public enum XcpFieldKind { Uint, Ushort, Uchar, Word, String, Enum }

/// <summary>
/// tagged 项的类型。与 <see cref="XcpFieldKind"/> 分开，因为 tagged 侧有
/// Flag / Block / Ulong 这些位置表没有的形态（如 PGM_VERIFY ulong、FREEZE_SUPPORTED 旗标）。
/// </summary>
public enum XcpTaggedKind { Uint, Uchar, Ulong, Enum, Flag, Block }

/// <summary>A2ML 里的匿名位置字段：按 1 起的位置序号取名字与类型。</summary>
public readonly record struct XcpFieldSpec(string Name, XcpFieldKind Kind);

/// <summary>位置前缀之外的 tagged 项：名字 + 值形态（对账与 parse-time 自检共用）。</summary>
public readonly record struct XcpTaggedSpec(string Name, XcpTaggedKind Kind);

/// <summary>
/// A2ML 里的匿名位置字段：块名 → 按 1 起的位置序列。字段名全部抓自 A2ML 注释
///（A2ML 的字段身份只写在注释里，spec §4.1/§7），行号指真机 a2l 样本。
/// 服务两处：解析期自检（XcpReader.ReadPositional）与 §7 的 A2ML 对账测试。
/// </summary>
public static class XcpSchema
{
    private static readonly Dictionary<string, XcpFieldSpec[]> Table = new()
    {
        ["PROTOCOL_LAYER"] = new[]                                    // a2l 747-777
        {
            new XcpFieldSpec("XCP_VERSION", XcpFieldKind.Uint),
            new XcpFieldSpec("T1", XcpFieldKind.Uint), new XcpFieldSpec("T2", XcpFieldKind.Uint),
            new XcpFieldSpec("T3", XcpFieldKind.Uint), new XcpFieldSpec("T4", XcpFieldKind.Uint),
            new XcpFieldSpec("T5", XcpFieldKind.Uint), new XcpFieldSpec("T6", XcpFieldKind.Uint),
            new XcpFieldSpec("T7", XcpFieldKind.Uint),
            new XcpFieldSpec("MAX_CTO", XcpFieldKind.Uchar), new XcpFieldSpec("MAX_DTO", XcpFieldKind.Uint),
            new XcpFieldSpec("BYTE_ORDER", XcpFieldKind.Enum), new XcpFieldSpec("ADDRESS_GRANULARITY", XcpFieldKind.Enum),
        },
        ["DAQ"] = new[]                                                 // a2l 778-807，A2ML struct Daq
        {
            new XcpFieldSpec("STATIC_OR_DYNAMIC", XcpFieldKind.Enum),        // STATIC=0 DYNAMIC=1
            new XcpFieldSpec("MAX_DAQ", XcpFieldKind.Uint),
            new XcpFieldSpec("MAX_EVENT_CHANNEL", XcpFieldKind.Uint),
            new XcpFieldSpec("MIN_DAQ", XcpFieldKind.Uchar),
            new XcpFieldSpec("OPTIMISATION_TYPE", XcpFieldKind.Enum),
            new XcpFieldSpec("ADDRESS_EXTENSION", XcpFieldKind.Enum),
            new XcpFieldSpec("IDENTIFICATION_FIELD_TYPE", XcpFieldKind.Enum),
            new XcpFieldSpec("GRANULARITY_ODT_ENTRY_SIZE_DAQ", XcpFieldKind.Enum),
            new XcpFieldSpec("MAX_ODT_ENTRY_SIZE_DAQ", XcpFieldKind.Uchar),
            new XcpFieldSpec("OVERLOAD_INDICATION", XcpFieldKind.Enum),
        },
        ["EVENT"] = new[] { new XcpFieldSpec("EVENT_CHANNEL_NAME", XcpFieldKind.String),   // char[101]
            new XcpFieldSpec("EVENT_CHANNEL_SHORT_NAME", XcpFieldKind.String),             // char[9]
            new XcpFieldSpec("EVENT_CHANNEL_NUMBER", XcpFieldKind.Uint),
            new XcpFieldSpec("EVENT_CHANNEL_TYPE", XcpFieldKind.Enum),                     // DAQ=1 STIM=2 DAQ_STIM=3
            new XcpFieldSpec("MAX_DAQ_LIST", XcpFieldKind.Uchar),
            new XcpFieldSpec("TIME_CYCLE", XcpFieldKind.Uchar),
            new XcpFieldSpec("TIME_UNIT", XcpFieldKind.Uchar),
            new XcpFieldSpec("PRIORITY", XcpFieldKind.Uchar) },
        ["SECTOR"] = new[] { new XcpFieldSpec("SECTOR_NAME", XcpFieldKind.String),         // char[101]
            new XcpFieldSpec("SECTOR_NUMBER", XcpFieldKind.Uchar),
            new XcpFieldSpec("SECTOR_ADDRESS", XcpFieldKind.Uint),                         // ulong 起始地址
            new XcpFieldSpec("SECTOR_LENGTH", XcpFieldKind.Uint),                          // ulong
            new XcpFieldSpec("CLEAR_SEQUENCE_NUMBER", XcpFieldKind.Uchar),
            new XcpFieldSpec("PROGRAM_SEQUENCE_NUMBER", XcpFieldKind.Uchar),
            new XcpFieldSpec("PROGRAM_METHOD", XcpFieldKind.Uchar) },
        ["SEGMENT"] = new[] { new XcpFieldSpec("SEGMENT_NUMBER", XcpFieldKind.Uchar),
            new XcpFieldSpec("NUMBER_OF_PAGES", XcpFieldKind.Uchar),
            new XcpFieldSpec("ADDRESS_EXTENSION", XcpFieldKind.Uchar),
            new XcpFieldSpec("COMPRESSION_METHOD", XcpFieldKind.Uchar),
            new XcpFieldSpec("ENCRYPTION_METHOD", XcpFieldKind.Uchar) },
        ["ADDRESS_MAPPING"] = new[] { new XcpFieldSpec("SOURCE_ADDRESS", XcpFieldKind.Uint),
            new XcpFieldSpec("DESTINATION_ADDRESS", XcpFieldKind.Uint),
            new XcpFieldSpec("MAPPING_LENGTH", XcpFieldKind.Uint) },
        ["PAG"] = new[] { new XcpFieldSpec("MAX_SEGMENTS", XcpFieldKind.Uchar) },
        ["PGM"] = new[] { new XcpFieldSpec("PGM_MODE", XcpFieldKind.Enum),                 // ABSOLUTE=1 FUNCTIONAL=2 两者=3
            new XcpFieldSpec("MAX_SECTORS", XcpFieldKind.Uchar), new XcpFieldSpec("MAX_CTO_PGM", XcpFieldKind.Uchar) },
        ["DAQ_LIST"] = new[] { new XcpFieldSpec("DAQ_LIST_NUMBER", XcpFieldKind.Uint) },   // A2ML 184 行声明 uint（S1-T19 对账修正：计划 L1803 的 Uchar 是笔误；运行时同查 Number token，无行为变化）
        ["XCP_ON_CAN"] = new[] { new XcpFieldSpec("CAN_VERSION", XcpFieldKind.Uint) },
    };

    // 位置前缀之外的 tagged 项（A2ML taggedstruct/taggedunion）。类型抄错会静默丢值
    //（brief 点名：MAX_ODT_ENTRIES/FIRST_PID 是 uchar、EVENT_FIXED 是 uint、PGM_VERIFY 是 ulong），
    // 所以独立成表并区分 Ulong/Flag/Block。
    private static readonly Dictionary<string, XcpTaggedSpec[]> TaggedTable = new()
    {
        ["PROTOCOL_LAYER"] = new[]                                      // a2l 760-776
        {
            new XcpTaggedSpec("OPTIONAL_CMD", XcpTaggedKind.Enum),                 // ×n，A2ML 36-87 共 52 条
            new XcpTaggedSpec("COMMUNICATION_MODE_SUPPORTED", XcpTaggedKind.Block),// taggedunion：BLOCK/INTERLEAVED
        },
        ["DAQ"] = new[]                                                 // A2ML 100-179，真机未用
        {
            new XcpTaggedSpec("STIM", XcpTaggedKind.Block),
            new XcpTaggedSpec("TIMESTAMP_SUPPORTED", XcpTaggedKind.Block),
        },
        ["DAQ_LIST"] = new[]                                            // a2l 789-796，A2ML 181-215
        {
            new XcpTaggedSpec("DAQ_LIST_TYPE", XcpTaggedKind.Enum),                // DAQ=1 STIM=2 DAQ_STIM=3
            new XcpTaggedSpec("MAX_ODT", XcpTaggedKind.Uchar),
            new XcpTaggedSpec("MAX_ODT_ENTRIES", XcpTaggedKind.Uchar),             // uchar，抄成 uint 会错
            new XcpTaggedSpec("FIRST_PID", XcpTaggedKind.Uchar),                   // uchar
            new XcpTaggedSpec("EVENT_FIXED", XcpTaggedKind.Uint),                  // uint
            new XcpTaggedSpec("PREDEFINED", XcpTaggedKind.Block),
        },
        ["PAG"] = new[] { new XcpTaggedSpec("FREEZE_SUPPORTED", XcpTaggedKind.Flag) },  // 无值旗标
        ["PGM"] = new[]                                                 // a2l 811-824
        {
            new XcpTaggedSpec("SECTOR", XcpTaggedKind.Block),                      // ×n
            new XcpTaggedSpec("COMMUNICATION_MODE_SUPPORTED", XcpTaggedKind.Block),
        },
        ["SEGMENT"] = new[]                                             // a2l 845-854
        {
            new XcpTaggedSpec("CHECKSUM", XcpTaggedKind.Block),
            new XcpTaggedSpec("PAGE", XcpTaggedKind.Block),                        // ×n
            new XcpTaggedSpec("ADDRESS_MAPPING", XcpTaggedKind.Block),             // ×n
            new XcpTaggedSpec("PGM_VERIFY", XcpTaggedKind.Ulong),                  // ulong
        },
        ["XCP_ON_CAN"] = new[]                                          // a2l 825-835，A2ML CAN_Parameters
        {
            new XcpTaggedSpec("CAN_ID_BROADCAST", XcpTaggedKind.Ulong),
            new XcpTaggedSpec("CAN_ID_MASTER", XcpTaggedKind.Ulong),
            new XcpTaggedSpec("CAN_ID_SLAVE", XcpTaggedKind.Ulong),
            new XcpTaggedSpec("BAUDRATE", XcpTaggedKind.Ulong),
            new XcpTaggedSpec("SAMPLE_POINT", XcpTaggedKind.Uchar),
            new XcpTaggedSpec("SAMPLE_RATE", XcpTaggedKind.Enum),                  // SINGLE=1 TRIPLE=3
            new XcpTaggedSpec("BTL_CYCLES", XcpTaggedKind.Uchar),
            new XcpTaggedSpec("SJW", XcpTaggedKind.Uchar),
            new XcpTaggedSpec("SYNC_EDGE", XcpTaggedKind.Enum),                    // SINGLE=1 DUAL=2
            new XcpTaggedSpec("MAX_DLC_REQUIRED", XcpTaggedKind.Flag),
            new XcpTaggedSpec("DAQ_LIST_CAN_ID", XcpTaggedKind.Block),             // ×n
        },
    };

    // 枚举值表：键 "块.字段"，值 (枚举名, 数值)。出处 = 真机文件内嵌 A2ML 的枚举声明
    //（行号见各组注释），不是 ASAM 线上表——两套编号并存且不相等（spec §4.4）。
    private static readonly Dictionary<string, (string, string)[]> EnumTable = new()
    {
        // A2ML 22-29
        ["PROTOCOL_LAYER.BYTE_ORDER"] = new[] { ("BYTE_ORDER_MSB_LAST", "0"), ("BYTE_ORDER_MSB_FIRST", "1") },
        // A2ML 26-29
        ["PROTOCOL_LAYER.ADDRESS_GRANULARITY"] = new[]
            { ("ADDRESS_GRANULARITY_BYTE", "1"), ("ADDRESS_GRANULARITY_WORD", "2"), ("ADDRESS_GRANULARITY_DWORD", "4") },
        // A2ML 36-87 共 52 条；枚举值 = XCP 命令字节码（S2 主站码表对账用）
        ["PROTOCOL_LAYER.OPTIONAL_CMD"] = new[]
        {
            ("GET_COMM_MODE_INFO", "251"), ("GET_ID", "250"), ("SET_REQUEST", "249"), ("GET_SEED", "248"),
            ("UNLOCK", "247"), ("SET_MTA", "246"), ("UPLOAD", "245"), ("SHORT_UPLOAD", "244"),
            ("BUILD_CHECKSUM", "243"), ("TRANSPORT_LAYER_CMD", "242"), ("USER_CMD", "241"), ("DOWNLOAD", "240"),
            ("DOWNLOAD_NEXT", "239"), ("DOWNLOAD_MAX", "238"), ("SHORT_DOWNLOAD", "237"), ("MODIFY_BITS", "236"),
            ("SET_CAL_PAGE", "235"), ("GET_CAL_PAGE", "234"), ("GET_PAG_PROCESSOR_INFO", "233"),
            ("GET_SEGMENT_INFO", "232"), ("GET_PAGE_INFO", "231"), ("SET_SEGMENT_MODE", "230"),
            ("GET_SEGMENT_MODE", "229"), ("COPY_CAL_PAGE", "228"), ("CLEAR_DAQ_LIST", "227"), ("SET_DAQ_PTR", "226"),
            ("WRITE_DAQ", "225"), ("SET_DAQ_LIST_MODE", "224"), ("GET_DAQ_LIST_MODE", "223"),
            ("START_STOP_DAQ_LIST", "222"), ("START_STOP_SYNCH", "221"), ("GET_DAQ_CLOCK", "220"),
            ("READ_DAQ", "219"), ("GET_DAQ_PROCESSOR_INFO", "218"), ("GET_DAQ_RESOLUTION_INFO", "217"),
            ("GET_DAQ_LIST_INFO", "216"), ("GET_DAQ_EVENT_INFO", "215"), ("FREE_DAQ", "214"), ("ALLOC_DAQ", "213"),
            ("ALLOC_ODT", "212"), ("ALLOC_ODT_ENTRY", "211"), ("PROGRAM_START", "210"), ("PROGRAM_CLEAR", "209"),
            ("PROGRAM", "208"), ("PROGRAM_RESET", "207"), ("GET_PGM_PROCESSOR_INFO", "206"),
            ("GET_SECTOR_INFO", "205"), ("PROGRAM_PREPARE", "204"), ("PROGRAM_FORMAT", "203"),
            ("PROGRAM_NEXT", "202"), ("PROGRAM_MAX", "201"), ("PROGRAM_VERIFY", "200"),
        },
        // A2ML 104-107
        ["DAQ.STATIC_OR_DYNAMIC"] = new[] { ("STATIC", "0"), ("DYNAMIC", "1") },
        // A2ML 112-118
        ["DAQ.OPTIMISATION_TYPE"] = new[]
        {
            ("OPTIMISATION_TYPE_DEFAULT", "0"), ("OPTIMISATION_TYPE_ODT_TYPE_16", "1"),
            ("OPTIMISATION_TYPE_ODT_TYPE_32", "2"), ("OPTIMISATION_TYPE_ODT_TYPE_64", "3"),
            ("OPTIMISATION_TYPE_ODT_TYPE_ALIGNMENT", "4"), ("OPTIMISATION_TYPE_MAX_ENTRY_SIZE", "5"),
        },
        // A2ML 119-123
        ["DAQ.ADDRESS_EXTENSION"] = new[]
            { ("ADDRESS_EXTENSION_FREE", "0"), ("ADDRESS_EXTENSION_ODT", "1"), ("ADDRESS_EXTENSION_DAQ", "3") },
        // A2ML 124-129
        ["DAQ.IDENTIFICATION_FIELD_TYPE"] = new[]
        {
            ("IDENTIFICATION_FIELD_TYPE_ABSOLUTE", "0"), ("IDENTIFICATION_FIELD_TYPE_RELATIVE_BYTE", "1"),
            ("IDENTIFICATION_FIELD_TYPE_RELATIVE_WORD", "2"), ("IDENTIFICATION_FIELD_TYPE_RELATIVE_WORD_ALIGNED", "3"),
        },
        // A2ML 130-135
        ["DAQ.GRANULARITY_ODT_ENTRY_SIZE_DAQ"] = new[]
        {
            ("GRANULARITY_ODT_ENTRY_SIZE_DAQ_BYTE", "1"), ("GRANULARITY_ODT_ENTRY_SIZE_DAQ_WORD", "2"),
            ("GRANULARITY_ODT_ENTRY_SIZE_DAQ_DWORD", "4"), ("GRANULARITY_ODT_ENTRY_SIZE_DAQ_DLONG", "8"),
        },
        // A2ML 136-140
        ["DAQ.OVERLOAD_INDICATION"] = new[]
        {
            ("NO_OVERLOAD_INDICATION", "0"), ("OVERLOAD_INDICATION_PID", "1"), ("OVERLOAD_INDICATION_EVENT", "2"),
        },
        // A2ML 211-215
        ["EVENT.EVENT_CHANNEL_TYPE"] = new[] { ("DAQ", "1"), ("STIM", "2"), ("DAQ_STIM", "3") },
        // A2ML 226 行 EVENT 里 TIME_UNIT 是裸 uchar、没有枚举声明；单位编号来自本文件
        // TIMESTAMP_SUPPORTED 的枚举（170-178 行：UNIT_1NS=0 … UNIT_1MS=6 … UNIT_1S=9，
        // 非 XCP 线上表）。套用线上表会把 10 ms 读成 10 µs——采样率差 1000 倍（spec §4.4）。
        ["EVENT.TIME_UNIT"] = new[]
        {
            ("UNIT_1NS", "0"), ("UNIT_10NS", "1"), ("UNIT_100NS", "2"), ("UNIT_1US", "3"), ("UNIT_10US", "4"),
            ("UNIT_100US", "5"), ("UNIT_1MS", "6"), ("UNIT_10MS", "7"), ("UNIT_100MS", "8"), ("UNIT_1S", "9"),
        },
        // A2ML 181-186
        ["DAQ_LIST.DAQ_LIST_TYPE"] = new[] { ("DAQ", "1"), ("STIM", "2"), ("DAQ_STIM", "3") },
        // A2ML 257-261
        ["PGM.PGM_MODE"] = new[]
        {
            ("PGM_MODE_ABSOLUTE", "1"), ("PGM_MODE_FUNCTIONAL", "2"), ("PGM_MODE_ABSOLUTE_AND_FUNCTIONAL", "3"),
        },
        // A2ML 273-285（CHECKSUM 块内枚举）
        ["SEGMENT.CHECKSUM"] = new[]
        {
            ("XCP_ADD_11", "1"), ("XCP_ADD_12", "2"), ("XCP_ADD_14", "3"), ("XCP_ADD_22", "4"), ("XCP_ADD_24", "5"),
            ("XCP_ADD_44", "6"), ("XCP_CRC_16", "7"), ("XCP_CRC_16_CITT", "8"), ("XCP_CRC_32", "9"),
            ("XCP_USER_DEFINED", "255"),
        },
        // A2ML 357-360
        ["XCP_ON_CAN.SAMPLE_RATE"] = new[] { ("SINGLE", "1"), ("TRIPLE", "3") },
        // A2ML 365-368
        ["XCP_ON_CAN.SYNC_EDGE"] = new[] { ("SINGLE", "1"), ("DUAL", "2") },
    };

    /// <summary>§4.1 那 10 个带位置前缀的块名。</summary>
    public static IReadOnlyList<string> Blocks { get; } = Table.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();

    // spec §7.4：schema 是解析期自检的基准，表本身先得自检——首次触达 XcpSchema
    // 时校验 10 个块的位置项数与 OPTIONAL_CMD 码表条数。数字写死在这里（来源：
    // spec §4.1 实测 + brief Step 1），表被改坏时当场炸成可诊断的
    // InvalidOperationException（指名块、实际值、期望值），绝不放它退化成
    // KeyNotFoundException 或静默错位——错位是 §4.1 定义的头号风险面。
    static XcpSchema()
    {
        var expectedCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["PROTOCOL_LAYER"] = 12,   // a2l 747-777
            ["DAQ"] = 10,              // a2l 778-807
            ["DAQ_LIST"] = 1,          // a2l 789-796
            ["EVENT"] = 8,             // a2l 797-806
            ["PAG"] = 1,               // a2l 808-810
            ["PGM"] = 3,               // a2l 811-814
            ["SECTOR"] = 7,            // a2l 815-823
            ["XCP_ON_CAN"] = 1,        // a2l 825-835
            ["SEGMENT"] = 5,           // a2l 845-849
            ["ADDRESS_MAPPING"] = 3,   // a2l 851-854
        };

        foreach (var (block, expected) in expectedCounts)
        {
            if (!Table.TryGetValue(block, out var specs))
                throw new InvalidOperationException(
                    $"XcpSchema self-check: positional table is missing block '{block}' (spec §4.1)");
            if (specs.Length != expected)
                throw new InvalidOperationException(
                    $"XcpSchema self-check: block '{block}' has {specs.Length} positional specs, expected {expected} (spec §4.1)");
        }

        var extras = Table.Keys.Where(k => !expectedCounts.ContainsKey(k)).ToList();
        if (extras.Count > 0)
            throw new InvalidOperationException(
                "XcpSchema self-check: positional table has unexpected blocks: " + string.Join(", ", extras));

        if (!EnumTable.TryGetValue("PROTOCOL_LAYER.OPTIONAL_CMD", out var optionalCmds))
            throw new InvalidOperationException(
                "XcpSchema self-check: enum table is missing 'PROTOCOL_LAYER.OPTIONAL_CMD'");
        if (optionalCmds.Length != 52)
            throw new InvalidOperationException(
                $"XcpSchema self-check: OPTIONAL_CMD has {optionalCmds.Length} entries, expected 52 (A2ML 36-87)");

        // parked (T15) 还账：ReadTaggedUint 查不到 tag 时用 default(XcpTaggedSpec).Kind
        // 表示"按 uint 不设界"——这依赖 XcpTaggedKind.Uint 的枚举序恒为 0。有人重排
        // 枚举就会把"未知 tag 不设界"静默变成别的界限（或反之），在这里当场炸。
        if (default(XcpTaggedKind) != XcpTaggedKind.Uint)
            throw new InvalidOperationException(
                "XcpSchema self-check: XcpTaggedKind.Uint must stay 0 — " +
                "ReadTaggedUint relies on default(XcpTaggedSpec).Kind == Uint meaning 'no bound'");
    }

    public static IReadOnlyList<XcpFieldSpec> PositionalOf(string block) =>
        Table.TryGetValue(block, out var specs) ? specs
            : throw new KeyNotFoundException($"XcpSchema: unknown block '{block}'");

    /// <summary>position 从 1 起；越界/未知块抛 KeyNotFoundException（schema 配置错误要当场炸）。</summary>
    public static XcpFieldSpec Field(string block, int position)
    {
        var specs = PositionalOf(block);
        if (position < 1 || position > specs.Count)
            throw new KeyNotFoundException($"XcpSchema: {block} has no positional item #{position}");
        return specs[position - 1];
    }

    public static IReadOnlyList<XcpTaggedSpec> TaggedOf(string block) =>
        TaggedTable.TryGetValue(block, out var specs) ? specs : Array.Empty<XcpTaggedSpec>();

    /// <summary>枚举声明表；块/字段没配枚举时返回空表（调用方自行决定是否警告）。</summary>
    public static IReadOnlyList<(string Name, string Value)> EnumOf(string block, string field) =>
        EnumTable.TryGetValue(block + "." + field, out var values) ? values : Array.Empty<(string, string)>();
}

