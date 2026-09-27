using System;
using System.Collections.Generic;
using A2lEditor.Core.Layout;
using A2lEditor.Core.Parsing;

namespace A2lEditor.Core.Model;

/// <summary>
/// "可寻址对象块"（MEASUREMENT/CHARACTERISTIC/AXIS_PTS）的 kind 注册表——
/// 2026-09-27 评审 P1-1（§3.2-1）：块类型知识收口。
///
/// 这三类是"加一类对象必须处处跟上"的事故面：历史上 AXIS_PTS 不在 SaveGuard
/// 指纹、CHARACTERISTIC/AXIS_PTS 不进 MAP 回填、Excel 不认导出自己写的类型名，
/// 全是"散布点漏一处"的形状。关键词、集合选择器、名称/地址/行号取数器、地址
/// 编辑入口、对象类别收在这里，消费点（MAP 回填、合同构建、DAQ 反查索引、
/// SaveGuard 参与、diff/merge/CLI/Excel 的 kind 标签）从表取；加一类对象 =
/// 这里加一个条目 + 各消费点多一行注册（编译器经泛型逼着你接对集合类型）。
///
/// 刻意不收口的两个点：
/// - Lexer 的关键词表是语言级关键字全集（FNC_VALUES/RAT_FUNC 等 40+ 项），
///   三个块关键字混在其中按字面量维护；
/// - Parser 的 <c>case "MEASUREMENT":</c> 分派需要 const 字符串，注册表是
///   static readonly 进不了 case 标签——分派名与注册表 Keyword 的同步由
///   解析往返测试守住。
/// </summary>
public static class BlockTypes
{
    public static readonly BlockKind<A2lMeasurement> Measurement = new(
        "MEASUREMENT", A2lObjectCategory.Measurement,
        m => m.Measurements, m => m.Name, m => m.EcuAddress, m => m.SourceLines,
        m => m.CompuMethod, (m, addr) => m.WithEditedAddress(addr));

    public static readonly BlockKind<A2lCharacteristic> Characteristic = new(
        "CHARACTERISTIC", A2lObjectCategory.Characteristic,
        m => m.Characteristics, c => c.Name, c => c.EcuAddress, c => c.SourceLines,
        c => c.Conversion, (c, addr) => c.WithEditedAddress(addr));

    public static readonly BlockKind<A2lAxisPts> AxisPts = new(
        "AXIS_PTS", A2lObjectCategory.AxisPts,
        m => m.AxisPts, a => a.Name, a => a.EcuAddress, a => a.SourceLines,
        a => a.CompuMethod, (a, addr) => a.WithEditedAddress(addr));

    /// <summary>全部可寻址对象块（文档顺序口径 = MEASUREMENT → CHARACTERISTIC → AXIS_PTS，
    /// 与 Writer emit 顺序、ContractSet/AcquisitionPlan 的遍历顺序一致，不得乱动）。</summary>
    public static readonly IReadOnlyList<BlockKind> All =
        new BlockKind[] { Measurement, Characteristic, AxisPts };
}

/// <summary>非泛型投影（kind 名称/类别与对象名枚举），供跨三类统一遍历的消费点。</summary>
public abstract record BlockKind
{
    protected BlockKind(string keyword, A2lObjectCategory category)
    {
        Keyword = keyword;
        Category = category;
    }

    /// <summary>ASAP2 块关键字（/begin 后的第一个 token），全仓唯一事实源。</summary>
    public string Keyword { get; }

    /// <summary>合同/访问权推断用的对象类别（与 ValueContract.Category 同一口径）。</summary>
    public A2lObjectCategory Category { get; }

    /// <summary>该类对象在模块内的名称枚举（文档顺序）。</summary>
    public abstract IEnumerable<string> NamesIn(A2lModule module);

    /// <summary>该类对象在模块内的数量。</summary>
    public abstract int CountIn(A2lModule module);
}

/// <summary>单个可寻址对象块的类型化 kind 条目。</summary>
/// <typeparam name="T">模型记录类型（A2lMeasurement/A2lCharacteristic/A2lAxisPts）。</typeparam>
public sealed record BlockKind<T> : BlockKind
{
    private readonly Func<A2lModule, IReadOnlyList<T>> _itemsOf;
    private readonly Func<T, ulong, T> _withAddress;

    public BlockKind(
        string keyword,
        A2lObjectCategory category,
        Func<A2lModule, IReadOnlyList<T>> itemsOf,
        Func<T, string> nameOf,
        Func<T, ulong?> addressOf,
        Func<T, LineRange> sourceLinesOf,
        Func<T, string?> conversionNameOf,
        Func<T, ulong, T> withAddress)
        : base(keyword, category)
    {
        _itemsOf = itemsOf;
        NameOf = nameOf;
        AddressOf = addressOf;
        SourceLinesOf = sourceLinesOf;
        ConversionNameOf = conversionNameOf;
        _withAddress = withAddress;
    }

    /// <summary>从模块取该类对象集合（文档顺序）。</summary>
    public IReadOnlyList<T> ItemsOf(A2lModule module) => _itemsOf(module);

    public Func<T, string> NameOf { get; }

    /// <summary>ECU 地址（可为 null——地址缺失是合法状态，由段构建报 note）。</summary>
    public Func<T, ulong?> AddressOf { get; }

    /// <summary>块首行（1-based），跳转/逐条清单用。</summary>
    public Func<T, LineRange> SourceLinesOf { get; }

    /// <summary>
    /// 引用的 COMPU_METHOD 名（MEASUREMENT/AXIS_PTS 的 CompuMethod、CHARACTERISTIC
    /// 的 Conversion 槽——三个模型的属性名各不相同，这里归一）。
    /// 反向索引按单位/按换算反查走它。
    /// </summary>
    public Func<T, string?> ConversionNameOf { get; }

    /// <summary>显式地址编辑入口（清 SourceText，MapAlignmentService P1-5 口径）。</summary>
    public T WithAddress(T item, ulong address) => _withAddress(item, address);

    public override IEnumerable<string> NamesIn(A2lModule module)
    {
        foreach (var item in _itemsOf(module))
            yield return NameOf(item);
    }

    public override int CountIn(A2lModule module) => _itemsOf(module).Count;
}
