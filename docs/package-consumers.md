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
