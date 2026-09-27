using System;
using System.Collections.Generic;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Layout;

/// <summary>
/// S1-T21 收口物（spec §5.3-1/§5.3-2）：解析期一次把全文档对象建好并持有，
/// S2 收包线程只查它，不现建。只读、可并发读。
/// Task 22 的两张索引（DAQ 打包反查、Trace 地址归属细化）落在这上面。
/// </summary>
public sealed class ContractSet
{
    private readonly Dictionary<string, ValueContract> _byName;
    private readonly IReadOnlyList<ValueContract> _all;

    public ContractSet(A2lDocument doc)
        // 快照解码（T23）没有 A2L 可挂——内部 ctor 先挂一个空壳，这里覆盖回真文档。
        : this(BuildAll(doc))
    {
        Document = doc;
    }

    /// <summary>
    /// S1-T23：快照解码入口（ContractSnapshotCodec.DecodeContracts）——
    /// 合同已脱离 A2L（spec §5.3-5），Document 是空壳占位，只读集合语义不变。
    /// </summary>
    internal ContractSet(IReadOnlyList<ValueContract> contracts)
    {
        Document = new A2lDocument(A2lVersion.V1_6x, string.Empty, string.Empty, string.Empty,
            null, Array.Empty<A2lModule>(), string.Empty, 0);
        var all = new List<ValueContract>(contracts);
        var byName = new Dictionary<string, ValueContract>(StringComparer.Ordinal);
        // 重名保留第一个（与 A2L 路径同一口径；快照名字来自解析结果，理论无重名）。
        foreach (var c in all)
            if (!byName.ContainsKey(c.ObjectName))
                byName.Add(c.ObjectName, c);
        _all = all;
        _byName = byName;
    }

    // P1-1：可寻址对象块从 BlockTypes 注册表枚举——加一类对象在这里只多一行。
    private static IReadOnlyList<ValueContract> BuildAll(A2lDocument doc)
    {
        var all = new List<ValueContract>();
        foreach (var module in doc.Modules)
        {
            AddKind(all, doc, module, BlockTypes.Measurement, ValueContractFactory.For);
            AddKind(all, doc, module, BlockTypes.Characteristic, ValueContractFactory.For);
            AddKind(all, doc, module, BlockTypes.AxisPts, ValueContractFactory.For);
        }
        return all;
    }

    private static void AddKind<T>(
        List<ValueContract> all, A2lDocument doc, A2lModule module,
        BlockKind<T> kind, Func<A2lDocument, T, ValueContract> build)
    {
        foreach (var item in kind.ItemsOf(module))
            all.Add(build(doc, item));
    }


    /// <summary>原文档引用（S1-T22 反查索引按模块遍历对象时复用，不复制第二份模型）。</summary>
    public A2lDocument Document { get; }

    /// <summary>按对象名取合同；找不到抛 KeyNotFoundException（编程错误口）。</summary>
    public ValueContract this[string objectName] =>
        TryGet(objectName, out var contract)
            ? contract
            : throw new KeyNotFoundException($"no contract for object '{objectName}'");

    /// <summary>
    /// 查不到返回 false 且 contract 为 null；原因用 <see cref="MissingCauseOf"/> 取
    /// （brief 签名只有一个 out 参数，故补一个只读的归因查询口——报告已记录该偏离）。
    /// </summary>
    public bool TryGet(string objectName, out ValueContract contract)
    {
        var found = _byName.TryGetValue(objectName, out var value);
        contract = value!;
        return found;
    }

    /// <summary>TryGet 为 false 时的归因（§5.3-6：归因枚举由包定义）。目前唯一形态：NotAcquired。</summary>
    public MissingCause? MissingCauseOf(string objectName) =>
        _byName.ContainsKey(objectName) ? null : MissingCause.NotAcquired;

    /// <summary>
    /// §5.3-2 反查索引之 PID + ODT 序号 + 条目序号 → 段。索引实现归 Task 22
    /// （DAQ 打包知识在那边）；本任务先立接口，返回空集不抛。
    /// </summary>
    public IReadOnlyList<ValueFragment> FragmentsAt(int pid, int odtIndex, int entryIndex) =>
        Array.Empty<ValueFragment>();

    /// <summary>
    /// §5.3-2 反查索引之地址 → 归属对象段（Trace 叠加显示）。基础实现：线性扫描
    /// 全部合同的段列表；Task 22 建字典索引后替换。
    /// </summary>
    public IReadOnlyList<ValueFragment> FragmentsAtAddress(ulong ecuAddress)
    {
        List<ValueFragment>? hits = null;
        foreach (var contract in _all)
        {
            for (int i = 0; i < contract.Segments.Count; i++)
            {
                var s = contract.Segments[i];
                if (ecuAddress < s.Address || ecuAddress >= s.Address + (ulong)s.ByteLength)
                    continue;
                hits ??= new List<ValueFragment>();
                hits.Add(new ValueFragment(contract.ObjectName, i, s.Address, s.ByteLength, s.SourceOffset));
            }
        }
        return hits ?? (IReadOnlyList<ValueFragment>)Array.Empty<ValueFragment>();
    }

    public IReadOnlyList<ValueContract> All => _all;
}

/// <summary>反查命中的一个段归属（§5.3-2 索引的返回形状；Task 22 可能按需扩展）。</summary>
public sealed record ValueFragment(string ObjectName, int SegmentIndex, ulong Address, int ByteLength, int SourceOffset);
