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
    {
        Document = doc;
        var all = new List<ValueContract>();
        var byName = new Dictionary<string, ValueContract>(StringComparer.Ordinal);
        foreach (var module in doc.Modules)
        {
            foreach (var m in module.Measurements)
                Add(all, byName, ValueContractFactory.For(doc, m));
            foreach (var c in module.Characteristics)
                Add(all, byName, ValueContractFactory.For(doc, c));
            foreach (var a in module.AxisPts)
                Add(all, byName, ValueContractFactory.For(doc, a));
        }
        _all = all;
        _byName = byName;
    }

    private static void Add(List<ValueContract> all, Dictionary<string, ValueContract> byName, ValueContract contract)
    {
        all.Add(contract);
        // 重名保留第一个（A2L 对象名理论上唯一；真机样本实测无重名）。
        if (!byName.ContainsKey(contract.ObjectName))
            byName.Add(contract.ObjectName, contract);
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
