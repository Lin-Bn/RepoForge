# 已知缺陷清单

基线：**2026-12-13**，`develop` 分支，提交 `5e99a91` **+ 本批未提交的工作区修复**（11 个 `.cs` 修改、2 个新测试文件，以及 `Docs/` 与 `readme.md`）。

文中位置写成 `文件:行号`，代码改动后会漂移，请以符号名称为准。

分级口径：

- **P0**：会静默做错事或丢数据，用户从界面上看不出来。
- **P1**：会长时间挂住、或让用户配置静默失效，需要人工绕过。
- **P2**：一致性、卡顿、易用性问题，能用但不舒服。

---

## 本批已修复（2026-12-13）

以下 8 项已在工作区落地并通过测试（290 → 317，构建 0 警告 0 错误）。**不要再把它们当作未解决缺陷**；表里同时写明修复后仍然成立的口径。

| # | 项 | 修复落点（文件:行号） | 现在的行为 / 口径 |
| --- | --- | --- | --- |
| F1 | 构建后脚本现在会执行 | `RepoForge/ViewModels/MainViewModel.cs:360`（`scriptProjects`）、`:566-572`（`ScriptProjectsFor` 纯函数）、`:477-485`（用 `scriptProjects` 建 Scripts 阶段）、`:439`（`buildContext` 补 `OnProjectStatus = ApplyBuildStatus`）、`:574-584`（`ApplyBuildStatus`）、`:487-488`（运行时打印将执行脚本的项目）<br>回归：`RepoForge.Tests/RobustnessTests.cs:52-96` | 既构建又配了 `RunAfterBuild` 脚本的项目，现在也会进入 Scripts 阶段；脚本结果经 `OnProjectStatus` 回写 `ProjectItem.BuildStatus`，收尾统计不再恒为 0。<br>**口径**：Scripts 阶段统一排在**所有**构建波次之后（`:477`），所以是"全部编译完再跑脚本"，不是"每个项目编译完立刻跑"；任一构建阶段失败时该阶段会被跳过（阶段失败语义，`PipelineExecutor.cs:65-76`）。 |
| F2 | 版本写盘不再"伪成功" | `RepoForge/Services/VersionService.cs:117-122`（`ApplyVersion` 无标记时抛 `InvalidOperationException`）、`:128-155`（新增 `TryApplyVersion`）、`:202-222`（`SaveVersion` 写后回读校验）、`:86-107`（新增 `TryParseVersion`）<br>`Plugins/Version/VersionReadNode.cs:35-42`（解析不到版本直接失败，不再用 0.0.0 当哨兵）<br>`Plugins/Version/VersionBumpNode.cs:28-35`（改用可空元组，0.0.0 可正常递增）<br>回归：`RepoForge.Tests/VersionServiceTests.cs:48-123` | 模板里三种标记（`return "x.y.z"` / `{{ 'x.y.z' }}` / `{{ version }}`）都不存在时：`ApplyVersion` 抛异常，`SaveVersion` **不写盘**（测试断言文件保持原样），节点与版本页输出 ✘ 而不是 ✔；写成功后还会回读比对内容。 |
| F3 | 版本链打通（Read → Bump → Save） | `RepoForge/Models/Pipeline/NodeConfigs.cs:207-213`（新增 `VersionSaveNodeConfig.VersionInputKey`）、`:230`（`Clone` 带上该字段）<br>`Plugins/Version/VersionSaveNodeType.cs:66-73`（属性面板新增 "Version Key"）、`:139`（传给节点）<br>`Plugins/Version/VersionNode.cs:18-19`、`:47-59`、`:83-95`（上下文值优先于手填三件套）<br>回归：`VersionServiceTests.cs:175-208`（端到端）、`:211-227`（key 缺失时失败且不写盘） | `VersionSave` 节点填了 `VersionInputKey` 后，会从 `PipelineContext` 取 `(Major, Minor, Patch)` 写盘，`BumpedVersion` 不再是"写进去没人读"。<br>**口径**：不填 key 时仍走面板里的 `Major/Minor/Patch`（`null` = 沿用文件当前值）。 |
| F4 | 编辑器不再把模板原地渲染成死文件（节点侧） | `Plugins/Version/VersionSaveNodeType.cs:148-192`（新增 `BuildRepoFromConfig`）、`:129`（`ResolveRepo` 失败时回退）、`:168`（无模板配置时退回单文件原地写）<br>回归：`VersionServiceTests.cs:231-257` | 仓库根存在 `.repoforge-template.json` 时，按"模板只读 + 写入输出文件"处理，`.j2` 模板保持不变；没有该配置时仍退回单文件原地写。<br>**注意**：这一条只覆盖 `VersionSave` **节点**路径；项目管理对话框里的模板编辑见 **F8**。 |
| F5 | Git 非交互 + 写操作超时 | `RepoForge/Services/GitService.cs:14`（`DefaultWriteTimeoutSeconds = 300`）、`:130-136`（`ApplyNonInteractiveEnvironment`：`GIT_TERMINAL_PROMPT=0` / `GCM_INTERACTIVE=never` / `GIT_PAGER=cat` / `GIT_OPTIONAL_LOCKS=0`）、`:138-160`（`RunGitAsync` 增加 `timeoutSeconds` 与链接取消）、`:175-178`（`WaitForExit()` 排空输出）、`:182-190`（超时/取消时 Kill 并给出明确输出）、`:77`/`:90`/`:98`/`:111`（commit/tag/push 默认 300s）<br>回归：`RobustnessTests.cs:100-111` | `commit` / `tag` / `push` 有 300s 超时，且不再可能停在凭据提示或分页器上；超时会结束整个进程树并打印 `timed out after 300s`。<br>**口径**：主窗口程序化的 `pull` / `fetch` 仍显式 `TimeoutSeconds = 0`（`MainViewModel.cs:662`、`:746`），见 **P2-5**；节点路径的 pull/fetch 超时由 `GitNode.cs:77-81` 自己实现。 |
| F6 | 数值参数约束生效 | `RepoForge/ViewModels/Pipeline/ParameterItemViewModel.cs:279`、`:281`（写入时调用）、`:298-310`（`ClampInt` / `ClampDouble` 按 `Def.MinValue/MaxValue` 夹紧）<br>回归：`RobustnessTests.cs:125-153`（-5 → 10、99999 → 3600、非数字 → 300） | `int` / `double` 参数在写回配置前按 `ParameterDef` 声明的范围夹紧；非数字输入先回退 `DefaultValue` 再夹紧。<br>**口径**：`Step` 仍然没有读者；`ParameterDef.MaxLength` / `Placeholder` / `KeyFieldName` / `ValueFieldName` 仍然没有读者（见"死代码"一节）。 |
| F7 | 持久化容错 | `RepoForge/Services/ProjectConfigService.cs:31-40`（构造可注入目录）、`:48-67`（读损坏 → 改名备份 + `LastError`）、`:69-70`、`:87-88`（`Save` / `SaveSettings` 返回 `bool`）、`:90-107`（临时文件 + 改名原子写）、`:109-122`（`TryBackupCorrupt`）<br>`RepoForge/ViewModels/MainViewModel.cs:845-846`（启动时提示）、`:949`、`:963`、`:967-972`（保存失败只提示一次）<br>回归：`RobustnessTests.cs:157-199` | `projects.json` 损坏时改名为 `projects.json.corrupt-<时间戳>` 并**以空项目列表启动**（不再抛到界面）；写入失败返回 `false` 并在输出面板提示一次，不会让属性 setter 里的保存把界面炸掉。<br>**口径**：`settings.json` 损坏仍静默回默认值（损坏的文件不会被备份，只是不加载）。 |
| F8 | 项目管理器的模板编辑不再无条件回写 | `RepoForge/ViewModels/ProjectManagerViewModel.cs:25-26`、`:85-99`（脏标记 + `LastError`）、`:174-190`（回填时抑制脏标记、只读一次）、`:217-243`（`SaveTemplateContent` 改返回 `bool`：无改动不写、不凭空创建空模板、写失败记录错误）、`:491-512`（`SaveProfiles` 汇总各仓库错误）<br>`RepoForge/ViewModels/MainViewModel.cs:284`（把保存错误输出到面板）<br>回归：`RobustnessTests.cs:211-235` | 打开项目管理器点「确定」不再重写未改动的模板，也不会在仓库里创建空的 `CI/version.h.j2`；模板写失败不再被 `catch {}` 吞掉，而是在输出面板提示。<br>**口径**：仍以"打开对话框时读到的内容"为基准做脏判断，编辑期间被外部工具改动同一文件时的合并策略没有做。 |

---

## P0

当前没有已知 P0。原先唯一的 P0（项目管理器无条件回写模板、会凭空创建空模板）已在 **F8** 修复。

---

## P1

| # | 现象 | 证据（文件:行号） | 影响 | 建议修法 |
| --- | --- | --- | --- | --- |
| P1-1 | **`git commit` 不带 pathspec**：先 `git add <目标文件>`，再 `git commit -m`，因此暂存区里**其他**已暂存的文件会一起被提交。 | `RepoForge/Services/GitService.cs:113-124`（`add` → `diff --cached --quiet` → `commit -m`，没有 `--only` 或 pathspec）<br>`RepoForge/Plugins/Git/GitCommitNodeType.cs:86`（`FilePath` 留空时用仓库根，等价于提交全部改动） | 用户工作区里本来已 `git add` 的内容会被卷进"Bump version"这类提交，事后难以拆分。 | 改成 `git commit -m "<msg>" --only -- <path>`（或 `--pathspec-from-file`）；留空提交全部的那条路径显式用 `-a` 语义并提示。 |

---

## P2

| # | 现象 | 证据（文件:行号） | 影响 | 建议修法 |
| --- | --- | --- | --- | --- |
| P2-1 | 编辑器里所有阶段固定 `Sequential`，无法并行同层节点。 | `RepoForge/ViewModels/Pipeline/PipelineWindowViewModel.cs:176`（`new PipelineStage(name, nodes)` 不设 `ExecutionMode` / `MaxParallelism`，默认 `Sequential` / 4） | 画布上同层多个 Git 操作会一个接一个跑，比主窗口的并行慢。 | 在工具栏/阶段属性里暴露 `ExecutionMode`，或对 Git 类节点默认 `ParallelBounded`。 |
| P2-2 | 编辑器运行中**无法取消**。 | `PipelineWindowViewModel.cs:191-194`（局部 `using var cts`，没有任何地方 `Cancel()`） | 长任务在编辑器里只能等或强杀进程。 | CTS 提到字段，工具栏加 "Stop"。 |
| P2-3 | 运行历史在 UI 线程上同步读写文件：每记录一条都要读全量 + 写全量。 | `RepoForge/Services/RunHistoryService.cs:39-46`（`Append` = `Load()` + `Save()`）<br>`RepoForge/ViewModels/MainViewModel.cs:508`、`:1158-1172`（在 `await RunAsync` 之后的 UI 上下文里调用，写盘是同步的） | 历史超过几十条后每次运行结束有可感知停顿；写失败静默。 | 内存列表 + 防抖后台写。 |
| P2-4 | 分支下拉在 UI 线程上同步等待 git 子进程（死锁已规避，仍会卡顿）。 | `RepoForge/Services/GitService.cs:219-223`（`GetAwaiter().GetResult()`）<br>`RepoForge/Plugins/Git/GitNodeType.cs:153-183`（`GetOptions` 里调用，面板刷新在 UI 线程）<br>缓解措施见 `GitService.cs:172-174`（`ConfigureAwait(false)` 防止被阻塞的 UI 线程无法执行续体） | 大仓库 / 慢盘上选中 Git 节点会短暂卡住界面。 | 异步填充下拉，或把 `ListBranches` 移到 `Task.Run`。 |
| P2-5 | 主窗口程序化的 pull / fetch 仍**没有超时**（本批只给写操作加了默认超时）。 | `RepoForge/ViewModels/MainViewModel.cs:662`、`:746`（显式 `TimeoutSeconds = 0`，注释："程序化路径保持原有的「不超时」行为"）<br>`Plugins/Git/GitNode.cs:77-81`（`> 0` 才 `CancelAfter`） | 网络半断时 git 子进程可能一直不退；但现在已设置非交互环境（F5），不会因凭据提示永久挂起。 | 把主界面/设置里的超时值接进来，或至少默认给 300s。 |

---

## 设计层面的隐患

这一节不是 bug，是"下一步会绊住人"的结构问题。

### D1. `NodeConfig` 的 `[JsonDerivedType]` 是封闭白名单

`RepoForge/Models/Pipeline/NodeConfig.cs:5-13` 用 9 个 `[JsonDerivedType]` 声明了全部可反序列化的派生类型。后果：

- 新增节点类型必须改这个核心文件（与 `INodeType.cs:7` 注释里"新增节点类型无需改动宿主代码"的说法有出入）。
- 外部插件自定义的 `NodeConfig` 子类不在白名单里，其模板节点无法反序列化（**待复核**：未实测具体异常类型与消息）。
- 白名单同时充当判别符，`$type` 值一旦改名，旧模板全部失效。

建议：把判别符收敛到 `NodeTypeId`（节点类型自己声明配置类型），或动态注册多态选项；外部插件场景需要先做这一步。

### D2. `PipelineNodeKind` 按数字落盘

`PipelineNodeModel.Kind` 是枚举（`Models/Pipeline/PipelineNodeModel.cs:9-24`、`:58`），全仓没有注册 `JsonStringEnumConverter`，所以模板里存的是整数：`MSBuild=0, Git=1, GitPull=2, GitFetch=3, GitCommit=4, GitTag=5, GitPush=6, Script=7, VersionSave/Version=8, VersionRead=9, VersionBump=10`。

后果：在枚举中间插入值或重排，会让所有已存在的 `*.pipeline.json` 含义漂移，且**不会报错**——只是节点悄悄变成另一种类型。`AppSettings` 的 `StageExecutionMode` 同理（`Models/ProjectConfig.cs:18`、`:22`）。

建议：给枚举加 `[JsonConverter(typeof(JsonStringEnumConverter))]` 并写一次迁移（读数字 → 映射旧值 → 重写成字符串）；迁移完成前，新枚举值只能追加在末尾。

### D3. 两处组合根各自注册插件

`MainViewModel.cs:188-202` 与 `PipelineWindowViewModel.cs:52-61` 各自 `new PluginLoader()`、各自注册 4 个内置插件、各自 `new NodeTypeCatalog(...)`。后果：

- 插件状态、注册顺序、类型实例都不共享（同一个节点类型逻辑存在两份实例）。
- 任何"给主窗口加一个插件"的改动都要改两处，漏一处就只在一边生效。
- `NodeTypeCatalog` 是构造时快照，运行期注册/注销不会反映到工具箱。

建议：抽一个共享组合根，两个窗口共用同一份 `PluginLoader` 与 `NodeTypeCatalog`。

### D4. 编辑器不加载外部插件

`PipelineWindowViewModel`（`:52-61`）从不调用 `LoadFromDirectory`，而主窗口会（`MainViewModel.cs:198-200`）。后果：`plugins\` 下的外部节点类型在编辑器里是"未知节点类型"，载入含这类节点的模板时会被静默跳过（`PipelineWindowViewModel.cs:279-284`），重新保存后这些节点就消失了。

建议：修 D3 后自然消失；在此之前至少应在载入模板时给出显式警告。

### D5. 编辑器的 Summary 没有 XAML 绑定

`PipelineWindowViewModel` 声明了 `SummaryEntries`（`:25`）并实现了完整的 `IPipelineSummaryCallback`，但 `PipelineWindow.xaml` 只绑定了 `OutputLines`（`:131`），没有任何 TreeView；`OnStepStatus` 也是空实现（`PipelineWindowViewModel.cs:394`）。后果：编辑器运行时 Summary 树的数据结构被完整构造（含阶段/任务/步骤），却永远不显示——纯空转。

建议：把 `MainWindow.xaml:418` 那套 TreeView 复用到编辑器，或删掉这份实现，避免后续维护者误以为它在工作。

---

## 已确认的死代码 / 空转元数据

| 项 | 证据 | 说明 |
| --- | --- | --- |
| `PropertyValueType.KeyValuePairs` | `Models/Pipeline/PropertyDefs.cs:14-19` | 没有任何编辑器实现（面板会退化成单行文本框，而字典目标类型又不接受写回，用户输入被静默丢弃）；全仓**没有任何节点类型声明它**。代码注释自己也写了"要用它必须先实现编辑器"。 |
| `ParameterDef.Placeholder` / `MaxLength` | `PropertyDefs.cs:44-45` | 无赋值、无读取。 |
| `ParameterDef.Step` | `PropertyDefs.cs:50` | 被 3 个节点类型赋值（`MSBuildNodeType.cs:156-158`、`GitNodeType.cs:112-114`、`VersionSaveNodeType.cs:86-88`），但**从未被读取**（本批 F6 只让 `MinValue`/`MaxValue` 有了读者）。 |
| `ParameterDef.KeyFieldName` / `ValueFieldName` | `PropertyDefs.cs:65-66` | 无赋值、无读取（本是为 `KeyValuePairs` 预留的）。 |
| 两个空 `ICommand` | `ViewModels/Pipeline/PipelineCanvasViewModel.cs:189-190`（`DeleteSelectedNodeCommand`、`ClearCanvasCommand`） | 只有 `{ get; set; }` 自动属性，从未赋值，XAML 里也没有绑定。删除/清空实际走 code-behind：`Views/Pipeline/PipelineCanvasView.xaml.cs:78`（`VM.ClearAll()`）与 `:290`（`VM.DeleteSelected()`）。 |
| `VersionService` 注释提到的 `TemplateProfile.Targets` | `Services/VersionService.cs:200`（注释写 "Also applies version to all configured `TemplateProfile.Targets`"）<br>`Models/TemplateProfile.cs:7-19`（模型只有 `FilePath` + `OutputFile`，没有 `Targets`） | 注释描述了不存在的功能，容易误导后续开发。 |
已从本清单移除的项：

- `BumpedVersion` 无人消费（本批 F3 已打通 Read → Bump → Save，`VersionSaveNodeConfig.VersionInputKey` 会读它，见 `NodeConfigs.cs:207-213`）。
- `VersionNodeParams.TargetVersion` 死字段（本批已删除；版本号现在只来自「上下文 key」或节点创建时写入的 `RepoVersionInfo`）。

---

## 验证状态

- **基线**：`develop` 分支，提交 `5e99a91` + 本批**未提交**的工作区改动（2026-12-13）。本文档不把本批修复当作"已发布版本"。
- **构建与测试**：本清单编写后由主代理运行确认：`dotnet build` 0 警告 0 错误，`dotnet test` **317 通过 / 0 失败**（2026-12-13）。静态统计与之吻合（24 个测试文件，293 个 `[TestMethod]` + 25 个 `[DataRow]`，其中 1 个 `[TestMethod]` 自带 4 个 `[DataRow]`，故用例数 = (293 − 1) + 25 = 317）。
- **核实方式**：P0/P1/P2 与两节设计隐患的每一条都通过阅读上述 `文件:行号` 处的源码确认；没有一条来自运行期观察或日志。
- **明确标注「待复核」的项**：
  1. 外部插件的自定义 `NodeConfig` 子类在反序列化时的具体异常类型与消息（D1）。
  2. 外部插件依赖 DLL 放在子目录时，`AssemblyLoadContext` 的解析行为（未实现 `Resolving`，实际表现未测）。
  3. `Version` 系列节点类型是否也有"参数 Key ↔ 配置属性"的反射元测试（只在 MSBuild / Git / Script 三处确认到）。
- **未列入本清单但可留意**：`PipelineExecutor` 会在任何节点执行前预建 Summary 树并调用 `OnNodeBegin`（`PipelineExecutor.cs:31-43`），因此编辑器里"运行一开始所有节点都显示执行中"。这是设计选择而非缺陷，但会影响用户对进度的判断。
