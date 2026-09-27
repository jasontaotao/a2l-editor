using System.Reflection;
using A2lEditor.Core.Model;
using FluentAssertions;
using Xunit;

namespace A2lEditor.Core.Tests.Architecture;

/// <summary>
/// 公开面是包的合同。加一个公开类型 = 改一次名单 + 过一次评审。
/// 守卫依据 spec §3 决定 1 / §12 步 1b："最终以实测数记为 N 并加守卫"。
/// </summary>
public class PublicSurfaceGuardTests
{
    /// <summary>
    /// 名单 = S1-T7 收口后的实际公开类型，N = 51（2026-09-22 裁定：编译闭包实测，
    /// 原 ≤35 是 T6 拆出 Excel 包之前的预估，已废弃）。
    /// 名单注释（谁在用）：
    /// - Model 20 个：A2lDocument 记录签名连通分量整体公开；Excel 包（A2lSkeletonService）
    ///   直接点名其中 16 个并经其公开 API 返回，App 树/CLI 消费其余。
    /// - Parsing 5 个：Asap131Parser/ParseResult/ParseError/ErrorSeverity 被 App+CLI 点名；
    ///   A2lTextFileReader 被 App 的打开文件路径点名（BOM 感知读入）。
    /// - A2lValidator：App 校验菜单 + CLI validate。
    /// - Highlighting 3 个：App 上色（TokenClassifier.Classify → TokenSpan，TokenCategoryToBrush 按类别映射）。
    /// - A2lDocumentWriter：App 存盘 + CLI 各写回命令。
    /// - Diff 7 个：App DiffReportDialog/MergeConflictDialog + CLI diff/merge；接口是公开构造
    ///   函数参数（A2lMergeService(IA2lDiffService)），报告 record 是公开方法返回类型。
    /// - Merge 4 个：App 对话框 + CLI merge apply/threeway；结果类型是公开方法返回类型。
    /// - Services/Addressing 9 个：App Apply Map + CLI map 三命令的 DI 与结果消费；
    ///   MapSymbol/MapCoverageReport/MapApplyResult 是 IMapAlignmentService 公开成员的出参。
    /// - Asap2PackageApi：包门面（新能力唯一落点）。
    /// </summary>
    private static readonly string[] Allowed =
    {
        // Model (20)
        "A2lEditor.Core.Model.A2lDocument", "A2lEditor.Core.Model.A2lModule",
        "A2lEditor.Core.Model.A2lMeasurement", "A2lEditor.Core.Model.A2lCharacteristic",
        "A2lEditor.Core.Model.A2lAxisPts", "A2lEditor.Core.Model.A2lAxisPtsX",
        "A2lEditor.Core.Model.A2lAxisDescr", "A2lEditor.Core.Model.A2lCompuMethod",
        "A2lEditor.Core.Model.A2lRecordLayout", "A2lEditor.Core.Model.RecordLayoutEntry",
        "A2lEditor.Core.Model.A2lGroup", "A2lEditor.Core.Model.A2lModCommon",
        "A2lEditor.Core.Model.A2lUnknownBlock", "A2lEditor.Core.Model.A2lUserRights",
        "A2lEditor.Core.Model.A2lVersionInfo", "A2lEditor.Core.Model.A2lDataType",
        "A2lEditor.Core.Model.A2lByteOrder", "A2lEditor.Core.Model.A2lVersion",
        "A2lEditor.Core.Model.LineRange", "A2lEditor.Core.Model.A2lMemorySegment",
        // Parsing (5)
        "A2lEditor.Core.Parsing.Asap131Parser", "A2lEditor.Core.Parsing.ParseResult`1",
        "A2lEditor.Core.Parsing.ParseError", "A2lEditor.Core.Parsing.ErrorSeverity",
        "A2lEditor.Core.Parsing.A2lTextFileReader",
        // Validation (1)
        "A2lEditor.Core.Validation.A2lValidator",
        // Highlighting (3) — App 上色
        "A2lEditor.Core.Highlighting.TokenClassifier", "A2lEditor.Core.Highlighting.TokenSpan",
        "A2lEditor.Core.Highlighting.TokenCategory",
        // Serialization (3) — SaveGuard 是 spec §9 的存盘前拦截口
        "A2lEditor.Core.Serialization.A2lDocumentWriter",
        "A2lEditor.Core.Serialization.IA2lEmitter",
        "A2lEditor.Core.Serialization.SaveGuard",
        // Diff (7)
        "A2lEditor.Core.Diff.IA2lDiffService", "A2lEditor.Core.Diff.A2lDiffService",
        "A2lEditor.Core.Diff.A2lDiffReport", "A2lEditor.Core.Diff.ModuleDiff",
        "A2lEditor.Core.Diff.BlockDiff", "A2lEditor.Core.Diff.FieldChange",
        "A2lEditor.Core.Diff.DiffKind",
        // Merge (4)
        "A2lEditor.Core.Merge.A2lMergeService", "A2lEditor.Core.Merge.A2lMergeResult",
        "A2lEditor.Core.Merge.A2lThreeWayMergeResult", "A2lEditor.Core.Merge.ThreeWayConflict",
        // Services (5) — MAP 对齐
        "A2lEditor.Core.Services.IMapAlignmentService", "A2lEditor.Core.Services.MapAlignmentService",
        "A2lEditor.Core.Services.MapApplyOptions", "A2lEditor.Core.Services.MapApplyResult",
        // Addressing (5)
        "A2lEditor.Core.Addressing.IMapSymbolTableAdapter", "A2lEditor.Core.Addressing.MapSymbolTableAdapter",
        "A2lEditor.Core.Addressing.MapSymbol", "A2lEditor.Core.Addressing.MapCoverageReport",
        "A2lEditor.Core.Addressing.InvalidMapException",
        // IfData (18) — S1-T13 起：XcpIfData/XcpSchema/占位块 record 是 Phase C 的
        // 公开模型面；Task 14–18 逐块填字段（不新增类型），名单到这里一次加齐。
        "A2lEditor.Core.IfData.XcpIfData", "A2lEditor.Core.IfData.XcpIfDataScope",
        "A2lEditor.Core.IfData.XcpMissingField", "A2lEditor.Core.IfData.XcpFieldKind",
        "A2lEditor.Core.IfData.XcpTaggedKind", "A2lEditor.Core.IfData.XcpFieldSpec",
        "A2lEditor.Core.IfData.XcpTaggedSpec", "A2lEditor.Core.IfData.XcpSchema",
        "A2lEditor.Core.IfData.XcpProtocolLayer", "A2lEditor.Core.IfData.XcpDaq",
        "A2lEditor.Core.IfData.XcpDaqList", "A2lEditor.Core.IfData.XcpEventChannel",
        "A2lEditor.Core.IfData.XcpPag", "A2lEditor.Core.IfData.XcpPgm",
        "A2lEditor.Core.IfData.XcpSector", "A2lEditor.Core.IfData.XcpOnCan",
        "A2lEditor.Core.IfData.XcpSegment", "A2lEditor.Core.IfData.XcpAddressMapping",
        "A2lEditor.Core.IfData.XcpAddressMap",   // S1-T18：地址翻译入口（S2 上传前、S5 写回前的唯一逻辑→物理映射查询）
        "A2lEditor.Core.IfData.XcpByteOrder", "A2lEditor.Core.IfData.XcpAddressGranularity",
        // CrossChecks (2) — S1-T14：ValidationNote/CrossCheckKind 一次定义，T16–18 只加分支
        "A2lEditor.Core.ValidationNote", "A2lEditor.Core.CrossCheckKind",
        // CompuConversion (9) — S1-T20：COMPU_METHOD 换算代数；A2lCompuMethod.Conversion
        // 的多态成员 + 公式唯一落点 CompuFormula（消费者：解析器/Writer/Diff/JSON 快照、
        // S3 ValueContract 解码链按 §5.6 挂在 CompuFormula 上）。
        "A2lEditor.Core.Model.CompuConversion", "A2lEditor.Core.Model.IdenticalConversion",
        "A2lEditor.Core.Model.RatFuncConversion", "A2lEditor.Core.Model.CoeffsLinearConversion",
        "A2lEditor.Core.Model.FormConversion", "A2lEditor.Core.Model.TabVerbConversion",
        "A2lEditor.Core.Model.CompuAxisPoint", "A2lEditor.Core.Model.UnsupportedConversion",
        "A2lEditor.Core.Model.CompuFormula",
        // Layout (2) — S1-T20：受限 FORM 求值器（§5.3-3 FORM 换算要能解码；S3 解码链消费）。
        "A2lEditor.Core.Layout.FormExpression", "A2lEditor.Core.Layout.FormNotSupportedException",
        // Layout (13) — S1-T21：解码链（spec §5.2/§5.3）。ValueContract/ContractSet 是
        // Asap2PackageApi.Contracts(doc) 的返回面（S2 收包线程查询 + Task 22 索引 +
        // Task 25 host 消费）；ByteLayout/ValueSegment/AxisInfo 是合同成员类型；
        // ValueNote/MissingCause 是 §5.3-6 归因枚举的承载；AccessSource/A2lObjectCategory
        // 是 §5.5-2 权限推断与对象类别；DecodeException 是 §4.8 解码失败的异常出口；
        // ValueFragment 是 §5.3-2 反查索引的返回形状；AcquisitionSuitability 是
        // §11.5 获取方式适配性判定（Task 22 续形）。
        "A2lEditor.Core.Layout.ValueContract", "A2lEditor.Core.Layout.ValueContractFactory",
        "A2lEditor.Core.Layout.ContractSet", "A2lEditor.Core.Layout.ValueFragment",
        "A2lEditor.Core.Layout.ValueSegment", "A2lEditor.Core.Layout.AxisInfo",
        "A2lEditor.Core.Layout.AcquisitionSuitability", "A2lEditor.Core.Layout.ByteLayout",
        "A2lEditor.Core.Layout.ValueNote", "A2lEditor.Core.Layout.MissingCause",
        "A2lEditor.Core.Layout.AccessSource", "A2lEditor.Core.Layout.A2lObjectCategory",
        "A2lEditor.Core.Layout.DecodeException",
        // Layout (3) — S1-T22：反查索引与路由（spec §5.3-2/§5.3-4）。AcquisitionPlan 是
        // 解析期建好的两张反查索引（PID+ODT+条目 → 段、地址 → 段归属；S2 收包线程
        // Trace 叠加 + DAQ 打包规划消费，占位编号待 S2 真实映射替换）；AcquisitionRoute
        // 是适配性路由位（无来源的位不置位，§5.6 判据 3）。AcquisitionSuitability 续形
        // （Routes/Reasons）不新增类型。
        "A2lEditor.Core.Layout.AcquisitionPlan", "A2lEditor.Core.Layout.AcquisitionRoute",
        // Layout (5) — S1-T23：契约快照（spec §5.3-5/§5.3-6）。ContractSnapshot/
        // A2lFingerprint/SnapshottedContract/SnapshottedConversion 是 S4 记录文件的
        // JSON 契约面（快照字段值类型平铺，判别符改名也读得回；Conversion 平铺形状
        // 不复用多态 CompuConversion——brief 预计 ~106，多出的就是 SnapshottedConversion）。
        // ContractSnapshotCodec 是编解码入口（只靠快照也能 Decode，spec §5.3-5 硬要求）；
        // Asap2PackageApi.ExportSnapshot/ImportSnapshot 经它落。
        "A2lEditor.Core.Layout.ContractSnapshot", "A2lEditor.Core.Layout.A2lFingerprint",
        "A2lEditor.Core.Layout.SnapshottedContract", "A2lEditor.Core.Layout.SnapshottedConversion",
        "A2lEditor.Core.Layout.ContractSnapshotCodec",        // Package facade (1)
        "A2lEditor.Core.Asap2PackageApi",
        // Services (2) — S1-T25-fix3：MAP 地址应用的外科手术补丁（用户验收实踩：
        // 语义 emit 全文件重排摧毁真机排版，34,748/35,844 行 diff）。MapTextPatcher
        // 在被编辑对象 SourceLines 行区间内只替换 ECU_ADDRESS token 行；MapAddressUpdate
        // 是 ApplyAddresses → 补丁的输入（对象名 + 新地址 + 原文行区间）。App ApplyMap
        // 与 CLI map update 共用；补丁不可落位时调用方回退语义 emit。
        "A2lEditor.Core.Services.MapTextPatcher", "A2lEditor.Core.Services.MapAddressUpdate",
        // 2026-09-27 评审 P0-4：SaveGuard 移到 WriteToFile 落盘点后的拒绝异常。
        "A2lEditor.Core.Serialization.SaveGuardRefusedException",
        // 2026-09-27 评审 P1-1：可寻址对象块 kind 注册表（关键词/集合选择器/编辑入口）。
        "A2lEditor.Core.Model.BlockTypes",
        "A2lEditor.Core.Model.BlockKind",
        "A2lEditor.Core.Model.BlockKind`1",
        // 2026-09-27 评审 P1-3：反向索引入口（按地址/单位/换算反查）。
        "A2lEditor.Core.Services.A2lReverseIndex",
        "A2lEditor.Core.Services.A2lReverseIndex+ObjectHit",
    };

    [Fact]
    public void ExportedTypes_MatchAllowedList_Exactly()
    {
        var actual = typeof(A2lDocument).Assembly.GetExportedTypes()
            .Select(t => t.FullName!)
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        var expected = Allowed.OrderBy(x => x, StringComparer.Ordinal).ToList();

        actual.Except(expected).Should().BeEmpty("新增公开类型必须同时进名单并过评审");
        expected.Except(actual).Should().BeEmpty("名单里的类型消失了——包在缩水，也要显式确认");
    }

    [Fact]
    public void ExportedTypeCount_LocksMeasuredN()
    {
        // N = 53 → 71（S1-T13）：IfData 18 个公开类型（XcpIfData/XcpSchema/占位 record）。
        // 任何增减都必须同步改名单 + 本常量 + spec §3，缺一即红。
        // 51 → 53（S1-T12）：SaveGuard + IA2lEmitter（brief Step 4 点名的公开类型）。
        // 71 → 75（S1-T14）：XcpByteOrder/XcpAddressGranularity（PROTOCOL_LAYER 字段值）+ CrossCheckKind/ValidationNote（§4.7 跨块检查）。
        // S1-T15：XcpEvent → XcpEventChannel（brief 定名；N 不变，仍是 75）。
        // 75 → 76（S1-T18）：XcpAddressMap（地址翻译入口，S2/S5 的唯一查询面）。
        // 76 → 87（S1-T20）：CompuConversion 家族 9 个（多态换算代数 + CompuFormula）
        // + Layout 2 个（FormExpression/FormNotSupportedException，受限 FORM 文法）。
        // 87 → 100（S1-T21）：Layout 解码链 13 个（ValueContract/ContractSet/ValueFragment/
        // ValueSegment/AxisInfo/AcquisitionSuitability/ByteLayout/ValueNote/MissingCause/
        // AccessSource/A2lObjectCategory/DecodeException/ValueContractFactory——spec §5.2/§5.3）。
        // 100 → 102（S1-T22）：AcquisitionPlan（反查索引）+ AcquisitionRoute（路由位）；
        // AcquisitionSuitability 续形（Routes/Reasons）不新增类型。
        typeof(A2lDocument).Assembly.GetExportedTypes().Length.Should().Be(115);
        // 110 → 115（2026-09-27 评审 P1-1 + P1-3）：BlockTypes/BlockKind/BlockKind<T>
        //（可寻址对象块 kind 注册表）+ A2lReverseIndex/ObjectHit（反向索引入口）。
        // 109 → 110（2026-09-27 评审 P0-4）：SaveGuardRefusedException（守卫移到落盘点）。
        // 107 → 109（S1-T25-fix3）：MapTextPatcher/MapAddressUpdate（MAP 应用外科手术补丁）。
        // 102 → 107（S1-T23）：契约快照 5 个（ContractSnapshot/A2lFingerprint/
        // SnapshottedContract/SnapshottedConversion/ContractSnapshotCodec，spec §5.3-5/§5.3-6）。
    }
}
