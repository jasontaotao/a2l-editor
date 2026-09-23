# Architecture

High-level architecture of a2l-editor (updated for v0.21, including Batch A/B/C and Batch C2).

## Layers

- `A2lEditor.Core` (`netstandard2.1`, package `PeakCan.ASAP2`): ASAP2 lexer (`Asap131Lexer`) and parser (`Asap131Parser`), model (`A2lDocument` + block records), serializer (`A2lDocumentWriter`), diff/merge services, MAP alignment service, validator, unified file loading (`A2lTextFileReader` with UtfUnknown encoding detection), the MAP/ELF symbol-table adapter (`Addressing/MapSymbolTableAdapter` — merged from the former `A2lEditor.Reuse` project in S1-T2; legacy MAP readers vendored as `Addressing/Legacy/`, ELF reading via ELFSharp), the XCP IF_DATA model (`IfData/` — PROTOCOL_LAYER/DAQ/DAQ_LIST/EVENT/PAG/PGM/SECTOR/SEGMENT/ADDRESS_MAPPING/XCP_ON_CAN + `XcpSchema` A2ML 对账)，and the decode chain (`Layout/` — `ByteLayout` 端序读写、`ValueContract`/`ContractSet`/`AcquisitionPlan`、快照 `ContractSnapshotCodec`). Public surface is measured **N = 107** types (S1-T7 起 51 → T12 53 → T13 75 → T18 76 → T20 87 → T21 100 → T22 102 → T23 107，每次增减均经评审确认) and locked by the reflection guard `tests/A2lEditor.Core.Tests/Architecture/PublicSurfaceGuardTests.cs`; new capabilities go through the `Asap2PackageApi` facade instead of new public types.
- `A2lEditor.Excel` (`netstandard2.1`, package `PeakCan.ASAP2.Excel`, S1-T6): Excel skeleton import/export (`A2lSkeletonService`, `A2lExcelExporter`), split out of Core so ClosedXML stays out of the main package's dependency closure.
- `A2lEditor.App` (`net8.0-windows`): WPF GUI shell — AvalonEdit editor, `MainWindowViewModel` (CommunityToolkit.Mvvm) owning all business logic (open/save/save-as/new/format/validate/export-to-excel/apply-map/recent files/close confirmation), dialogs behind `IDialogService`, WPF dialogs (`DiffReportDialog`, `MergeConflictDialog`, `ImportExcelDialog`) are pure View. The recent-files store lives here (S1-T7: `App/RecentFiles/` moved out of the package; App-only consumer).
- `A2lEditor.Cli` (`net8.0`): System.CommandLine CLI (see commands below).

Dependency direction: `App` / `Cli` → `Core`; `App` → `Core` + `Excel`; `Excel` → `Core`.

## CLI commands

- `validate <file>` — parse + semantic validation (JSON output via `--json`).
- `diff compare <file1> <file2>` — structured diff of two .a2l files (`--brief`, `--unchanged`).
- `merge apply <baseline> <modified>` — two-way merge with compared-wins strategy (`--dry-run`, `--output`).
- `merge threeway <ancestor> <ours> <theirs>` — three-way merge with common ancestor; block-level granularity, conflicts resolve to ours and are listed on stderr (`--output`, default `<ours>_merged.a2l`). Exit codes: 0 no conflicts, 1 conflicts (result still written), 2 operational error.
- `map dump-symbols|update|validate` — MAP/ELF symbol dump, address update (`--dry-run` default true, `--backup`, `--output`), coverage validation.
- `skeleton generate|export` — Excel → A2L skeleton generation and A2L → Excel signal export.

## Write-back invariant (v0.21)

`A2lDocumentWriter` emits `RawText` verbatim unless `HasSemanticEdits` is set: a document loaded from file keeps its original text; services that mutate the model (`MapAlignmentService.ApplyAddresses`, `A2lMergeService`) mark `HasSemanticEdits = true`, which forces the semantic emit path while preserving `RawText` for reference.

## CLI exit codes (v0.21 C2)

`ExitCodes`: `0` = success with nothing to report; `1` = success with reportable findings (differences / validation issues / coverage gaps); `2` = operational error (missing file, parse failure, I/O, invalid input).

## Data flow

- Open: file dialog (`IDialogService`) → `A2lTextFileReader.ReadTextAsync` (async charset detection + decode on background thread, `CancellationToken`-aware) + `Asap131Parser.ParseTextAsync` → ViewModel raw text, parse errors, module summary; recent-files store updated; IO failures surface via error dialog.
- Save/Save As: editor text → `Asap131Parser.ParseText` → (fatal errors block the save via dialog) → `A2lDocumentWriter.WriteToFile` (source-encoding aware; Unicode encodings written back as-is, others as UTF-8+BOM). IO errors surface through the dialog service.
- Format: editor text → parse → semantic re-emit (unknown blocks preserved verbatim) → editor text updated, marked dirty.
- Apply MAP: editor text → parse → `IMapAlignmentService` load/validate/apply → coverage confirm dialog → semantic emit back into the editor.
- Merge (CLI): `merge threeway` → parse 3 files → `A2lMergeService.MergeThreeWay` (block-level structural comparison via deep equality; conflicts resolve to ours and are reported) → semantic emit; conflict presence drives exit code 1.
- Close: `MainWindow.OnClosing` → `MainWindowViewModel.ConfirmClose()` → dirty documents require confirmation.

## Verification

Run the complete solution test suite (499 tests, 0 skip, across Core/Cli/App/Excel/Integration) with:

```powershell
dotnet test a2l-editor.sln --nologo
```
