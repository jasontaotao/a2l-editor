using System;
using System.Collections.Generic;
using A2lEditor.Core.IfData;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Layout;

/// <summary>
/// S1-T22: 反查索引（spec §5.3-2）——解析期一次建好、之后只读、可并发读（§5.3-1）。
/// 合同层复用 <see cref="ContractSet"/>（T21 已建 2391 条，本类只建索引不二次建模）；
/// ContractSet.FragmentsAt/FragmentsAtAddress 的线性扫描兜底实现保持不动，
/// 索引查询走本类。
///
/// PID/ODT/条目占位口径：真机 DAQ 表是 STATIC 且未预定义对象映射（Xcp_Daq_Cfg.h
/// DYNAMIC=STD_OFF），A2L 里没有"哪个对象进哪个 DAQ"的信息 ⇒ 本轮从
/// DAQ_LIST.FIRST_PID 起、按文档对象顺序逐条目编号（ODT 固定 0、每对象一个条目、
/// 多段对象的段共享同一三元组）。这是占位编号，不是从机真实 DAQ 配置——S2 拿到
/// 真实映射（FREE_DAQ/SET_DAQ_PTR 或预定义表）后必须整体替换本索引。
/// 地址索引按字节粒度建：TryResolveByAddress 命中多个时全部返回不猜（地址重叠
/// 是文件自相矛盾，歧义在此统一暴露，不给 XcpAddressMap.TryTranslate 加新出口）。
/// </summary>
public sealed class AcquisitionPlan
{
    private readonly Dictionary<(uint Pid, ushort Odt, ushort Entry), IReadOnlyList<ValueFragment>> _byTriple;
    private readonly Dictionary<ulong, IReadOnlyList<ValueFragment>> _byAddress;
    private readonly IReadOnlyList<ValueFragment> _all;

    private AcquisitionPlan(ContractSet contracts,
        Dictionary<(uint Pid, ushort Odt, ushort Entry), IReadOnlyList<ValueFragment>> byTriple,
        Dictionary<ulong, IReadOnlyList<ValueFragment>> byAddress,
        IReadOnlyList<ValueFragment> all)
    {
        Contracts = contracts;
        _byTriple = byTriple;
        _byAddress = byAddress;
        _all = all;
    }

    /// <summary>合同层归属（按对象名取合同、全量遍历都走它，不重复持有第二份）。</summary>
    public ContractSet Contracts { get; }

    public static AcquisitionPlan Build(A2lDocument doc) => Build(new ContractSet(doc));

    public static AcquisitionPlan Build(ContractSet contracts)
    {
        var doc = contracts.Document;
        var all = new List<ValueFragment>();
        var byTriple = new Dictionary<(uint, ushort, ushort), IReadOnlyList<ValueFragment>>();
        var byAddress = new Dictionary<ulong, List<ValueFragment>>();

        foreach (var module in doc.Modules)
        {
            // 占位 PID 基址：本模块第一个 DAQ_LIST 的 FIRST_PID（真机 0x00，a2l 794）。
            var lists = module.IfDataXcp?.Daq?.Lists;
            uint firstPid = lists is { Count: > 0 } ? lists[0].FirstPid ?? 0 : 0;

            ushort entry = 0;
            foreach (var contract in ContractsOf(module, contracts))
            {
                if (contract.Segments.Count == 0)
                    continue; // ECU_ADDRESS 缺失：无段可索引，原因已在 ValueNote 里说出口

                var key = (Pid: firstPid + entry, Odt: (ushort)0, Entry: entry);
                if (byTriple.ContainsKey(key))
                    throw new InvalidOperationException(
                        $"DAQ entry numbering collision at PID={key.Pid}, ODT=0, entry={key.Entry} " +
                        $"(module '{module.Name}'): placeholder numbering is per-module FIRST_PID based; " +
                        "multi-module documents must be replaced by the real DAQ mapping (S2).");

                var fragments = new List<ValueFragment>(contract.Segments.Count);
                for (int i = 0; i < contract.Segments.Count; i++)
                {
                    var s = contract.Segments[i];
                    var fragment = new ValueFragment(contract.ObjectName, i, s.Address, s.ByteLength, s.SourceOffset);
                    fragments.Add(fragment);
                    all.Add(fragment);

                    // 字节粒度归属；病态地址（base+len 溢出 64 位）只索引不溢出的部分，
                    // 不让一个坏对象炸掉解析期建索引（§4.8：不崩、不说谎，映射溢出另有报警）。
                    ulong maxOffset = (ulong)(s.ByteLength - 1);
                    if (s.Address > ulong.MaxValue - maxOffset)
                        maxOffset = ulong.MaxValue - s.Address;
                    for (ulong offset = 0; offset <= maxOffset; offset++)
                    {
                        if (!byAddress.TryGetValue(s.Address + offset, out var hits))
                            byAddress[s.Address + offset] = hits = new List<ValueFragment>();
                        hits.Add(fragment);
                    }
                }

                byTriple[key] = fragments;
                entry++;
            }
        }

        var frozenAddress = new Dictionary<ulong, IReadOnlyList<ValueFragment>>(byAddress.Count);
        foreach (var (address, hits) in byAddress)
            frozenAddress[address] = hits;

        return new AcquisitionPlan(contracts, byTriple, frozenAddress, all);
    }

    private static IEnumerable<ValueContract> ContractsOf(A2lModule module, ContractSet contracts)
    {
        // 与 ContractSet 相同的文档顺序（测量 → 标定 → 轴），保证条目编号可复现。
        foreach (var m in module.Measurements)
            if (contracts.TryGet(m.Name, out var c) && c.Category == A2lObjectCategory.Measurement)
                yield return c;
        foreach (var ch in module.Characteristics)
            if (contracts.TryGet(ch.Name, out var c) && c.Category == A2lObjectCategory.Characteristic)
                yield return c;
        foreach (var a in module.AxisPts)
            if (contracts.TryGet(a.Name, out var c) && c.Category == A2lObjectCategory.AxisPts)
                yield return c;
    }

    /// <summary>
    /// DAQ 打包反查：PID + ODT 内序号 + 条目序号 → 段。查不到返回 false + 空集。
    /// PID/ODT 是占位编号（见类型注释），S2 接真实映射后语义不变、来源换表。
    /// </summary>
    public bool TryResolve(uint pid, ushort odtIndex, ushort entryIndex,
        out IReadOnlyList<ValueFragment> fragments)
    {
        var found = _byTriple.TryGetValue((pid, odtIndex, entryIndex), out var value);
        fragments = value ?? Array.Empty<ValueFragment>();
        return found;
    }

    /// <summary>
    /// 地址 → 归属段（Trace 叠加显示用）。地址重叠时全部返回不猜——调用方据此
    /// 判定文件自相矛盾，索引层绝不替人挑一个。
    /// </summary>
    public bool TryResolveByAddress(ulong physicalAddress, out IReadOnlyList<ValueFragment> fragments)
    {
        var found = _byAddress.TryGetValue(physicalAddress, out var value);
        fragments = value ?? Array.Empty<ValueFragment>();
        return found;
    }

    /// <summary>全部可定位段（打包规划遍历用）。</summary>
    public IReadOnlyList<ValueFragment> All => _all;
}
