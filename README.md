# a2l-editor v0.21

Desktop GUI + CLI for working with ASAP2 (`.a2l`) files.

## Verified functionality

The following functionality is implemented and covered by the current test suite:

- Open and save `.a2l` files.
- Parse the implemented ASAP2 1.31 subset.
- Validate files with the CLI command `a2l-editor validate <file>`.
- Launch the WPF GUI shell.
- **Custom A2L syntax highlighting** — keywords (block / structural / data type), identifiers, strings, numbers, comments — colored per ASAP2 1.31 grammar via `Asap131Lexer` reuse.
- **Error window with double-click navigation** — bottom-panel Expander; auto-expands once on first error batch; double-click an error row to jump to its line in the editor. (v0.21 note: this feature was silently broken in v0.20 — the panel's list binding pointed at the control itself and the navigation event had no subscriber; genuinely functional as of v0.21, locked by 13 new UI-wiring regression tests.)
- **Recent files menu** — last 8 opened `.a2l` files; persisted to `%APPDATA%\a2l-editor\recent.json`; clicking a missing file shows an error and auto-removes it from the list.
- **Tree node click-to-jump** — click any `MEASUREMENT` or `CHARACTERISTIC` row in the left-hand tree to jump to its source line + 0.5 s background highlight.
- **MOD_PAR / MOD_COMMON / BYTE_ORDER parsing** — parsed into model (`A2lModule.ModPar`, `A2lDocument.ModCommon`); Writer round-trips both; `BmsModel.a2l` parses with **0 errors, 0 warnings**.
- **Full round-trip fidelity for all block types** — `A2lDocumentWriter` now emits MEASUREMENT, CHARACTERISTIC, AXIS_PTS, COMPU_METHOD, RECORD_LAYOUT, GROUP, MOD_PAR, MOD_COMMON with all fields. `BmsModel.a2l` round-trips through write → re-parse with semantic equality (45 RECORD_LAYOUTs preserved, sample entry fields exact).
- **String literal quote escaping** — `StringLiteralEscaper` mirrors Asap131Lexer.ReadString in reverse.
- **`AXIS_DESCR` / `USER_RIGHTS` / `VERSION` parsing** — parsed into 3 new `A2lModule` list fields. Writer emits all 3 with full content. Closes 1 v0.4 deferred item.
- **`MOD_COMMON` `DATA_SIZE` / `ALIGNMENT_BYTE_ORDER` sub-fields** — parsed into 2 new nullable `A2lModCommon` fields. Writer emits optional lines when non-null. Closes 1 v0.4 deferred item.
- **Multi-line string literal support** — `Asap131Lexer` L130 already supported multi-line; 1 regression test locks the invariant. Closes 1 v0.4 deferred item.
- **`BYTE_ORDER` validator warning** — `A2lValidator` emits Warning "Non-MSB_LAST byte order may not be supported by all ECUs" when `ModCommon.ByteOrder == MSB_FIRST`. Closes 1 v0.4 deferred item.
- **`AXIS_PTS_X` / `INDEX_INCR` / `INDEX_DECR` parsing** — parsed into `A2lModule.AxisPts` and `A2lModule.RecordLayouts[*].Entries`. Writer emits all 3 with full content. Closes 1 v0.5 deferred item.
- **`MOD_COMMON` `ALIGNMENT_OFFSET` sub-field** — parsed into a new nullable `A2lModCommon` field. Writer emits the optional line when non-null. Closes 1 v0.5 deferred item.
- **`VERSION` duplicate block detection** — `A2lValidator` errors on duplicate `VERSION` blocks in a module. Closes 1 v0.5 deferred item.
- **`MOD_PAR` / `MOD_COMMON` truly-multi-line output** — Writer now emits PROJECT / HEADER / MODULE / MOD_PAR / MOD_COMMON with the helper that emits strings verbatim when they contain newlines (escape-style when single-line). Lock test `BmsModel_RoundTrip_PreservesCommentsAndNoNewlines` confirms zero `\n` drift for BmsModel. Closes 1 v0.5 deferred item.
- **Drag-and-drop file open** — drag `.a2l` files from File Explorer onto the MainWindow to open them; visual feedback (DodgerBlue border) during drag-over. Closes 1 v0.6 deferred item.
- **Full menu (Edit / View / Tools / Help)** — 5 top-level menus with 20 sub-items (File: 6 + Edit: 7 + View: 4 + Tools: 2 + Help: 1). Undo/Redo via AvalonEdit UndoStack, Find via AvalonEdit SearchPanel. Format is stub-only ("Not implemented in v0.7"). Closes 1 v0.6 deferred item.
- **Debounce tree rebuild on text change** — `DispatcherTimer(200ms)` prevents excessive tree rebuilds when typing rapidly; tree rebuilds once after 200ms of no further text changes. Closes 1 v0.6 deferred item.
- **`UtfUnknown` BOM detection at file open** — `A2lDocument.LoadFromFile` auto-detects UTF-8 / UTF-16 LE/BE / UTF-32 via UtfUnknown NuGet; ASCII upgrades to UTF-8; BOM stripped before parser handoff to keep `RawText` BOM-free. Closes 1 v0.7 deferred item.
- **Coverage threshold enforcement** — `coverlet.collector` produces Cobertura XML; `CoberturaReport` parser + `verify-coverage.ps1` enforces 80% line / 70% branch gate. Pre-commit hook ships at `scripts/pre-commit` (install once — see "Pre-commit hook" below); after installation it runs the gate before every commit. Closes 1 v0.7 deferred item.
- **Byte-for-byte round-trip fidelity** — `A2lDocumentWriter` prioritizes `doc.RawText` emit when the parser ran on the same file; 1:1 read→save preserves the original source byte-for-byte (no whitespace / comment / format drift). Closes 1 v0.7 deferred item.
- **`A2lEditor.Reuse` linked-source wrapper** — 3 `.cs` files linked from legacy `A2L_UpdateProj/` (`MapSymbolTable` + `MapFormatDetector` + ELF format delegation via ELFSharp 2.17.3); closes the 6-version "MAP/ELF alignment" zombie deferred from v0.1 spec 3.3. Legacy project frozen, zero modifications. **(S1-T2: 已并入 `A2lEditor.Core` 的 `Addressing/`，`A2lEditor.Reuse` 工程已删除；旧源 vendor 进 `Addressing/Legacy/`)**
- **CLI `map <dump-symbols|update|validate>` commands** — batch ECU address updates from MAP/ELF files. Default dry-run, optional `--backup`, `--output`. Supports IAR / HighTech / GCC / ELF32 formats via legacy `MapFormatDetector`.
- **WPF `Tools > Apply MAP...` menu entry** — interactive MAP apply with coverage preview dialog (matched/missing/extra counts) and confirm prompt before write.
- **Structured A2L diff** — `a2l-editor diff compare <file1> <file2>` CLI command for structural comparison of two `.a2l` files. Uses C# record equality for block-level name-based matching; detects Added/Removed/Modified/Unchanged blocks with field-level detail via `A2lDiffService`. Supports `--brief` and `--unchanged` flags.
- **Parser bugfix (v0.11)** — two critical bugs fixed that blocked diff on real A2L files: `ECU_ADDRESS` hex number not consumed (skipped all subsequent blocks),
  and negative limit values (`-40`) not tokenized as `Number` (silently corrupted module parse state).
- **WPF diff viewer** — `Tools > Diff Files...` menu entry opens a modal dialog for file selection and structured diff report display. Provides Copy Report and status bar feedback. Covers all 11 block types with the same report format as the CLI.
- **Two-way A2L merge** — `merge apply <baseline> <modified>` CLI command with compared-wins strategy (Modified/Added → use compared version, Unchanged/Removed → keep baseline). Supports `--dry-run` and `--output`. WPF diff dialog includes `Save Merged...` button.
- **Excel → A2L skeleton generation** — `skeleton generate <excel.xlsx>` CLI command. Reads signal definitions from Excel (.xlsx via ClosedXML) and generates a complete .a2l file with MEASUREMENT, CHARACTERISTIC, and auto-generated COMPU_METHOD stubs. Supports `--sheet`, `--module`, `--comment`, `--output` options.
- **WPF skeleton import dialog** — `Tools > Import from Excel...` menu entry opens a modal dialog with interactive file selection, preview of measurement/characteristic counts, and Save As workflow. Follows the same pattern as the diff/merge dialog.
- **XML/JSON serialization** — `IA2lDocumentSerializer` / `A2lDocumentSerializer` with JSON (via `System.Text.Json`) and XML (via LINQ to `XDocument`) round-trip serialization. JSON supports `JsonStringEnumConverter` for enums. XML builds/parses hierarchical `XElement` trees for all 14 model types. 8 round-trip tests lock fidelity.
- **A2L→Excel export** — `skeleton export <file.a2l>` CLI command. Writes MEASUREMENT and CHARACTERISTIC definitions back to `.xlsx` using ClosedXML, in the same column format as the skeleton import spec. Supports `--output` and `--sheet` options.
- **AXIS_DESCR 属性匹配** — diff/merge 中的 AXIS_DESCR 从索引位置匹配改为按 `Attribute` 字段匹配，消除因插入/删除条目导致的索引错位。`CompareBlockCollectionByIndex` / `MergeBlocksByIndex` 已废弃，由通用 name-keyed 方法替代。
- **交互式合并冲突解决** — `IA2lMergeService.Merge()` 新增可选 `acceptedChanges` 参数（`HashSet<string>`，键格式 `"BlockType:Name"`），仅应用用户接受的变更。WPF `DiffReportDialog` 的 "Save Merged..." 按钮改为先弹出 `MergeConflictDialog` 审查窗，显示所有 Modified/Added/Removed 变更列表，用户可逐个勾选跳过后执行合并。2 个 Core 测试 + 4 个 ChangeItem 测试覆盖。
- **v0.21 — UI wiring fixes** — ErrorListPanel 数据绑定 + 双击跳转真正接通、View > Toggle Tree 实现列宽切换、File > New 全量重置编辑器状态并清空 undo 栈、移除死属性 `ErrorCount`。13 个新 UI 回归测试锁定。
- **v0.21 Batch B — 数据正确性修复** — 未知 ASAP2 块（IF_DATA 等）语义编辑后原样保留、ECU_ADDRESS 按前缀解析（0x→hex / 纯数字→decimal）且写回保真、块注释/字符串转义/十六进制字面量的行列号漂移修复、Excel 导出→再导入保真（CHARACTERISTIC 的 DataType/Conversion 不再丢失）+ 非法输入行级报错、统一文件加载入口（UtfUnknown 检测，新增 `System.Text.Encoding.CodePages` 使 GB18030 正确解码，UTF-16/32 源文件按原编码写回）、重名模块/块 diff/merge 崩溃防护（按出现序配对）、合并冲突对话框统计全部块类型 + acceptedChanges 键补 module 命名空间（含 MOD_PAR 门控）。31+2 个新测试锁定。
- **v0.21 Batch C — 架构债清理** — `A2lDocument.HasSemanticEdits` 显式不变量取代散落的 `RawText=""`（语义修改后原始文本保留）；CLI 退出码统一为 0=成功 / 1=有可上报发现（差异、校验问题、覆盖缺失）/ 2=操作错误（解析失败、IO、非法输入，`ExitCodes` 常量类）；Export to Excel 与 Apply MAP 从 code-behind/静态命令类下沉进 `MainWindowViewModel`（对话框全部走 `IDialogService`，新增 `SaveExcelFile`/`OpenMapFile`/`Confirm`）；Save/SaveAs 的 IO 异常经对话框上报不再崩进程；**Format 菜单实装**（解析后语义重排版，未知块逐字保真）；关闭时未保存提示；`A2lEditor.Reuse` 的仓库外链接源 vendor 进 `Legacy/`。18 个新测试锁定。
- **v0.21 Batch C2 — 异步化 + 三路合并** — Core 异步加载/解析（`A2lTextFileReader.ReadTextAsync` / `Asap131Parser.ParseTextAsync` / `A2lDocument.LoadFromFileAsync`，均带 `CancellationToken`）；GUI Open/OpenRecent 改 `AsyncRelayCommand`（大文件打开不冻 UI）；树懒加载（先只建模块条目，展开时填充）+ UI 虚拟化；语法高亮分类移到后台线程（generation 守卫，最新请求胜出）；**三路合并**（`A2lMergeService.MergeThreeWay`，共同祖先 + 块级粒度：单侧改动采纳 / 双侧同改幂等 / 双侧异改冲突并 ours 胜出 / 一删一改冲突按 ours 状态；块比较用结构相等——record 默认 Equals 对集合成员只比引用，独立解析的块会被误判改动）；CLI `merge threeway <ancestor> <ours> <theirs> [--output]`，退出码无冲突 0 / 有冲突 1（仍写出 ours-wins 结果，stderr 列冲突）/ 文件缺失或解析失败 2。**GUI 三路合并入口留待后续版本**。27 个新测试锁定（含评审 fix-round 的 4 个）。

## Tests

309 passing + 0 skip across 5 test projects (S1-T7 后):

- `A2lEditor.Core.Tests` — 193 (v0.21 batches + S1-T7 adds the `PublicSurfaceGuardTests` reflection guard locking the 51-type public surface; RecentFiles store tests moved to App.Tests with the type)
- `A2lEditor.Cli.Tests` — 20 (Batch C unifies exit codes 0/1/2; C2 adds `merge threeway` tests)
- `A2lEditor.App.Tests` — 76 (v0.21: 13 UI-wiring regression tests + merge-dialog/export/apply-map/format/close-prompt + async open/IO-error-dialog tests; S1-T7 移入 9 个 RecentFiles store tests)
- `A2lEditor.Excel.Tests` — 14 (S1-T6 新增工程)
- `A2lEditor.IntegrationTests` — 6

## Deferred to v1.0+

The following are intentionally not claimed as v0.20 functionality:

(none — all deferred items from v0.1–v0.19 are now implemented)

## Tech stack

- .NET 8
- WPF
- AvalonEdit 6.x
- CommunityToolkit.Mvvm
- C# 12
- xUnit + FluentAssertions + Moq

## Quick start

```powershell
# Build
dotnet build a2l-editor.sln -c Release

# Run all tests (296 PASS + 0 SKIP expected)
dotnet test a2l-editor.sln --nologo

# Launch the WPF GUI
dotnet run --project src/A2lEditor.App

# CLI validate
dotnet src/A2lEditor.Cli/bin/Release/net8.0/a2l-editor.dll validate samples/BmsModel.a2l
```

A self-contained Windows x64 executable (~65 MB) is produced at `publish/a2l-editor.exe` by `scripts/package.ps1` (or `dotnet publish` directly — see `scripts/package.ps1` body).

## Pre-commit hook (coverage gate)

The hook is **not installed automatically** — run the install command once per clone. After installation it runs the full test suite and the coverage gate before every commit, blocking commits that drop line coverage below 80% or branch coverage below 70% (thresholds from `docs/superpowers/coverage-config.json`, measured on the `A2lEditor.Core.Tests` report):

```powershell
Copy-Item scripts\pre-commit .git\hooks\pre-commit
```

The hook runs `dotnet test a2l-editor.sln` (all test projects, incl. Cli.Tests) and then enforces `scripts/verify-coverage.ps1` against the `TestResults/hook-core/*/coverage.cobertura.xml` report. Skip with `git commit --no-verify` when needed.

# Validate an A2L file with the CLI
dotnet run --project src/A2lEditor.Cli -- validate samples/BmsModel.a2l
```

CLI exit codes (v0.21 C2 unified): `0` = success with nothing to report; `1` = operation succeeded with reportable findings (diff found differences, validate found Error-severity issues, map coverage has missing symbols); `2` = operational error (file missing, parse failure, I/O error, invalid input).

## Project layout

See [docs/architecture.md](docs/architecture.md) for the high-level architecture and the [Plan v0.1.1 architecture section](docs/superpowers/plans/2026-07-16-a2l-editor-v0-1-1.md#task-19-readme-docs-tag--revised-honest-scope).

- `src/A2lEditor.Core` — package `PeakCan.ASAP2`: parser, model, validator, writer, diff/merge, and MAP/ELF alignment（S1-T2 起含 `Addressing/`，legacy MAP readers 已 vendor 为 internal）。
- `src/A2lEditor.Excel` — package `PeakCan.ASAP2.Excel`（S1-T6 拆出）：Excel ↔ A2L skeleton import/export。
- `src/A2lEditor.App` — WPF GUI shell（recent-files store 在 S1-T7 从 Core 移入 App）。
- `src/A2lEditor.Cli` — CLI validation command.
- `tests/` — unit and integration tests.
- `samples/` — sample A2L files.

**公开面合同（S1-T7）**：`A2lEditor.Core` 的公开类型已收口至实测 **N = 51** 并由 `tests/A2lEditor.Core.Tests/Architecture/PublicSurfaceGuardTests.cs` 反射守卫逐名锁定（spec §3 决定 1）。新增公开类型必须同时更新守卫名单与 N。

## Plans

- [Plan v0.1](docs/superpowers/plans/2026-07-16-a2l-editor-v0-1.md)
- [Plan v0.1.1](docs/superpowers/plans/2026-07-16-a2l-editor-v0-1-1.md)
- [Plan v0.2](docs/superpowers/plans/2026-07-16-a2l-editor-v0-2-ux.md)
- [Plan v0.3](docs/superpowers/plans/2026-07-17-a2l-editor-v0-3-parser.md)
- [Plan v0.4](docs/superpowers/plans/2026-07-17-a2l-editor-v0-4-roundtrip.md)
- [Plan v0.5](docs/superpowers/plans/2026-07-17-a2l-editor-v0-5-parser-followup.md)
- [Plan v0.6](docs/superpowers/plans/2026-07-17-a2l-editor-v0-6-parser-followup.md)
- [Plan v0.7](docs/superpowers/plans/2026-07-17-a2l-editor-v0-7-ui-trio.md)
- [Plan v0.8](docs/superpowers/plans/2026-07-17-a2l-editor-v0-8-tooling.md)

## License

Internal use only.
