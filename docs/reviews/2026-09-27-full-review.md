# a2l-editor 全量评审报告

- 日期：2026-09-27　评审对象：HEAD `57307c3`（工作树，S1-fix7 合并后）
- 视角：软件架构 / 测试 / 标定工程师（界面与使用）
- 证据标注：**[实测]** = 本次会话用已构建的 CLI 跑出可复现结果（附命令与输出）；**[已核]** = 本次会话读到具体 file:line；**[转述]** = 来自子系统深读，我未逐行复核（按待核处理，不要当依据下结论）

---

## 0. 一句话

解析/保真这一层是真做出来了的（1.5 MB 真机合并文件 `App_merge_INCA.a2l` 解析 0 error、只有 2 条"未知块原样保留"警告，552 个测试全绿）；**但产品的两条对外承诺——"diff 能告诉你两份 A2L 哪里不是一回事"和"零编辑存盘字节一致"——今天都是假的，而且都是可实测复现的假**。架构侧最大的问题不是代码质量，是**安全机制接错了线**：全套唯一的写盘前拦截（SaveGuard）只挂在"结构上不可能失败"的那条路径上，而真正会重排全文的三条写盘路径都不过它。

## 1. 规模与基线 [已核/实测]

| 面 | 数 |
|---|---|
| src 代码行 | Core 10,342 / App 1,997 / Cli 975 / Excel 327 = **13,641** |
| 测试行 | 8,796 + 1,508 + 496 + 359 + 216 = **11,375** |
| 用例 | **552 全绿 0 skip**（Core 430 / App 80 / Cli 22 / Excel 14 / Integration 6），今天 Debug 全量跑，耗时 ~50 s |
| 覆盖率（今天重测 Core 报告） | 聚合 **85.54% line / 70.81% branch**；闸门 80/70 → **分支只余 0.81 个百分点余量** |
| 类级 | 125 个类里 **22 个线率 <80%**、**19 个分支 <70%** |
| 提交 | 200 条，其中 fix 类约 64 条 |
| 文档漂移 | README 称 499 用例（实际 552）、公开面 N=107（守卫里已是 **109**）、包 0.1.0（csproj 0.1.1）、CLI csproj 版本 0.9.0 |

---

## 2. 六个可复现实验（本节是全报告的骨头）

复现命令都用现成产物：`CLI=src/A2lEditor.Cli/bin/Debug/net8.0/a2l-editor.dll`，工作目录 `D:/claude_proj2/.tmp/a2lrev/`（实验文件不在仓库内）。

### 实验 1 —— 零更新的 `map update` 把中文 A2L 整文件换了编码　[实测]

```
dotnet $CLI map update src_gb.a2l samples/MiniMapFixture.iar930.map --no-dry-run --output out.a2l
[INFO] Loaded 6 symbols ...  Coverage: 0/6 matched (0.0%); 6 missing, 354 extra
[OK] Updated 0 fields (surgical patch); written to .../out.a2l        exit=0
```
输入 `samples/BmsModel.a2l`：不是合法 UTF-8、可按 GB18030 全解。输出：合法 UTF-8、**不再能按 GB18030 解码**，字节从第 5242 个开始不同，684,796 → 700,945 字节。

三点同时成立：① **0 个符号匹配仍写盘且退出 0**；② 一次"什么都没改"的操作改了整文件字节；③ 编码从 GB18030 变成无 BOM UTF-8，工具任何地方都没说。根因 [已核]：`A2lDocumentWriter.cs:33-43 ResolveEncoding` 只把 `utf-16/32` 按原编码写回，其余（含 `gb18030`）一律落 UTF-8；注释里的理由"CodePages-only 编码无 provider 不可解析"已过期——`A2lTextFileReader.cs:31` 早就注册了 CodePages provider，`Encoding.GetEncoding("gb18030")` 今天是能拿到的。**字符没丢，字节全变**：对版本管理里的交付 A2L 就是一次 700 KB 的全文件 diff，对按 CP936 读文件的老工具链就是一片乱码。GUI 的 Ctrl+S 走同一个函数（`MainWindowViewModel.cs:93`），所以这不是 CLI 专属。

### 实验 2 —— Excel 往返在自家真机样本上断链　[实测]

```
dotnet $CLI skeleton export samples/App_merge_INCA.a2l --output real.xlsx   → 965 MEAS + 1377 CHAR, exit 0
dotnet $CLI skeleton generate real.xlsx --output back.a2l
  Error: Unknown data type 'BOOLEAN' at Excel row 1014.   exit=2   （没有任何输出文件）
```
导出端写出的数据类型名，导入端的 8 项白名单不认 [已核：`A2lExcelExporter.cs:70,88-91` 与 `A2lSkeletonService.cs:143-155`]。报错确实带行号，但是**整表失败**而不是逐行跳过——README:49 说的"非法输入行级报错"名不副实。次生面 [转述]：导出把 CHARACTERISTIC 类型一律写成 `CHARACTERISTIC`、导入一律还原成 `VALUE`，CURVE/VAL_BLK/MAP（真机 82/48/29 处）、AXIS_DESCR（112）、GROUP（2691）、RECORD_LAYOUT（69）、COMPU_METHOD（195）在这个 10 列格式里无处存放，往返后**曲线/映射塌成标量**，conversion 退化成恒等存根。

### 实验 3 —— 地址段 + IF_DATA 变更，diff 报"零差异"并退出 0　[实测]

两个文件只差两处：`MEMORY_SEGMENT` 的 `0x20015F00 → 0x20016F00`，以及一个未建模的 `/begin IF_DATA CANAPE_ADDRESS_UPDATE` 块的内容。

```
dotnet $CLI diff compare seg_a.a2l seg_b.a2l
Summary: 0 Added, 0 Removed, 0 Modified
All blocks unchanged.          exit=0
```
根因 [已核]：`ModuleDiff` 只有 10 个块列表 + ModParChange（`Diff/ModuleDiff.cs:6-19`），**没有 MEMORY_SEGMENT、没有 unknown block、没有 IF_DATA**；`A2lDiffService.cs:342-351` 的判定是"record 相等性说不等 → 字段比对器返回 0 条 → 降级 Unchanged"。
含义：固件挪了地址段、XCP/CANape 侧改了 IF_DATA，这个工具报告"两份文件一样"，并且用退出码 0 把这个结论交给你在 CI/脚本里信。**这正是 2026-09-24 那份多源体检 spec 立项目的要抓的第 2 类事故（合串了），而现有 diff 看不见它。**

### 实验 4 —— CURVE 的轴换算改名，diff 同样报"零差异"　[实测]

只把 CHARACTERISTIC 内嵌 `AXIS_DESCR` 的 conversion 从 `CM_AXIS_OLD` 改成 `CM_AXIS_NEW`（父块 9 个标量字段都不动）：

```
dotnet $CLI diff compare ax2_a.a2l ax2_b.a2l → All blocks unchanged.  exit=0
dotnet $CLI merge apply ax2_a.a2l ax2_b.a2l --dry-run → Applied: 0 changes
```
根因 [已核]：`CompareCharacteristic`（`A2lDiffService.cs:414-427`）只比 9 个标量字段，**AxisDescrs / MatrixDim / Format / EXTENDED_LIMITS / CAL_ACCESS / BodyTail 全不入比**。真机 `App_merge_INCA.a2l` 的 112 个 AXIS_DESCR 全部内嵌在 CHARACTERISTIC 里，模块级 AXIS_DESCR 列表基本为空 → 轴换算/轴点数的变更在 diff/merge 里等于不存在。

### 实验 5 —— 重名 MODULE：diff 已按出现序修好，merge 没跟上　[实测]

```
dotnet $CLI diff compare dup_base.a2l dup_mod.a2l → [MODULE] Dup#1 Modified（正确配对）
dotnet $CLI merge apply dup_base.a2l dup_mod.a2l --dry-run
  Merge error: An item with the same key has already been added. Key: Dup      exit=2
```
[已核] `Merge/A2lMergeService.cs:46-47` 仍是 `ToDictionary(m => m.Name)`。README:49 的"重名模块/块 diff/merge 崩溃防护"只对了一半。失败是响亮的（exit 2，不毁文件），但功能上两路合并对多 ECU/重名模块的文件不可用。

### 实验 6 —— 全语义 emit 到底丢什么：把账算清　[实测]

`merge apply` 强制走全语义 emit，输入输出都留着：

| 指标 | 基线 | 语义 emit 产物 |
|---|---|---|
| 行数 | 16,693 | **15,334**（-1,359） |
| `/begin` 总数 | 1,326 | 1,326（**块一个没丢**） |
| MEAS/CHAR/CM/RL/GROUP | 354/904/8/45/3 | 354/904/8/45/3 |
| 含注释的行 | 11,414 | 11,365（**-49**） |
| 空白行 | 1,319 | **2** |
| `@ECU_Address@` 行内标注 | 1,260 | 1,260（在块内，随 SourceText 存活） |
| 编码 | GB18030 | UTF-8 |
| 产物 `validate` | — | 0 error，exit 0 |

结论 [实测+已核]：**"未编辑的块整块原文回显"这条纪律是真的**（`A2lDocumentWriter.cs:102 TryWriteSourceText`，8 类块短路），所以语义 emit 不是灾难级丢内容；代价是①块间空白/分隔全平、②**没有 SourceText 的四类块被无条件重排**（COMPU_METHOD / USER_RIGHTS / VERSION / AXIS_PTS_X，见 `:686-688` 自述"哨兵兜底"），那 49 行消失的注释全是 COMPU_METHOD 里的 `/* Coefficients */` 这类列对齐说明、③按类型重排块序、④连带实验 1 的转码。对"交付文件在版本库里"的场景，这一发就是全文件重写。

---

## 3. 软件架构视角

### 3.1 写回瀑布与"接线错位"（本报告认定的头号架构问题）

```
                       ┌── 磁盘/编辑器文本 ──┐
 打开 → RawText ───────┤ HasSemanticEdits?   ├──── false → 逐字回显 RawText（GUI Save 恒走这里）
                       └────────┬────────────┘
                        true    │
              ┌─────────────────┼──────────────────────┐
              ▼                 ▼                      ▼
   ① MapTextPatcher    ② TryEmitWithLinePatches   ③ 全语义 emit
   （只换一行）          （原文为底稿贴补丁）        （重排全文，实验 6）
```

| 写盘路径 | 走不走 SaveGuard | 走哪条 emit |
|---|---|---|
| GUI Save / SaveAs（`VM:83,177`） | **走** | 恒逐字回显 |
| CLI `map update` 回退（`MapUpdateCommand.cs:118,128`） | 不走 | ①/②/③ |
| CLI `merge apply` / `threeway`（`MergeApplyCommand.cs:62`、`MergeThreeWayCommand.cs:57`） | 不走 | ③ |
| GUI `DiffReportDialog:150`（存合并结果）、`ImportExcelDialog:116` | 不走 | ③ |
| GUI `Format`（`VM:294`） | 不走 | ③ |

[已核] 关键事实：GUI Save 交给 SaveGuard 的文档 `RawText=编辑器全文、HasSemanticEdits=false` ⇒ `EmitToString` 原样回显 ⇒ "再解析一遍比指纹"（`SaveGuard.cs:35-54`）**在构造上恒等**——除非解析器不确定，它不可能报红。推导链条两处都复核过：`Asap131Parser.cs:262-264` 构造 `A2lDocument` 时把整份 `_rawText` 放进 `RawText` 位参（`ParseText` 的产物永远带原文），`A2lDocumentWriter.cs:50-53` 见 `RawText` 非空且 `!HasSemanticEdits` 就 `sw.Write(doc.RawText); return;`。也就是说 spec §9 那条"宁可误报也不许静默改坏用户文件"的唯一严重性升级，被装在了**它永远不会响**的那条线上；②③两条会真重排全文、真丢列注释、真换编码的路径，一次都不叫它。`SaveGuardTests` 用注入的"故意漏写 FORMAT 的 emitter"能把它测红，恰恰说明它能防的东西只有语义 emit，而生产里语义 emit 不经过它。

### 3.2 其余架构发现（按可动性排序）

1. **[已核] 块类型知识散布 9 个文件**：`grep -rl '"MEASUREMENT"' src --include=*.cs` = 9（Lexer / Parser / Writer / SaveGuard / Diff / Merge / ThreeWayMerge / Cli DiffCommand / Excel Exporter）。加一个块类型必须同时改这 9 处，而历史上每处都漏过（AXIS_PTS 不在 SaveGuard 指纹、MEMORY_SEGMENT/unknown 不在 ModuleDiff、Excel 不认导出自己写的类型名）。方向不是重写解析器，而是把"块类型清单"收成一份表（名称 + 指纹字段 + 是否入 diff + 是否入 Excel 列），9 处从表生成。
2. **[已核] 三套 emit 决策是分散布尔**，不是一个可审计谓词：`W:50` echo 短路、`W:736` 行补丁门禁、`PATCH:24-45` 返回 null 即放弃、调用点瀑布在 `MICLI:103-106` 与 `VM:245-249`。`HasSemanticEdits` 是公共 record 位参（`A2lDocument.cs:18`），4 处可写、无不变量。新增编辑入口忘置位 ⇒ 编辑被 echo 静默吞（就是 MAP2 那个回归的形状）。
3. **[已核] 编辑入口只有一个**：`grep -rn WithEdited src` 只命中 `Model/A2lMeasurement.cs:35`。全仓能清 `SourceText` 的对象只有 MEASUREMENT 的地址，因此 CHARACTERISTIC/AXIS_PTS/GROUP 的语义编辑今天不存在——这也意味着第 3.1 节里"edited 记录靠指纹兜底"的能力目前**只在一个字段上被激活过**。
4. **[已核] SaveGuard 看不到"文件被人从外面改过"**：`Verify` 签名里没有路径，`grep GetLastWriteTime src` 0 命中。INCA/同事在编辑器打开后改了同一个文件，后存者整文件覆盖。写盘也不是原子写：`W:20-26` 是唯一落盘语句，`new StreamWriter(path, append:false)`，无 temp+rename、GUI 无备份（`MapApplyOptions(false,false,null)`），CLI `--backup` 默认关且 `File.Copy(overwrite:true)` 会覆盖上一份干净备份。断电/磁盘满/进程被杀 = 半截 A2L。
5. **[已核] 解码链（Layout/ + IfData/，约 40 个公开类型）在本仓 0 消费者**：`grep -rln "Asap2PackageApi|ValueContract|AcquisitionPlan|ContractSet|ByteLayout|XcpIfData" src/A2lEditor.{App,Cli,Excel}` = **NONE**。它是给外部 XCP host 建的，方向没错，但没有任何仓内使用方兜住签名与语义；加上 `PublicSurfaceGuardTests.cs:164` 那句 `GetExportedTypes().Length.Should().Be(109)` 是**手工数字**（README 还写 107），公开面守卫实际保护的是"记得改测试的人"。
6. **[转述，但与我读到的代码一致] 多模块文档在采集计划上是硬崩**：`Layout/AcquisitionPlan.cs:64-68` 的 PID 撞键抛异常，而 `ContractSet.cs:33-37` 重名只留第一个；三份样本都只有 1 个 MODULE，双 ECU 文件从没走过。
7. **[转述] 4 段死代码 + 1 个失效配置留在 diff 里**（`ExcludeProperties` 无引用、两个 `*ByIndex` 方法 README 说废弃但仍留着、`AddIfChangedDouble`），`A2lDocumentSerializer`（633 行、internal、src 内 0 调用者，XML 路由还会丢 UnknownBlocks）。它占了 734 的分支复杂度计入覆盖率分母，实际是"测试专用装配"。
8. **[已核] CI 从未对当前代码跑过**：`git status -sb` = `main...origin/main [ahead 91]`，而 `ci.yml:5` 仍写"本仓库当前没有远端，这个 workflow 跑不了"。CI 里 `verify-coverage.ps1` 有 6 处"量不到就 exit 0"（fail-open），本地 pre-commit 才是 fail-closed；CI 只 `dotnet pack` Excel（`ci.yml:62`），而 Excel 的 nuspec 依赖 `PeakCan.ASAP2`，Core 的 pack 在 CI 里不存在。
9. **[已核] 校验能力被劈成两半**：产品入口只用 `A2lValidator`（65 行、**7 条规则**：PROJECT 名空(12)、`BYTE_ORDER=MSB_FIRST` 警告(15-19)、MODULE 名空(32)、模块内 MEAS/CHAR 共用一个 `HashSet` 的重名(35-46，跨模块不查)、模块内多 VERSION(49-53)、**只有 MEASUREMENT** 引用未知 COMPU_METHOD 且只是 Warning(56-63)）；S1 建好的 5 类跨块检查 `Asap2PackageApi.CollectCrossChecks` **只被 6 个测试调用**（`grep CollectCrossChecks src/A2lEditor.{Cli,App}` 0 命中）。字节序冲突、MAX_CTO_PGM=0、CAN ID 越界、SEGMENT 页数矛盾、地址缺失——这些能力已经写完，只差接线。AXIS_PTS/COMPU_METHOD/RECORD_LAYOUT/GROUP 重名、CHARACTERISTIC 的 RecordLayout/Conversion 悬空、限值超数据类型量程、地址重叠/越出 MEMORY_SEGMENT，今天都没有规则；`CompuFormula.IsDegenerate`（`CompuConversion.cs:250` 附近）已实现却无人调用 [转述]。

## 4. 测试工程师视角

**能防住的**：语义 emit 漏字段（变异 emitter 测）、BOM/UTF-16 存盘、MAP 应用外科补丁只改一行、XCP schema 与样本内嵌 A2ML 逐条对账（`AmlReconciliationTests`，52 个命令码逐条比，两套独立数据源——全套最强的一处）、真机普查（965/1377/195/69/49/112/2691/2227/2503/1538/148，我对 `App_merge_INCA.a2l` 独立复核一致，是**对输入实测**不是对输出冻结）。

**防不住的（按风险）**：

| # | 事实 | 证据 |
|---|---|---|
| 1 | **diff/merge/validator 三个测试工程 0 个用例来自真实解析**：`grep -rn "LoadFromFile\|ParseText\|SampleFiles" tests/A2lEditor.Core.Tests/{Diff,Merge,Validation}` = 0 命中，全是 `DiffFixtures.DocWith(...)` 手搓内存对象。实验 3/4/5 那三个假阴性，这套测试一个都抓不到 | [已核] |
| 2 | 典型反模式 `DiffDocuments(doc, doc)` / `Merge(doc, doc)`（同一对象当两侧），引用相等直接短路，结构上不可能发现引用相等类 bug | [转述+我读到同形代码] |
| 3 | **写盘字节层 0 测试**：非原子写、只读属性、被占用、磁盘满、并发外部改写，全无 | [已核，grep 无对应用例名] |
| 4 | 覆盖率门的作用域失真：闸门只看 Core 报告的**根节点聚合属性**（`verify-coverage.ps1:73-74` 只读 `<coverage>` 上的 `line-rate`/`branch-rate`）；App/CLI/Excel 明确"只报不门"（09-23 落盘报告：App 25.64%/20.71%、Cli 35.66%/25.15%、**Excel 2.28%/1.45%**）→ src 的 3,299 行（24%）无门。Core 内部 22 个类单体 <80%，被平均掉；`A2lDocumentWriter` 今天 **77.4% line / 67.7% branch（cx 491）两项都不达标**，`A2lDiffService` **56.6%/61.9%（cx 216）**，`A2lDocumentSerializer` 82.2%/**54.5% branch（cx 734）**，而分支闸门总闸值 0.70 只剩 0.81 pp 余量 | [已核脚本 + Core 数字我今天重跑；App/Cli/Excel 三份取自仓库现存 09-23 报告，未重跑] |
| 5 | 12 个"删掉功能仍绿"的用例（`A2lTextEditorNavigationTests` 3 个只断 `NotThrow`；`ByteForByteRoundTripTests` 断 `output==doc.RawText` 而 RawText 是同一次 load 读进来的——构造性成立；`BmsModelParserVerifyTests` 的期望值取自被测解析器且明写 `BeGreaterThanOrEqualTo(1)`，真机 354 个 MEASUREMENT 丢 353 个也不会红；`MainWindowDebounceTests` 测的是 `DispatcherTimer` 自己） | [转述] |
| 6 | 语料只有 2 个真机文件且同源一条线；非法输入用例约 24 个，但**未闭合字符串 / 0 字节 / 孤立 `/end` / CRLF-only / 二进制 / 大文件全没有**；fuzz/属性测试 0（FsCheck 未引用，`new Random` 0 处）；Verify.Xunit 被 3 个 csproj 引用却 0 个 `.verified.*` 文件 | [转述] |
| 7 | 测试会动真实用户环境：`MainWindowViewModelTests` 25 处用 1 参构造 → `RecentFilesStore.DefaultPath = %APPDATA%\a2l-editor\recent.json`，其中 `ClearRecent_EmptiesRecentFilesCollection` 会清掉**开发机上的真实最近文件列表**（同项目 `RecentFilesStoreTests` 自己做了 temp 隔离，VM 测试没做） | [转述，代码形态与我读到的 ctor 一致] |
| 8 | 脆弱点：`IntegrationTests/CliValidateTests.cs` 在测试里跑 `dotnet build`+`dotnet run`（`WaitForExit` 无超时）——本次评审被禁止并行的原因就是它；`StaRunner.cs:22` 的 `t.Join()` 无超时；`Path.GetTempFileName()` 24 处只 1 处清理 | [已核 + 现场印证] |
| 9 | 性能 0 计时断言：真机实测 1.5 MB 解析+校验 0.244 s、两份 0.68 MB 文件 diff 0.200 s [实测]，今天没有任何断言守住"50 MB 不塌成 O(n²)"；`SkipToMatchingEnd` 是最可能的二次项 [转述] | [部分实测] |

**建议的测试投资顺序**（每条都是"做什么 → 防住什么"）：
1. 把实验 3/4/5 直接固化成回归用例（真文件解析出来的 diff/merge，而不是手搓对象）→ 防住本节 §2 的四个假阴性永久复发。
2. `WriteToFile` 改 temp + `File.Replace`，加"写入中途异常 ⇒ 原文件字节不变"3 例 → 防住唯一能一次毁掉整个生产 A2L 的路径。
3. 编码契约测试：GB18030 真中文文件 save→reload 逐字节相等（或明确断言"编码已变并在 UI 报出来"）→ 把实验 1 从"没人知道的转码"变成"钉住的契约"。
4. 真机语料 20–50 份参数化 [Theory]（INCA/CANape/ETAS/手改混合）→ 防住"只有两个样本的世界"。
5. XAML 绑定守卫（3 个 .xaml 全部绑定解析零 binding-error）+ 11 个块类各一条 merge 对话框路径 → 把 v0.20"错误窗静默失联"那一整类从逐实例升级为整类常绿。
6. 每个 `/begin` 分派名一条"截断体不得吞后续 `/end`"→ `DefaultFallbackGuard` 现在只钉 4 个槽位。
7. 强制 `CurrentCulture=de-DE` 跑一遍 Core → 防住未来某台海外机器上的数值文案/解析漂移（整数 TryParse 无 culture 属低风险，主要面在错误文案内插 double）。
8. 计时上限用例（合成 20–50 MB，`Slow` 标签可跳）+ 陈旧/并发保存守卫用例。

## 5. 标定工程师视角（界面与使用）

现状定性：**这是一台"A2L 语法着色 + 名字树"的文本编辑器，不是标定数据浏览器**。`MainWindow.xaml:105-118` 只有三个区域（TreeView / AvalonEdit / ErrorListPanel），**没有第四个面板**，因此没有任何字段级视图或编辑器 [已核：XAML 结构 + `PopulateModuleChildren` 只渲染 MEASUREMENT/CHARACTERISTIC 两类，`MainWindow.xaml.cs:101-121`]。

### 5.1 能力矩阵

| 标定日常动作 | 有没有 | 入口 | 评价 |
|---|---|---|---|
| 按名字找变量 | 半 | 只有 AvalonEdit 原生 Ctrl+F（`MainWindow.xaml.cs:226`） | 纯文本匹配，无"按 A2L 对象名检索并跳到 `/begin` 行"、无按类型过滤 |
| **按地址反查变量**（谁占了 0x8001ABCD） | **无** | 菜单/命令全枚举均无 | 只能 Ctrl+F 搜字面量；十进制写法、`EcuAddressText` 别名搜不到 |
| 看一个变量的类型/长度/地址/换算/限值/单位/权限 | **无** | 树行文本只有 `MEASUREMENT <name>` | 全部要去 35,843 行原文里人肉读 |
| **raw↔physical 换算关系显示** | **无** | App 不引用 `A2lEditor.Core.Layout`（grep 0 命中） | Core 已实现双向换算与字节解码，GUI 一个都没露——标定用户的第一问题在 GUI 里无解 |
| 改默认值 / 改 min-max / 改换算系数 | 无编辑器 | — | 只能手打原文 |
| 改一个变量的地址 | 仅批量 | `Tools > Apply MAP`（`VM:201-272`） | 没有"给这个变量敲一个新地址" |
| 只读/访问权限提示 | **无** | `IsReadOnly`/`CalAccessKind`/`A2lUserRights` 已入模但不显示、不拦截编辑 | 手改一个 READONLY 的块没有任何警告 |
| 两文件 diff | 有 | `Tools > Diff Files` | 产物是**一个只读 TextBox**（`DiffReportDialog.xaml:29`）：不能跳到差异行、不能过滤、不能折叠、只能 Copy；且必须先存盘才能比（只接两个磁盘路径） |
| 合并逐条勾选 | 有 | diff 窗右下角 `Save Merged…` | 模板不显示 `Module` 字段（`MergeConflictDialog.xaml:44-53`）→ 跨模块同名条目看起来一模一样，而勾选键恰恰按模块命名 |
| 三路合并 GUI | **无** | 只有 CLI | README:51 自认，属实 |
| 重新从磁盘加载 / 外部改动提示 | **无** | `AppCommands` 全枚举 8 个，无 Revert | INCA 改了文件你既看不见也回不去 |
| 备份 / 原子写 / "已备份"提示 | **无**（GUI） | — | 只有 CLI `--backup` |
| 编码显示（当前是 GB18030 还是 UTF-8） | **无** | 状态栏只有 `StatusMessage` + `●` | 检测做了、转码也发生了，但用户界面上没有任何一处说 |

### 5.2 使用层的硬伤（都 [已核]）

1. **`File > New` 和 `Open` 不检查未保存改动**（`MainWindow.xaml.cs:191` → `VM:148-159`；只有窗口 `Closing` 会问）。更糟：New 之后 `A2lTextEditor.xaml.cs:52-53` 显式 `UndoStack.ClearAll()` → 手改的 200 行连 Ctrl+Z 都救不回来。
2. **语法一错整棵树无声消失**：`MainWindow.xaml.cs:83-86` 先 `Items.Clear()`，解析 Value 为 null 就 `return`，且这次 `result.Errors` 被丢掉、不进错误列表——用户看到的是"树没了，也没报错"。
3. **F5 校验会盖掉语法诊断**：`VM:309-311` 用同一个集合 `SetParseErrors`，CLI 是 `result.Errors.Concat(validation)`，两个入口口径相反；界面没有任何字样说明现在这份列表是"校验结果"。且 `A2lValidator` 若干条目行号为 0/1，双击跳不动（`ErrorListPanel.xaml.cs:57` 要求 `Line > 0`）。
4. **Apply MAP 之后无法复核**：确认框只给 Matched/Missing/Extra 三个数，`result.AppliedUpdates`（对象名 + 新地址 + 行区间）与 skipped 名单在 GUI 里被整个丢掉，状态栏只剩 `"{n} updated, {m} skipped"`。**而且 Missing/Extra 的口径是错的**：`MapAlignmentService.cs:20-30,41-59` 只看 `module.Measurements`，真机 1,377 个 CHARACTERISTIC 既不参与覆盖统计、也永不被回填地址（实验 1 里那句 "354 extra / 6 missing" 就只数了 MEASUREMENT）。
5. **存盘失败的话术不可行动**：`VM:74-76` 把全部错误拼成 `"Parse failed:\n" + 每条 message`（**没有行号**，而 Open 路径有 `L{e.Line}`），300 条错误一个 MessageBox；SaveGuard 拒绝时贴的是 "emitted output does not match the model"——对标定用户是一句内部话。
6. **UI 线程上的整文档重复解析**：树每 200 ms 静默后同步 `ParseText`（`MainWindow.xaml.cs:85`）；Save 走 1 次解析 + SaveGuard 的 emit + 再解析 + 两遍指纹（含多组 `OrderBy`），全在 UI 线程；diff 对话框双解析也是同步（`DiffReportDialog.xaml.cs:75-76`，明明有 `LoadFromFileAsync` 不用）。真机计时 [实测]：1.5 MB 全文件解析+校验 0.244 s、两份 0.68 MB 真机文件 diff 0.200 s（含 dotnet 启动）——性能本身不是灾难，问题是这些数字没有任何测试钉住、且这些同步解析发生在 UI 线程，而 `App_merge_INCA.a2l` **从未出现在任何 App 测试里**（`grep App_merge_INCA tests/A2lEditor.App.Tests` 0 命中），这些路径的耗时与稳定性没被钉过。
7. 打开非 A2L 文件：得到几百行"解析失败"而不是"这不是 A2L 文件"，同时旧文档还留在编辑器里、错误列表已被新文件的垃圾填满。
8. 拖放任何文件都显示可放置蓝框，松手后非 `.a2l` 静默无事发生（`MainWindow.xaml.cs:169-172`）。

### 5.3 一处为子代理翻案的更正

子系统深读曾断言"13 处 `InputGestureText` 只是贴纸，全 App 无 `InputBindings` ⇒ F5/F8/Ctrl+F 按了没反应"。**这条不成立**：`MainWindow.xaml:12-33` 把 `ApplicationCommands.Find`、`AppCommands.ValidateFile`（F5）、`FormatFile`（F8）、`ResetZoom`（Ctrl+D0）都注册进了 `Window.CommandBindings`，而 `AppCommands.cs:7-17` 在 `RoutedUICommand` 上带了 `InputGestureCollection`——WPF 对绑定在 CommandBindings 上的 RoutedUICommand 会自动应用其 InputGestures。快捷键是好的，别照着这条去改。

## 6. 汇总分级

| 级别 | 计数 | 条目 |
|---|---|---|
| **阻断（交付即出事）** | 4 | 实验 1 编码转码 + 0 更新仍写盘；实验 3/4 diff 假"零差异"+exit 0；非原子写无备份（§3.2-4）；map 回填只覆盖 MEASUREMENT 却报"Coverage"（§5.2-4） |
| **高** | 8 | SaveGuard 接线错位（§3.1）；merge 重名模块崩（实验 5）；Excel 往返断链 + 类型塌缩（实验 2）；GUI 静默丢未保存改动；校验能力劈成两半（§3.2-9）；解码链/多模块硬崩（§3.2-5,6）；diff/merge/validator 测试 0 真解析（§4-1）；CI 从未跑过当前代码 + 覆盖门 fail-open（§3.2-8） |
| **中** | 12 | 块类型知识散布 9 处；emit 决策分散布尔；唯一编辑入口只有 MEASUREMENT；外部并发修改不可见；语义 emit 丢 49 行列注释/平空白/重排块序；`A2lAxisPts.MaxDiff` 未建模（latent，见 §7）；UI 线程同步解析；F5 覆盖语法诊断；Apply MAP 后无清单；错误话术不可行动；测试动真实 `%APPDATA%`；无真实多样本语料/无 fuzz |
| **低** | 6+ | README/文档四处漂移（499→552、107→109、0.1.0→0.1.1、Format 菜单第 29 行自相矛盾）；死代码与失效配置；`IdenticalConversion` 覆盖 0%（真机 0 次出现）；颜色硬编码 light theme；`MapCoverageReport` 之类 DTO 测试 |

## 7. 我复核后**降级/撤回**的三条（别去追）

1. ~~"AXIS_PTS 的 MaxDiff 被吃掉，语义 emit 后轴全错"~~ → **降级为中-潜在**。[已核] 未编辑的 AXIS_PTS 走 `TryWriteSourceText` 整块原文，MaxDiff 存活；只有 `SourceText` 被清掉才走语义 emit，而清 `SourceText` 的入口只有 `WithEditedAddress`（只挂在 MEASUREMENT）。所以这是一个**给下一个编辑功能准备的坑**：谁先给 AXIS_PTS/CHARACTERISTIC 加编辑入口、谁就当场丢一个位置项，且 `SaveGuard.Fingerprint`（`:74-109`）里没有 AXIS_PTS 段，守卫结构性看不见。补法：建 `MaxDiff` 字段（CHARACTERISTIC 已有，`A2lCharacteristic.cs:24`），并把 AXIS_PTS 段加进指纹。
2. ~~"diff 把值截到 120 字符导致假 Unchanged"~~ → **撤回该因果**。[实测] 150 字符的 LongIdentifier 只改尾部仍然报出 Modified；`AddIfChanged` 比的是原值，`Fmt/Truncate` 只用于显示。假 Unchanged 是真的，但机制是 §2 实验 3/4 里那个"record 说不等 → 字段比对器 0 条 → 降级 Unchanged"。
   **二轮更正**：机制判断对，但"截断不参与判定"这条只在标量字段成立——`FormatUnknownBlocks`/`CompareMemorySegment` 的 IF_DATA 与 `FormatAxisDescr` 都把 `Truncate` 后的串当比较依据，长内容 120 字符以后的改动照样隐身（二轮已改为"全文判定 + 截断只显示"）。
3. ~~"F5/Ctrl+F 是贴纸"~~ → 见 §5.3，撤回。
   **本条撤回是错的，更正如下（2026-09-27 二轮复核）**：[实测] 全仓 `grep -rn "InputBindings\|KeyBinding\|AddBinding" src/` = 0 命中，`MainWindow.xaml:12-34` 只有 `Window.CommandBindings`。WPF 里 `CommandBinding` 只负责"命令被触发后怎么执行"，把按键映射到命令必须有 `InputBindings`——`RoutedUICommand.InputGestures` 不参与输入路由。所以 `AppCommands.ValidateFile`(F5) / `FormatFile`(F8) / `ResetZoom`(Ctrl+D0) 三个自定义命令的按键**确实无效**，而菜单还写着 `InputGestureText`（`MainWindow.xaml:67,72,78,79`）。Ctrl+C/V/Z 那几条靠 AvalonEdit 自带的键绑定存活，`Ctrl+F` 只在编辑器有焦点且 `SearchPanel.Install`（`A2lTextEditor.xaml.cs:39`）生效时可用。补法：给 `MainWindow` 加 `<Window.InputBindings>`，并补一条断言"每个 InputGestureText 都有对应 KeyBinding"的测试。

## 8. 建设性收口（按"再往上盖"排序，不含砍功能）

| 序 | 做什么 | 防住什么 / 换来什么 | 成本 |
|---|---|---|---|
| P0-1 | 写盘改 temp + `File.Replace`，GUI 默认留 `.bak`（保留最近 1 份），并在状态栏显示"源编码 → 写出编码"，两者不同时给显式确认 | 毁档路径；实验 1 的静默转码 | 小 |
| P0-2 | `ResolveEncoding` 认 gb18030/Big5 等 CodePages 编码原样写回；`map update` 在 `UpdatedCount==0` 时不写盘、退出码 1 并说明原因 | 中文样本的字节保真；"0 更新也算成功" | 小 |
| P0-3 | `ModuleDiff` 补 MEMORY_SEGMENT / unknown-block / IF_DATA 三路；`CompareCharacteristic` 入比 AxisDescrs/MatrixDim/Format/ExtLimits/CalAccess/BodyTail；把实验 3/4 钉成回归 | 假"零差异"；也正卡在你 09-24 那份多源体检 spec 的必经路上 | 中 |
| P0-4 | 把 SaveGuard 移到"语义 emit / 行补丁 / 补丁器"三条路径的落盘点上（emit 前一次指纹），GUI Save 那条恒等调用改成只比对"编辑器文本 vs 磁盘指纹" | 让唯一的重排保险真正工作，并第一次具备"外部改动检测" | 中 |
| P1-1 | 块类型清单表化（一张表产出：解析分派 + 指纹字段 + diff 参与 + Excel 列映射），9 个散布点改为消费该表 | 加块类型只改一处；实验 2 那类"导出写出的名字导入不认"由同一张表消掉 | 中 |
| P1-2 | GUI 加**属性/详情面板**：选中树行 → 显示类型、DataType、地址（逻辑+物理，走 `XcpAddressMap.TryTranslate`）、换算公式与 raw↔physical 双向数（`Layout/ValueContract`）、限值/单位/权限、所属 GROUP | 把已经写完的解码链变成你每天用得上的东西；这是 §5 里所有"无"的共同解 | 中-大 |
| P1-3 | 反向索引入口：按地址/按单位/按 conversion 名查对象（`ContractSet.FragmentsAtAddress` 与 `AcquisitionPlan` 索引已有） | "这个地址是谁的" | 小-中 |
| P1-4 | diff 结果可跳转 + 过滤 + 落 CSV/JSON（顺手给 `diff compare`/`map validate` 补 `--json`） | 报告从"一坨文本"变成可核对清单 | 中 |
| P1-5 | Apply MAP 后给逐条清单（对象名 + 旧地址 + 新地址 + 行号），CHARACTERISTIC/AXIS_PTS 纳入回填与覆盖率口径 | "这次到底改了哪些变量的地址" | 中 |
| P2 | 真实语料 20–50 份 + 非交互 fuzz（未闭合字符串/0 字节/孤立 `/end`/50 MB）+ 计时上限用例 + XAML 绑定守卫 + 测试用 temp `%APPDATA%` 隔离 | 让覆盖率数字变成可信数字；防住整类而非单个实例 | 中 |

## 9. 人话版

这个工具**读**真机 A2L 的本事是靠谱的（1.5 MB 合并文件零错误解析，未编辑的块一个字节都不动），**存**的本事里有一处会让你吃亏：中文 GB18030 文件哪怕你什么都没改，Ctrl+S 或一次空跑 `map update` 都会把整个文件换成 UTF-8 并重写一遍，工具不吭声；写文件也不是"先写草稿再替换"，中途断电就剩半截。

最要命的是 diff：两份 A2L 只要差异落在地址段（MEMORY_SEGMENT）、XCP/CANape 的 IF_DATA、或者曲线/MAP 内嵌轴换算上，它就报"两份文件一模一样"并且告诉脚本"没差异，过"。你想上的那套多源体检正好要靠它，所以第 3/4 条那两个回归必须先钉住。

界面今天是一本"带语法高亮的原文书"：能找名字、能跳行、能批量灌地址，但看不到任何一个变量的类型/地址/换算/单位/限值，也不能改它们——Core 里其实已经把 raw↔physical 双向换算、字节解码、XCP 采集可行性都算好了，只是 GUI 一次都没调用。把详情面板接上，是这轮里最能立刻改变你日常体验的一件事。

测试 552 个全绿、数字都是真的，但 diff/merge/校验的测试**没有一个是从真实 A2L 文件解析出来的**，全在用手搓内存对象比对自己，所以上面那几个假阴性全都"绿着"。覆盖率的 80% 也只门在 Core 一个项目上，GUI/CLI/Excel 三个项目 3,299 行（占源码 24%）没有任何门。

---

## 10. 同日第二方复核附记（2026-09-27）

- 复核方式：独立会话。①六个实验用同一 CLI 产物、同一夹具目录（`.tmp/a2lrev/`）全部复跑；②全部 [已核]/[转述] 断言分 5 路并行逐条对码；③全量测试重跑；④覆盖率聚合/类级/提交数独立重算。
- **总评：报告成立，可按 §8 优先级直接动工。** 实验复现零偏差；[已核] 断言 30+ 条全部属实（行号偏差 ≤3 行）；[转述] 断言仅 1 条被推翻（10.2-1）；实验 3 的根因表述需一处机制修正（10.2-2），结论与修法不变。

### 10.1 实验复跑记录 [实测]

| 实验 | 复跑结果 |
|---|---|
| 1 | `Updated 0 fields`、exit 0；src_gb utf8-strict **FAIL** / gb18030-strict OK，产物反之；首差异字节 **5242**；684,796→700,945 字节；与报告当日产物逐字节一致 |
| 2 | 导出 965 MEAS / 1377 CHAR exit 0 → `Unknown data type 'BOOLEAN' at Excel row 1014` exit 2、无产物文件 |
| 3 | `All blocks unchanged.` exit 0 |
| 4 | diff 0 差异 exit 0；merge dry-run `Applied: 0 changes` |
| 5 | diff `[MODULE] Dup#1 Modified`（exit 1）；merge `An item with the same key has already been added. Key: Dup` exit 2 |
| 6 | 基线 16,693 行 / 1,326 /begin / 11,414 注释行 / 1,319 空行 / 354-904-8-45-3 / 1,260 @ECU_Address@ → 产物 15,334 / 1,326 / 11,365（-49）/ **2** / 块数全同 / 1,260；`validate` exit 0 |
| 全量测试 | **552/552 全绿 0 skip**（Core 430 / App 80 / Cli 22 / Excel 14 / Integration 6，Debug 重跑） |

### 10.2 修正与撤回（不动摇主结论）

1. **[推翻] §3.2-9 "CompuFormula.IsDegenerate 已实现却无人调用"**：实有 3 处调用——`CompuFormula.RatFunc/InverseRatFunc` 内部（`CompuConversion.cs:207,220`）+ 解析期把退化 RAT_FUNC 转 `UnsupportedConversion` 并报 Error（`Asap131Parser.cs:940`）。该条本是 [转述]，撤回。
2. **[修正] 实验 3 根因机制**：MEMORY_SEGMENT / IF_DATA / unknown block 报零差异**不是**走"record 说不等 → 比对器 0 条 → 降级 Unchanged"那条路（该路径只在 record 已经不等时触发）；这三类是**根本不比**——`ModuleDiff` 无对应字段、`CompareModuleBlocks`（`A2lDiffService.cs:211-279`）不触碰 `MemorySegments/UnknownBlocks/IfDataXcp`。净效果与报告一致，P0-3 修法不变。内嵌 AXIS_DESCR 的假阴性才走降级路径（实验 4）。
3. **[修正] §3.2-7**：`*ByIndex` 废弃方法是 **4** 个（`AllBlocksAddedByIndex` / `AllBlocksRemovedByIndex` / `CompareBlockCollectionByIndex` / `MergeBlocksByIndex`），非 2 个。
4. **[修正] §4-1**：是 Core.Tests **一个**工程里的 Diff/Merge/Validation 三个目录 0 命中（追加 grep `Asap131Parser|.a2l` 同样 0），不是"三个测试工程"。Core.Tests 其它目录确实用了真机样本（`App_merge_INCA` 命中 8 个文件，含 SampleFiles.cs），但 diff/merge/validation 三个目录仍全部手搓对象——结论不变；§5.2-6 "从未出现在任何 App 测试里"亦属实（App.Tests 0 命中）。
5. **[修正] §4-6**：Verify.Xunit 只被 **1** 个 csproj 引用（Core.Tests 28.0.0），非 3 个；非法输入类用例实测约 **39** 个（报告 24 偏保守）；CRLF 并非全无（`LinePatchEmitterTests.cs:22`）但确无 CRLF-only 文件用例；其余（FsCheck 0 引用、`new Random` 0 处、0 个 `.verified.*`、未闭合字符串/0 字节/孤立 /end/二进制/大文件全无）属实。
6. **[修正] §4-8**：`Path.GetTempFileName()` **23** 处（非 24）；"仅 1 处清理"不属实（File.Delete 清理约 28 处）；真问题是 9 处 `GetTempFileName()+".a2l/.xlsx"` 后缀式用法只删副本，0 字节 .tmp 永久残留 %TEMP%（`MergeCommandTests.cs:154` 注释自证知道此坑）。其余（CliValidateTests 两处 `WaitForExit` 无超时、StaRunner `Join` 无超时）属实。
7. **[修正] §4-5**：`BeGreaterThanOrEqualTo(1)` 字面在 `A2lDocumentWriterTests.cs:103`（合成单模块文档），BmsModelParserVerifyTests 的弱断言实际形态是 `NotBeEmpty` + 首元素名相等——自证（首次 parse 结果当期望值）问题属实。
8. **[修正] §3.1 写盘路径表**：GUI Format（VM:294）**不落盘**，只把 emit 结果写回编辑器缓冲 `RawText`，等下次 Save 才落盘（那次 Save 过 SaveGuard）——应把它从"写盘路径"挪到"下次 Save 的前置"。
9. **[微修] 行号/方位**：SaveAs 写盘在 VM:187（:177 是 SaveGuard.Verify）；哨兵兜底自述在 Writer:687-689、门禁代码在 744-753；拖放静默丢弃在 `MainWindow.xaml.cs:162-163`（:169-172 是拖拽效果判定）；"Save Merged…" 在底栏**左**侧（右下角是 Close）；A2lValidator 是 7 处 `errors.Add` 可归 6 组规则。
10. **[微修] §3.2-3**：`grep WithEdited` 命中 6 行/3 文件（4 行是注释），真正的编辑入口成员只有 `A2lMeasurement.cs:35` 一处——实质结论成立。

### 10.3 复核新增发现（报告未提）

| # | 级别 | 发现 | 证据 |
|---|---|---|---|
| 1 | 高 | **两路 merge 丢弃文档级 UnknownBlocks**：mergedDoc 构造不传 UnknownBlocks → 含未建模 PROJECT 级块（IF_DATA 变体等）的文件经 merge 落盘后这些块消失（writer 依赖它输出）；模块级靠 baseline 继承，modified 侧 unknown 改动静默丢。三路合并保留 ours，但 theirs 的 unknown 新增/修改不产生任何冲突。建议并入 P0-3 | A2lMergeService.cs:79-85,340,366-379；A2lDocumentWriter.cs:87 |
| 2 | 高 | **解析端数据类型静默塌缩**：`ParseDataType` 对未知类型（含 ASAP2 合法 **BOOLEAN**）`_ => UBYTE` 且恒 return true、零警告 → 真机 BOOLEAN 测量量 load→save 即被改写为 UBYTE，**不经 Excel 也发生**。实验 2 只是这条更广保真漏洞的一个出口 | Asap131Parser.cs:1539-1557 |
| 3 | 中 | 三路合并产物丢源编码/BOM：二路显式继承 baseline 编码（:85），三路（:338-341）没有等价 with → threeway 落盘 UTF-16/带 BOM 源被降级 UTF-8 | A2lMergeService.cs:85 vs 338-341 |
| 4 | 中 | Excel 导入端：给 CHARACTERISTIC 造的 RECORD_LAYOUT 无视 D 列实际类型（:191 硬编码收集 UBYTE），`Scalar_<dtype>` 引用可悬空且 validator 不查 RECORD_LAYOUT 引用；构造 CHARACTERISTIC 时 Conversion 传 null（:80-82）→ E 列生成的 COMPU_METHOD 存根成孤儿。README v0.21 Batch B"CHARACTERISTIC 的 DataType/Conversion 不再丢失 + 非法输入行级报错"两条声明被实验 2 与本条双重证伪 | A2lSkeletonService.cs:71-72,80-82,94-101,191 |
| 5 | 中 | 脏文档闸门还有第 3/4 个洞：拖放与 Recent Files 菜单都不问未保存改动，只有窗口 Closing 会问 | MainWindow.xaml.cs:159-166；MainWindowViewModel.cs:112-131 |
| 6 | 中 | MODULE 的 Comment 字段不入 diff 也不入 merge：模块注释改动报 Unchanged、两路 merge 直接丢弃 | A2lDiffService.cs:211-279；A2lMergeService.cs:155-168；A2lModule.cs:6 |
| 7 | 低 | `map update --backup` + `--output` 指向他处时备份 flag 被静默忽略（只在原地写回时备份） | MapUpdateCommand.cs:93-94 |
| 8 | 低 | SaveGuard 指纹只有 CM/RL/MEMORY_SEGMENT 三个集合计数，无 AXIS_PTS/GROUP/AXIS_DESCR——"emitter 丢集合末尾一个块"类缺陷不设防（对 P0-4 移线后的 emit 缝是真实盲区） | SaveGuard.cs:85-88,167-174 |
| 9 | 低 | CI 用 .NET 10 SDK 构建 net8.0 解决方案无锁定；Release 测试阶段（--no-build）内嵌 CliValidateTests 的 Debug 重建 | ci.yml:31-34,46；CliValidateTests.cs:74 |
| 10 | 低 | Apply MAP / Format 整体替换 RawText → 光标与滚动位置跳回文件头（AppliedUpdates 里现成有 SourceLines 可定位却不用） | MainWindowViewModel.cs:260,295；A2lTextEditor.xaml.cs:49-50 |
| 11 | 低 | 工具栏 Save 恒可点、无文件时静默无效（RelayCommand 无 canExecute），菜单 Save 却有 IsDirty 门控——同一动作两个入口行为不一致 | MainWindowViewModel.cs:67-69；MainWindow.xaml.cs:55-56,199-200 |
| 12 | 低 | 测试残留：9 处 `GetTempFileName()+".a2l/.xlsx"` 用法在 %TEMP% 永久残留 0 字节 .tmp | SkeletonCommandTests.cs:14 等 |

### 10.4 其余核验结果

- 覆盖率聚合 **85.54 / 70.81**（hook-core 报告根节点逐位一致）；类级 **22** 个线率<80%、**19** 个分支<70%（独立重算逐位一致；A2lDocumentWriter 77.4/67.7/cx491、A2lDiffService 56.6/61.9/cx216、A2lDocumentSerializer 82.2/54.5/cx734 与 09-23 hook-core 报告逐位一致）；App 25.64/20.71、Cli 35.66/25.15、Excel 2.28/1.45 三份 09-23 报告均在 TestResults 下找到。注意类级数字跨 run 有波动（writer 另一 run 78.5/69.0/cx479）。
- 提交 **200** 条、fix 类 **64** 条；README 四处漂移全部坐实（499@:55/:84、N=107@:57/:123 vs 守卫 `Be(109)`@PublicSurfaceGuardTests.cs:164、包 0.1.0@:116 vs csproj 0.1.1、CLI csproj 0.9.0）；ci.yml "NO remote" 注释在 :5；src 行数 10,342/1,997/975/327、五测试工程行数逐位一致。
- 关键 [已核] 复确认：SaveGuard 全仓仅 VM:83/:177 两处调用；`"MEASUREMENT"` 恰好 9 文件；`HasSemanticEdits` 置位点恰 4 处（VM:294、Merge:82、Merge:340、MapAlignment:68）且 record 位参无不变量；`ToDictionary(m=>m.Name)`@Merge:46-47；`GetLastWriteTime` 与 temp+rename 全仓 0 命中；`CollectCrossChecks` 生产代码 0 调用（6 测试文件 11 次）；AcquisitionPlan 多模块撞键抛异常（:63-68）、ContractSet 首胜（:33-37）；解码链六词 × App/Cli/Excel grep 全 0。
- [转述] 断言其余全部属实，含：diff/merge 测试"同一对象当两侧"2 处（A2lDiffServiceTests.cs:23、A2lMergeServiceTests.cs:25）、MainWindowViewModelTests 25 处 1 参构造会清真实 `%APPDATA%\a2l-editor\recent.json`（RecentFilesStoreTests 有 temp 隔离对照组）、Layout 采集计划多模块硬崩。
- ~~§5.3 的翻案正确：F5/F8/Ctrl+F/Ctrl+D0 经 CommandBindings + InputGestureCollection 真实生效~~ → **二轮推翻**：全仓 `InputBindings|KeyBinding|AddBinding` 0 命中，`CommandBinding` 不产生键绑定，自定义命令的 F5/F8/Ctrl+D0 无效（详见 §7-3 的更正段）。当初支持翻案的证据只到"命令有 Executed 处理器 + 菜单能点"，没验证按键这条路——是我不该把"没测到不工作"当成"工作"。

## 11. 二轮实施记录（2026-09-27 同日，四步收口 + 复核证据）

基线：全量 **682 绿 / 0 红**（494 Core + 132 App + 35 Cli + 15 Excel + 6 Integration），Core 覆盖率 **87.38% 线 / 72.84% 分支**（门槛 80/70）。

| 承诺 | 落地 | 证据 |
|---|---|---|
| ① 重名键贯通 merge/跳转 | `MergeBlocks` 与两路三路合并都按 `(名字, 出现序)` 的 DisplayKey 配对；勾选键前缀改用 `modDiff.ModuleName`；`DiffEntryBuilder.ResolveLine` 拆 `#N` 后缀按出现序取数 | [实测] 两个同名 MEASUREMENT 改第二个 → `[UPD] MEASUREMENT V#1`，0x9999 落进产物（此前 `Applied: 0`、exit 0）；两个同型未知块 → `FUNCTION#1` 生效；`DuplicateKeyMergeTests` 6 条（含三路"同名第二个不许消失"） |
| ② diff 假阴性做成"结构上不可能" | `CompareBlockCollection` 加反射兜底（簿记字段以外任何属性不同都必进 Modified）；补齐 MEASUREMENT/AXIS_PTS/AXIS_DESCR 字段；截断只留给显示（`AddIfChangedFullText`） | [实测] 原三个 exit 0 的样本（MEASUREMENT 只差 FORMAT / AXIS_PTS 只差 MAX_DIFF / AXIS_DESCR 只差 EXTENDED_LIMITS）现在全部 `1 Modified` + exit 1；`FieldBlindnessTests` 6 条含"块内注释算变更、只有行号不算"两头 |
| ③ 数据类型/布局名不许被改写 | `A2lMeasurement.RawDataType` 原文槽（解析→模型→emit→指纹→diff 全链）；Excel D 列在 CHARACTERISTIC 行按 RECORD_LAYOUT 后缀透传，存根布局按真名生成 | [实测] `A_UINT` 经 `map update --no-dry-run` 后仍是 `A_UINT`（此前变 UBYTE）；`Scalar_LONG` 导出→导入仍是 `Scalar_LONG` 且生成同名 RECORD_LAYOUT；`RawDataTypeTests` 5 条 + Excel 1 条 |
| ④ 守卫补到"出文本点" | `A2lDocumentWriter.EmitGuarded`；GUI `Format` 与 Apply MAP 全量回退改走它，拒绝时不动缓冲区 | 单测：坏发射器 → `SaveGuardRefusedException` + 差异行；好发射器 → 与 `EmitToString` 逐字相同 |
| ⑤⑥ 零碎但会咬人 | 原子写 temp 名唯一化（Guid 后缀）；GUI 落盘后回写源编码/BOM 状态 | [实测] 预置 `x.a2l.tmp`（内容 "IMPORTANT DATA"）保存后仍在（此前被吃掉）；[读码] 转码确认不再每次 Ctrl+S 重弹——GUI 未跑起来验证，只核到 `AdoptWrittenEncoding` 在 Save/SaveAs 两条落盘成功后回写 `_sourceEncodingWebName` |

**本轮仍未动**（下次要接的）：`Addressing/Legacy` 零改动——GNU ld 文本 map 的符号名带 `main.o(.text.foo)` 包装，与 A2L 对象名对不上，实测覆盖率 0%（标定主用例）；`MapFormatDetector` 的 HighTech 判据先于 GCC 判据；键盘缺 `InputBindings`（§7-3 更正）；`A2lValidator` 仍 7 条规则；GUI Save/Format/ApplyMap 全在 UI 线程同步跑（1.5 MB 实测 merge 写盘含守卫 461 ms，13 MB 级要另测）。
