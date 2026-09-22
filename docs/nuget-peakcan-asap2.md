# PeakCan.ASAP2

ASAP2（A2L）1.31 子集的解析 / 校验 / 写回 / 差异比对 / 合并 / MAP-ELF 地址对齐 / XCP IF_DATA 建模 / ValueContract 解码链的 .NET 库（`netstandard2.1`）。

## 主要入口

- `Asap2PackageApi.ParseFile(path)` / `Parse(text)` — 解析入口，返回 `ParseResult<A2lDocument>`。
- `Asap2PackageApi.CollectCrossChecks(doc)` — 一致性检查（字节序冲突、MAX_CTO_PGM=0、页数矛盾、CAN 号超 29 位、地址映射溢出等），输出 `ValidationNote` 列表。
- `Asap2PackageApi.Contracts(doc)` — 构建只读 `ContractSet`（换算/解码合同、地址索引、采集适配性判定）。
- `Asap2PackageApi.ExportSnapshot / ImportSnapshot` — 无 A2L 独立解码的合同快照（schema v1，枚举按名字符串编码）。
- `SaveGuard.Verify(...)` — emit→重解析等价校验，App/宿主存盘前拦截用。
- `Asap131Parser` / `A2lDocumentWriter` — 底层解析与逐字保真写回。

## 依赖闭包

`System.Text.Encoding.CodePages`、`System.Text.Json`（含 Bcl 系传递包）、`UTF.Unknown`、`ELFSharp`（无条件传递依赖，MAP/ELF 对齐使用）。完整清单见仓库 `docs/superpowers/notes/s1-dep-closure.txt`。

## 消费方式

本地源 + 条件 ProjectReference 模式（sibling 存在用源码、不存在回退 pin 版本），见仓库 `docs/package-consumers.md`。

内部使用，License: Internal use only.
