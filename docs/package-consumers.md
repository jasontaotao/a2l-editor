# package-consumers.md — CI 结构对齐与本地按序验证（S1-T24, spec §11.9）

本仓库当前**没有远端**，`ci.yml` 装上不会跑。spec §11.9 已删除"首跑绿"验收，
改为两步可满足判据：① workflow 与 host 那份逐步骤对齐（下表）；② 本地按
workflow 同一顺序跑一遍（下方输出，全部 exit 0）。真正的执行守卫是
pre-commit hook（§11.8）与 `scripts/verify.ps1`。

## ① 步骤清单核对：peakcan-host ci.yml vs a2l-editor ci.yml

| # | peakcan-host | a2l-editor（本仓库） | 一致性说明 |
|---|---|---|---|
| 触发 | push/PR → main；concurrency 取消在途 | 相同（push/PR → main；concurrency 同构） | 一致 |
| Runner | windows-latest | windows-latest | 一致 |
| Checkout | actions/checkout@v4 | actions/checkout@v4 | 一致（host 多两步：私有 hil-core PAT 校验+子仓 checkout——本仓库无私有依赖，无此二步，属合理裁剪） |
| Setup SDK | setup-dotnet@v4, 10.0.x | setup-dotnet@v4, 10.0.x | 一致（本仓库 target net8.0，SDK 10 可编；与开发机工具链一致，同 host 先例） |
| Restore | `dotnet restore PeakCan.Host.slnx` | `dotnet restore a2l-editor.sln` | 一致 |
| Build | `-c Release --no-restore` | `-c Release --no-restore` | 一致 |
| Test + Coverage | 全套件 `--collect:"XPlat Code Coverage"` + trx logger（--filter 排除 Performance/Manual trait——本仓库无此 trait，不排除） | 全套件 `--collect:"XPlat Code Coverage"` + trx logger（含 Cli.Tests） | 一致（T24 修复轮补齐 trx logger，保证 artifact 非 null） |
| 覆盖率闸门 | host 自写聚合脚本（union 各报告，对 host 产品件 ≥70%） | `scripts/verify-coverage.ps1`，主体 = **A2lEditor.Core.Tests 独立报告**，卡 80% line / 70% branch（docs/superpowers/coverage-config.json，spec §11.8） | 结构一致（pwsh 门禁步）；闸门主体不同——本仓库 gate 主体经 T24 实测裁决为 Core.Tests 独立目录（whole-solution XML 按完成序取"最新一份"会随机命中 IntegrationTests 的近 0% 报告误挡，见 scripts/pre-commit 注释与 task-24-report.md） |
| Pack | host 不打包 nupkg（本仓库 spec §12-6 要求 `dotnet pack`） | `dotnet pack src/A2lEditor.Excel/A2lEditor.Excel.csproj` → `publish/packages` | 本仓库新增（spec §11.9 步骤清单要求 pack 步）；pack 主体 = 唯一有 PackageId 的 PeakCan.ASAP2.Excel（T7 拆出） |
| Artifacts | upload-artifact@v4：trx + coverage | 相同两份 | 一致 |

## ② 本地按 workflow 同序运行（2026-09-22，SDK 同开发机）

```
=== Step: Restore ===           → exit 0（所有项目均最新）
=== Step: Build (Release) ===   → 0 个错误, exit 0
=== Step: Test + Coverage ===   → exit 0
  Core.Tests         383/383 通过 (29 s)
  Cli.Tests           20/20  通过 ( 2 s)
  App.Tests           76/76  通过 ( 6 s)
  Excel.Tests         14/14  通过 ( 2 s)
  IntegrationTests     6/6   通过 (12 s)
=== Step: Enforce coverage floor (Core) ===
  [coverage-gate] Coverage: Line 85.07% (4513/5305) / Branch 72.24% (2993/4143)
                    (thresholds: Line 80% / Branch 70%)
  [coverage-gate] Coverage gate passed    → exit 0
=== Step: Pack (NuGet) ===
  已成功创建包 publish/packages/PeakCan.ASAP2.Excel.0.1.0.nupkg → exit 0
```

## Host 侧接入

host 引用 `PeakCan.ASAP2.Excel`（NuGet 包，随 T25 发版），间接闭包 =
`A2lEditor.Core` + `A2lEditor.Excel`。CLI 独立发布件仍走 `scripts/package.ps1`
（self-contained exe，不入 nupkg）。

## PeakCan.ASAP2 / PeakCan.ASAP2.Excel 消费接入（S1-T25，2026-09-23 实测）

两个包已发到本地源 `D:\nuget-local`（存在性已核对）：

- `PeakCan.ASAP2.0.1.0.nupkg`（+ `.symbols.nupkg`）— 解析/校验/写回/合并/MAP-ELF 对齐/XCP IF_DATA/ValueContract
- `PeakCan.ASAP2.Excel.0.1.0.nupkg`（+ `.symbols.nupkg`）— Excel ↔ A2L 骨架互导（依赖 ClosedXML，间接闭包含主件）

### 1. 本地源

host 仓库 `nuget.config` 已含 `D:\nuget-local`（见 `peakcan-host/nuget.config`）；独立消费工程最简配置：

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="D:\nuget-local" />
  </packageSources>
</configuration>
```

### 2. 条件 ProjectReference + 版本回退（照抄 host 已验证写法）

sibling 仓库在盘上时用源码（开发机改一行两边立即生效），不在时回退 pin 版本的包（CI 用）：

```xml
<!-- peakcan-host / PeakCan.Host.Core.csproj:20-25 同构；sibling 路径按实际仓库布局调整 -->
<ItemGroup Condition="Exists('..\..\..\a2l-editor\src\A2lEditor.Core\A2lEditor.Core.csproj')">
  <ProjectReference Include="..\..\..\a2l-editor\src\A2lEditor.Core\A2lEditor.Core.csproj" />
</ItemGroup>
<ItemGroup Condition="!Exists('..\..\..\a2l-editor\src\A2lEditor.Core\A2lEditor.Core.csproj')">
  <PackageReference Include="PeakCan.ASAP2" Version="0.1.0" />
</ItemGroup>
```

注意：sibling 源码引用走的是**未打包**的工程；包版本 pin（0.1.0）必须与本地源里的实际包一致，CI 上若 pack 的是 a2l-editor 默认分支，pin 版本须同步，否则 restore 失败（host 对 hil-core 的 lockstep 守卫同因）。S1 不改 host 仓库——以上是 S2 接线时的既定处方。

### 3. 空工程消费验证（2026-09-23，SDK 10.0.401）

`%TEMP%\asap2-consumer-t25`：net10.0 classlib + 上述 nuget.config + `dotnet add package PeakCan.ASAP2 --version 0.1.0 --source D:/nuget-local` → restore 成功、`dotnet build -c Release` 0 警告；真实代码（`Asap2PackageApi.ParseFile` + `CollectCrossChecks`）对真机样本 `App_merge_INCA.a2l` 跑通：`modules=1, crossChecks=9`，前 5 条 note（ByteOrderConflict / MaxCtoPgmZero / CanIdBeyond29Bits / SegmentPageMismatch / MissingAddress）输出正确。

## 实测基线（S1-T25 代理指标，2026-09-23）

机器：开发机（Windows，SDK 10.0.401，Release）。被测物：**从本地源安装的 PeakCan.ASAP2 0.1.0 包**，在 net10.0 控制台消费工程内对真机样本 `samples/App_merge_INCA.a2l`（1.5 MB，8114 块 / 2391 个测量与标定对象）跑完整管线，预热 1 轮后取 5 轮中位数：

| 阶段 | 中位耗时 | 说明 |
|---|---|---|
| `Asap2PackageApi.ParseFile` | ~59 ms | 文本→模型全量解析 |
| `Asap2PackageApi.Contracts` | ~39 ms | 2391 条 ValueContract 全建 |
| `AcquisitionPlan.Build` | ~14 ms | 三元组索引 + 地址索引 + 适配性判定 |
| 进程峰值工作集 | ~131 MB | `Process.PeakWorkingSet64`，含消费工程自身 |

这组是**包侧代理指标**，与 spec §11.7 的原意（CLI 解析实测 0.328 s）口径一致且更优——差异来自 5 轮取中位 + 磁盘已热。

**待人工验证（不许由本节替代）**：§11.7 的 App 端交互项——首次渲染可交互耗时、左树展开耗时、UI 不冻结；§11.8 的编辑器手过五样（打开真机大文件 / 左树 / 语法上色 / 存盘零差异 / 应用 MAP）。这些只能由用户人工打开 `src/A2lEditor.App` 跑真机样本验证，与 Phase A 起挂起的"用户人工打开编辑器跑一次真机样本"是同一笔账。
