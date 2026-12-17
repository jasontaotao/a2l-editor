# a2l-editor v0.22

用于处理 ASAP2（`.a2l`）文件的桌面 GUI + 命令行工具。

## 已验证功能

以下功能均已实现，并由当前测试套件覆盖：

- 打开 / 保存 `.a2l` 文件。
- 解析已实现的 ASAP2 1.31 子集。
- 通过命令行 `a2l-editor validate <文件>` 校验文件。
- 启动 WPF GUI 主窗口。
- **A2L 语法高亮** —— 关键字（块 / 结构 / 数据类型）、标识符、字符串、数字、注释按 ASAP2 1.31 语法着色，复用 `Asap131Lexer`。
- **错误窗口 + 双击跳转** —— 底部面板 Expander；首次出现错误批次时自动展开；双击错误行跳到编辑器对应行。（v0.21 注：该功能在 v0.20 中曾静默失效——面板列表绑定错误、跳转事件无订阅者；v0.21 起真正可用，由 13 个 UI 接线回归测试锁定。）
- **最近文件菜单** —— 最近打开的 8 个 `.a2l` 文件，持久化到 `%APPDATA%\a2l-editor\recent.json`；点击已不存在的文件会报错并自动从列表移除。
- **树节点点击跳转** —— 点击左侧树中的任意 `MEASUREMENT` / `CHARACTERISTIC` 行，跳到对应源码行并高亮 0.5 秒。
- **`MOD_PAR` / `MOD_COMMON` / `BYTE_ORDER` 解析** —— 解析进模型（`A2lModule.ModPar`、`A2lDocument.ModCommon`）；Writer 对两者往返写出；`BmsModel.a2l` 解析结果 **0 error、0 warning**。
- **全块类型完整往返保真** —— `A2lDocumentWriter` 写出 MEASUREMENT、CHARACTERISTIC、AXIS_PTS、COMPU_METHOD、RECORD_LAYOUT、GROUP、MOD_PAR、MOD_COMMON 的全部字段。`BmsModel.a2l` 写出再解析后语义相等（45 个 RECORD_LAYOUT 全部保留，示例条目字段精确一致）。
- **字符串字面量引号转义** —— `StringLiteralEscaper` 与 `Asap131Lexer.ReadString` 互为反向实现。
- **`AXIS_DESCR` / `USER_RIGHTS` / `VERSION` 解析** —— 解析进 `A2lModule` 的 3 个新列表字段，Writer 全量写出。
- **`MOD_COMMON` 的 `DATA_SIZE` / `ALIGNMENT_BYTE_ORDER` 子字段** —— 解析进 `A2lModCommon` 的 2 个可空字段，非空时写出。
- **多行字符串字面量支持** —— 1 个回归测试锁定该不变量。
- **`BYTE_ORDER` 校验告警** —— `ModCommon.ByteOrder == MSB_FIRST` 时 `A2lValidator` 发出 Warning。
- **`AXIS_PTS_X` / `INDEX_INCR` / `INDEX_DECR` 解析** —— 解析进 `A2lModule.AxisPts` 与 `A2lModule.RecordLayouts[*].Entries`，Writer 全量写出。
- **`MOD_COMMON` 的 `ALIGNMENT_OFFSET` 子字段** —— 解析进可空字段，非空时写出。
- **`VERSION` 重复块检测** —— 一个 module 中出现重复 `VERSION` 块时 `A2lValidator` 报 error。
- **`MOD_PAR` / `MOD_COMMON` 真正的多行输出** —— Writer 对含换行的字符串按原样输出（单行时走转义风格）；`BmsModel_RoundTrip_PreservesCommentsAndNoNewlines` 锁定 `BmsModel` 的 `\n` 零漂移。
- **拖放打开文件** —— 从资源管理器拖 `.a2l` 文件到主窗口即可打开；拖拽悬停时显示 DodgerBlue 边框反馈。
- **完整菜单（编辑 / 视图 / 工具 / 帮助）** —— 文件 / 编辑 / 视图 / 工具 / 帮助 5 个顶级菜单，全部菜单项为中文；撤销/重做走 AvalonEdit UndoStack，查找走 AvalonEdit SearchPanel。
- **文本变化时树重建防抖** —— `DispatcherTimer(200ms)`，输入过程中不重建树，停手 200ms 后重建一次。
- **`UtfUnknown` 打开时 BOM 探测** —— `A2lDocument.LoadFromFile` 自动识别 UTF-8 / UTF-16 LE/BE / UTF-32；ASCII 升级为 UTF-8；交给解析器前剥离 BOM，保持 `RawText` 无 BOM。
- **覆盖率门槛** —— `coverlet.collector` 产出 Cobertura XML；`CoberturaReport` 解析 + `verify-coverage.ps1` 执行 80% 行 / 70% 分支门槛。预提交钩子脚本在 `scripts/pre-commit`（每个克隆安装一次，见下文“预提交钩子”）。
- **逐字节往返保真** —— 解析与写出同源文件时 `A2lDocumentWriter` 优先输出 `doc.RawText`，读→存 1:1 保留源码字节（空白 / 注释 / 格式零漂移）。
- **MAP/ELF 地址对齐**（原 `A2lEditor.Reuse`）—— `MapSymbolTable` + `MapFormatDetector` + ELF 读取（ELFSharp 2.17.3），S1-T2 起并入 `A2lEditor.Core` 的 `Addressing/`；`A2lEditor.Reuse` 工程已删除，旧源 vendor 进 `Addressing/Legacy/`。
- **CLI `map <dump-symbols|update|validate>` 命令** —— 用 MAP/ELF 文件批量回填 ECU 地址。默认 dry-run，支持 `--backup`、`--output`；经 legacy `MapFormatDetector` 支持 IAR / HighTech / GCC / ELF32 格式。
- **WPF「工具 › 应用 MAP...」** —— 交互式 MAP 应用，带覆盖率预览对话框（匹配 / 缺失 / 多余计数）和写入前确认。
- **结构化 A2L diff** —— CLI 命令 `a2l-editor diff compare <文件1> <文件2>`；基于 C# record 相等做块级、按名字匹配的比较，`A2lDiffService` 检测 Added/Removed/Modified/Unchanged 并给出字段级明细；支持 `--brief`、`--unchanged`。
- **解析器修复（v0.11）** —— 修复两个阻塞真实 A2L 文件 diff 的严重缺陷：`ECU_ADDRESS` 十六进制数未被消费（导致后续块整体被跳过），以及负限值（`-40`）未按 `Number` 词法（静默破坏模块解析状态）。
- **WPF diff 查看器** —— 「工具 › 文件比较...」打开模态对话框：选两个文件、结构化比对报告、过滤框（按模块 / 块类型 / 名称 / 变更类型）、双击条目跳转到所在行；提供「复制报告」「保存合并结果...」。
- **双向 A2L 合并** —— CLI 命令 `merge apply <基准> <修改>`，采用 compared-wins 策略（Modified/Added 用修改版，Unchanged/Removed 保留基准版）；支持 `--dry-run`、`--output`。WPF diff 对话框内提供「保存合并结果...」。
- **Excel → A2L 骨架生成** —— CLI 命令 `skeleton generate <excel.xlsx>`：从 Excel（ClosedXML 读取 `.xlsx`）读信号定义，生成完整 `.a2l` 文件，含 MEASUREMENT、CHARACTERISTIC 和自动生成的 COMPU_METHOD 存根；支持 `--sheet`、`--module`、`--comment`、`--output`。
- **WPF 从 Excel 导入对话框** —— 「工具 › 从 Excel 导入...」打开模态对话框：选文件后自动预览 MEASUREMENT / CHARACTERISTIC 计数，可填生成选项，「保存为...」后自动打开保存的 `.a2l`。
- **XML/JSON 序列化** —— `IA2lDocumentSerializer` / `A2lDocumentSerializer`，JSON 走 `System.Text.Json`、XML 走 LINQ `XDocument` 往返序列化；JSON 支持 `JsonStringEnumConverter`，XML 为 14 个模型类型构建/解析层级 `XElement`；8 个往返测试锁定保真。
- **A2L→Excel 导出** —— CLI 命令 `skeleton export <file.a2l>`：把 MEASUREMENT / CHARACTERISTIC 定义写回 `.xlsx`（ClosedXML，列格式与骨架导入规范一致）；支持 `--output`、`--sheet`。
- **`AXIS_DESCR` 属性匹配** —— diff/merge 中的 AXIS_DESCR 由按索引位置匹配改为按 `Attribute` 字段匹配，消除插入/删除条目造成的索引错位。原 `CompareBlockCollectionByIndex` / `MergeBlocksByIndex` 等按索引方法已删除（name-keyed 方法全覆盖，无调用方）。
- **交互式合并冲突解决** —— `IA2lMergeService.Merge()` 新增可选 `acceptedChanges` 参数（`HashSet<string>`，键格式 `"BlockType:Name"`），只应用用户接受的变更。WPF `DiffReportDialog` 的「保存合并结果...」先弹出 `MergeConflictDialog` 审查窗，列出所有 Modified/Added/Removed 变更，逐个勾选跳过后执行合并。
- **从 ELF 生成 A2L** —— CLI 命令 `skeleton generate-elf <elf>` 与 WPF「工具 › 从 ELF 生成...」对话框：从 ELF 的 DWARF / 符号表生成 A2L；无可用 DWARF 时给出中文原因说明并退化为仅符号表模式；预览后「保存为...」并自动打开。
- **对象详情面板** —— 选中树行后显示类型 / 地址 / 换算 / 限值 / 访问权限，支持 RAT_FUNC / COEFFS_LINEAR / IDENTICAL 换算的 raw ↔ 工程值双向换算。
- **v0.22 —— 2026-09-27 全库评审整改（P0/P1/P2 三批）** ——
  写盘安全（temp + `File.Replace` 原子写、GUI 默认 `.bak`、状态栏“源编码→写出编码”、SaveGuard 移到落盘点拦截语义 emit 丢字段）；
  编码保真（GB18030/Big5 等 CodePages 编码原样写回 + 无损往返校验，`map update` 0 更新不写盘退出 1）；
  diff 假阴性清零（MEMORY_SEGMENT / UNKNOWN_BLOCK / IF_DATA 三路 + CURVE 轴换算入 diff，`A2lDiffReport.HasChanges` 修盲区，`diff compare` / `map validate` 补 `--json`）；
  MAP 回填扩三类 + Apply MAP 逐条清单（GUI + 旧地址对照）；
  GUI 详情面板 v1（类型 / 地址 / 换算 / raw↔physical）+ diff 结果过滤 / 双击跳转（`DiffEntryBuilder` 行号反查）；
  块类型注册表 `BlockTypes`（MEASUREMENT / CHARACTERISTIC / AXIS_PTS 的关键词 / 集合 / 编辑入口唯一事实源，消费点：MAP 回填、合同构建、SaveGuard 参与、diff/merge/CLI/Excel 标签）；
  反向索引 `a2l-editor find`（`--address` 段包含口径 / `--unit` / `--conversion`，含内嵌轴换算）；
  **fuzz 抓到并修复解析器 EOF 越界崩溃**（粘滞 EOF + `SkipToMatchingEnd` 自旋点 + `ParseRecordLayout` 尾循环判据）；
  P2 加固（语料参数化回归、确定性 fuzz、计时上界 `[Slow]`、XAML 绑定守卫、测试进程 `%APPDATA%` 隔离 `A2L_EDITOR_RECENT_PATH`）；
  **评审 §10.3 收尾**（`LoadFromPathAsync` / `NewFile` 脏文档闸门覆盖 File>Open / 拖放 / Recent、工具栏 Save 统一走 `ApplicationCommands.Save` 的 IsDirty 门控、Apply MAP / Format 整文替换后光标 / 滚动锚定、global.json 锁 SDK + `CliValidateTests` 配置感知构建 / WaitForExit 超时、测试残留 0 字节 `.tmp` 清零、`*ByIndex` 死方法删除、覆盖率采集 run 排除 `[Slow]` 计时用例——插桩下墙钟失真）。
  108 个新测试锁定。
- **v0.22 二轮 —— 同一份评审的“修一家漏三家”补刀** ——
  重名键贯通 merge：`MergeBlocks` 与三路合并都按（名字，出现序）的 DisplayKey 配对；diff 双击跳转的行号反查同口径拆后缀；
  diff 假阴性从“逐字段补”升级成“结构上不可能”：`CompareBlockCollection` 加反射兜底，并补齐 MEASUREMENT 的 FORMAT / EXTENDED_LIMITS / READONLY / 尾巴、AXIS_PTS 的 MAX_DIFF / FORMAT / EXTENDED_LIMITS / 尾巴、AXIS_DESCR 尾巴，截断只留给显示不再当判据；
  未建模数据类型（真机 `A_UINT` / `BYTE` / `S_LONG`）加 `A2lMeasurement.RawDataType` 原文槽并按原文写回；Excel D 列在 CHARACTERISTIC 行按 RECORD_LAYOUT 后缀原样透传 + 存根布局按真名生成；
  守卫补到“出文本点”：`A2lDocumentWriter.EmitGuarded`，GUI Format 与 Apply MAP 全量回退改走它；
  原子写 temp 名唯一化；GUI 落盘后回写源编码状态。
  23 个新测试锁定。
- **v0.21 —— UI 接线修复** —— ErrorListPanel 数据绑定 + 双击跳转真正接通、View › Toggle Tree 实现列宽切换、File › New 全量重置编辑器状态并清空 undo 栈、移除死属性 `ErrorCount`。13 个新 UI 回归测试锁定。
- **v0.21 Batch B —— 数据正确性修复** —— 未知 ASAP2 块（IF_DATA 等）语义编辑后原样保留、ECU_ADDRESS 按前缀解析（0x→hex / 纯数字→decimal）且写回保真、块注释 / 字符串转义 / 十六进制字面量的行列号漂移修复、Excel 导出→再导入保真 + 非法输入行级报错、统一文件加载入口（UtfUnknown 检测，新增 `System.Text.Encoding.CodePages` 使 GB18030 正确解码，UTF-16/32 源文件按原编码写回）、重名模块 / 块 diff/merge 崩溃防护、合并冲突对话框统计全部块类型 + acceptedChanges 键补 module 命名空间。
- **v0.21 Batch C —— 架构债清理** —— `A2lDocument.HasSemanticEdits` 显式不变量取代散落的 `RawText=""`；CLI 退出码统一为 0 / 1 / 2；Export to Excel 与 Apply MAP 下沉进 `MainWindowViewModel`（对话框走 `IDialogService`，新增 `SaveExcelFile` / `OpenMapFile` / `Confirm`）；Save/SaveAs 的 IO 异常经对话框上报不再崩进程；**Format 菜单实装**（解析后语义重排版，未知块逐字保真）；关闭时未保存提示；`A2lEditor.Reuse` 的仓库外链接源 vendor 进 `Legacy/`。
- **v0.21 Batch C2 —— 异步化 + 三路合并** —— Core 异步加载 / 解析（`A2lTextFileReader.ReadTextAsync` / `Asap131Parser.ParseTextAsync` / `A2lDocument.LoadFromFileAsync`，均带 `CancellationToken`）；GUI Open / OpenRecent 改 `AsyncRelayCommand`；树懒加载 + UI 虚拟化；语法高亮分类移到后台线程（generation 守卫，最新请求胜出）；**三路合并**（`A2lMergeService.MergeThreeWay`，共同祖先 + 块级粒度：单侧改动采纳 / 双侧同改幂等 / 双侧异改冲突并 ours 胜出 / 一删一改冲突按 ours 状态），CLI `merge threeway <ancestor> <ours> <theirs> [--output]`（退出码无冲突 0 / 有冲突 1 / 操作错误 2）；**GUI 三路合并入口留待后续版本**。

## UI 中文化（v0.22 之后滚入的改动）

- 主窗口菜单、工具栏、状态栏、对话框、错误列表、对象详情全部为中文；菜单助记符使用 `文件(_F)` 形式。
- 「从 ELF 生成」「从 Excel 导入」「文件比较」「合并冲突」「MAP 应用报告」对话框的底部按钮条布局修正（DockPanel `LastChildFill` 导致的按钮纵向拉伸问题）。
- 对象详情面板布局收敛为紧凑网格，`raw ↔ 工程值` 换算双向可用；**COEFFS_LINEAR** 换算显示与正反向计算补齐。
- 两个生成对话框支持选文件后自动预览、选项改动 400ms 防抖刷新、过期预览请求作废（`_previewRequestId`）、预览后未保存关闭提醒、保存后自动打开生成文件。

## 测试

5 个测试工程。一次性全量测试约 680+ 通过 + 0 跳过（v0.22 二轮时点；后续 UI 中文化一轮追加了 App 测试，数字会随改动变化，以实际运行结果为准）：

- `A2lEditor.Core.Tests` —— 494（`PublicSurfaceGuardTests` 反射守卫锁定 **N = 115** 公开面、XCP IF_DATA 解析、A2ML 对账、ValueContract/AcquisitionPlan、快照与第二基线）
- `A2lEditor.Cli.Tests` —— 35（退出码统一 0/1/2、`merge threeway`、`find` 反向查找）
- `A2lEditor.App.Tests` —— 132+（v0.22 二轮 +2；v0.22：XAML 绑定守卫 37 例 + `DiffEntryBuilder` 跳转/过滤测试 + 加载入口脏文档闸门 / 编辑器光标锚定测试；v0.21：13 个 UI 接线回归测试 + 合并对话框 / 导出 / 应用 MAP / 格式化 / 关闭提示 + 异步打开 / IO 错误对话框测试；S1-T7 移入 9 个 RecentFiles store 测试；本轮 UI 中文化 + 对话框布局新增若干测试）
- `A2lEditor.Excel.Tests` —— 15
- `A2lEditor.IntegrationTests` —— 6

> 测试总数会随改动变化，以上为 v0.22 二轮时点的基线；本次 UI 中文化一轮追加了约 25 个 App 测试（菜单中文、对话框布局、COEFFS_LINEAR 换算、自动预览等）。

## 技术栈

- .NET 8
- WPF
- AvalonEdit 6.x
- CommunityToolkit.Mvvm
- C# 12
- xUnit + FluentAssertions + Moq

## 快速开始

```powershell
# 构建
dotnet build a2l-editor.sln -c Release

# 运行全部测试
dotnet test a2l-editor.sln --nologo

# 启动 WPF GUI
dotnet run --project src/A2lEditor.App

# CLI 校验
dotnet src/A2lEditor.Cli/bin/Release/net8.0/a2l-editor.dll validate samples/BmsModel.a2l
```

`scripts/package.ps1`（或直接 `dotnet publish`，见脚本正文）会产出面向 Windows x64 的自包含单文件可执行程序 `publish/a2l-editor.exe`（约 79 MB）。该 exe 是 **CLI 版本**（`A2lEditor.Cli` 工程），GUI 需用 `dotnet run --project src/A2lEditor.App` 启动。

## 预提交钩子（覆盖率门槛）

钩子**不会自动安装**——每个克隆执行一次安装命令。安装后每次提交前运行完整测试套件与覆盖率门槛，行覆盖率低于 80% 或分支覆盖率低于 70% 时阻止提交（阈值见 `docs/superpowers/coverage-config.json`，按 `A2lEditor.Core.Tests` 的报告度量）：

```powershell
Copy-Item scripts\pre-commit .git\hooks\pre-commit
```

钩子会运行 `dotnet test a2l-editor.sln`（全部测试工程，含 Cli.Tests），再对 `TestResults/hook-core/*/coverage.cobertura.xml` 执行 `scripts/verify-coverage.ps1`。需要时用 `git commit --no-verify` 跳过。

## CLI

```powershell
# 用 CLI 校验 A2L 文件
dotnet run --project src/A2lEditor.Cli -- validate samples/BmsModel.a2l
```

CLI 退出码（v0.21 C2 统一）：`0` = 成功且无可上报发现；`1` = 操作成功但有待上报发现（diff 有差异、validate 有 Error 级问题、map 覆盖率有缺失符号）；`2` = 操作错误（文件缺失、解析失败、IO 错误、非法输入）。

## 项目结构

高层架构见 [docs/architecture.md](docs/architecture.md)。

- `src/A2lEditor.Core` — 包 `PeakCan.ASAP2`（0.1.1，本地源 `D:\nuget-local`）：解析器、模型、校验器、Writer、diff/merge、MAP/ELF 对齐（`Addressing/`）、XCP IF_DATA 模型（`IfData/`）、解码链（`Layout/`）。消费方式见 [docs/package-consumers.md](docs/package-consumers.md)。
- `src/A2lEditor.Excel` — 包 `PeakCan.ASAP2.Excel`（0.1.1 同发本地源）：Excel ↔ A2L 骨架导入导出。
- `src/A2lEditor.App` — WPF GUI 外壳（recent-files store 在 S1-T7 从 Core 移入 App）。
- `src/A2lEditor.Cli` — CLI 命令行（validate / map / diff / merge / skeleton / find）。
- `tests/` — 单元与集成测试。
- `samples/` — 示例 A2L 文件。

**公开面合同（S1-T7）**：`A2lEditor.Core` 的公开类型已收口至实测 **N = 115**，并由 `tests/A2lEditor.Core.Tests/Architecture/PublicSurfaceGuardTests.cs` 反射守卫逐名锁定。新增公开类型必须同时更新守卫名单与 N。

## 许可

仅供内部使用。
