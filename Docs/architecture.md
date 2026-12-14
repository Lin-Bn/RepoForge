# RepoForge 架构说明

适用版本：1.0.1（版本唯一来源 `Directory.Build.props`）。本文所有位置引用都写成 `文件:行号`，代码改动后行号会漂移，请以符号名称为准。

本文只描述**当前代码实际行为**。凡是尚未核实的地方会显式标注「待复核」。

---

## 1. 分层架构

```text
┌────────────────────────── Views（WPF / XAML）───────────────────────────┐
│ MainWindow  ProjectManagerWindow  ProjectDetailWindow  RunHistoryWindow   │
│ PipelineWindow  PipelineCanvasView  NodePropertiesPanel  AboutWindow      │
└───────────────────────────────┬───────────────────────────────────────────┘
                                │ 数据绑定（INotifyPropertyChanged / ObservableCollection）
┌───────────────────────────────▼──── ViewModels ───────────────────────────┐
│ MainViewModel（同时实现 IPipelineSummaryCallback）                        │
│ PipelineWindowViewModel（同样实现 IPipelineSummaryCallback）              │
│ ProjectManagerViewModel  VersionManagerViewModel                          │
│ PipelineCanvasViewModel  ParameterGroupViewModel / ParameterItemViewModel │
└───────────────────────────────┬───────────────────────────────────────────┘
                                │ 组装 PipelineDefinition
┌───────────────────────────────▼──── Pipeline（纯 C#，不引用 WPF）─────────┐
│ PipelineDefinition → PipelineStage → IPipelineNode                          │
│ PipelineExecutor（阶段串行 / 阶段内三种模式）  PipelineContext              │
│ INodeType  NodeTypeCatalog  NodeCreationContext  IPipelineSummaryCallback   │
│ LegacyNodeUpgrader（旧模板升级）  NodeResult / NodeExecutionEvents          │
└───────────────────────────────┬───────────────────────────────────────────┘
                                │ CreateNode(config, context)
┌───────────────────────────────▼──── Plugins ───────────────────────────────┐
│ Build / Git / Script / Version 四个内置插件，共注册 9 个 INodeType          │
│ PluginLoader：内置插件注册 + `plugins\` 目录外部 DLL 扫描（collectible ALC）│
└───────────────────────────────┬───────────────────────────────────────────┘
                                │
┌───────────────────────────────▼──── Services（进程 / 文件 / 解析）─────────┐
│ BuildService  GitService  ScriptService  VersionService  ConfigurationReader│
│ ProjectConfigService  RunHistoryService  TemplateProfileService  TopoSort   │
│ BuildPlanner  RunCoordinator  TaskbarProgress                               │
│ SingleInstanceGuard / Activation                                            │
└─────────────────────────────────────────────────────────────────────────────┘
WorkspaceService（工作区目录 / 迁移 / 上次使用）见 §7.1
Models（ProjectItem / ScriptEntry / RepoVersionInfo / Summary 树 / 画布模型）贯穿各层
```

分层边界上有两点值得注意：

- **Pipeline 层不依赖 WPF**，只依赖 `Models` 与 `Services`（`PipelineContext` 仅持有 `Action<string>` 与 `CancellationToken`，`RepoForge/Pipeline/PipelineContext.cs:13-23`）。因此执行引擎可以在 MSTest 里直接跑。
- **组合根只有一个**：`RepoForge/Plugins/PluginHost.cs` 的 `PluginHost.Shared` 在首次访问时加载内置插件与 `plugins\` 目录，并建一个 `NodeTypeCatalog` 快照；`MainViewModel` 与 `PipelineWindowViewModel` 都引用它（测试可给编辑器注入独立 `PluginLoader`）。外部 DLL 因此只加载一次，"加插件"也只需改宿主一处。

---

## 2. 核心契约

### 2.1 `IPipelineNode` —— 可执行单元

`RepoForge/Pipeline/IPipelineNode.cs:6-17`

| 成员 | 语义 |
| --- | --- |
| `string Name` | 显示名，用于 Summary 树。主窗口按它索引运行状态（见 §3.4）。 |
| `Task<NodeResult> ExecuteAsync(PipelineContext, NodeExecutionEvents?)` | 唯一执行入口。实现应在每步前检查 `context.IsCancelled`；`events` 由执行器注入，并行阶段里每个节点拿到独立实例。 |

另有两个**可选**接口（`RepoForge/Pipeline/PipelineNodeInterfaces.cs:6-17`）：`IOperationTypeProvider.OperationType` 供 Summary 标注操作类型（缺省按 `"Script"` 处理，`PipelineExecutor.cs:248-249`）；`IStepNamesProvider.StepNames` 供预先建出子步骤行（`PipelineExecutor.cs:38`）。

`NodeResult` 只有三个工厂方法：`Ok()` / `Fail(message)` / `Cancelled()`，且 `Cancelled()` 的 `Success` 是 `false`（`RepoForge/Pipeline/NodeResult.cs:17-19`）——这是「取消 ≠ 成功」的最底层保证。

### 2.2 `INodeType` —— 一次声明驱动整个宿主

`RepoForge/Pipeline/INodeType.cs`。宿主（工具箱、属性面板、校验、建节点）全部由此驱动，因此**新增节点类型不需要改宿主代码**。配置类型通过可选的 `ConfigType` 自报，由 `NodeConfigRegistry` 动态登记，模板里的 `$type` 因此也能被外部插件扩展（见 §6.4 / §8）。

必备成员：

| 成员 | 用途 |
| --- | --- |
| `NodeTypeId` | 与 `NodeConfig.NodeTypeId` 对应，注册表主键（大小写不敏感）。 |
| `DisplayName` / `Category` / `Color` | 工具箱显示名、分组、画布主题色。 |
| `Kind` | 对应的画布节点种类，工具箱去重与旧模板升级都用它。 |
| `CreateDefaultConfig()` | 画布上新建节点时的默认配置。 |
| `ParameterGroups` | 属性面板的数据源（`ParameterGroup` → `ParameterDef`）。 |
| `Validate(NodeConfig)` | 配置校验，通常直接转调 `config.Validate()`。 |
| `CreateNode(config, context)` | 用配置 + 运行时上下文造出 `IPipelineNode`。 |

六个可选钩子（都是接口默认实现，不需要可以不写）：

| 钩子 | 默认返回 | 谁在用 |
| --- | --- | --- |
| `GetOptions(config, def)` | `null`（回退到 `ParameterDef.Options` 静态项） | 同步选项，**必须快**（UI 线程调用）：MSBuild 从所选工程解析 Configuration / Platform（`MSBuildNodeType.cs:213-226`）；Git 只读缓存或返回「（当前分支）」占位（`GitNodeType.cs`），绝不在这里 spawn git |
| `GetOptionsAsync(config, def)` | 包装同步 `GetOptions` | 慢速选项的后台版本：Git 在 `Task.Run` 里枚举分支，结果回投 UI 线程后就地替换占位项。占位项标了 `SelectOption.IsPlaceholder`，不参与「值不在选项里 → 回退首项」（避免清空用户已配置的分支） |
| `IsParameterVisible(config, def)` | `true` | MSBuild 在 Target=Restore 时只留 ProjectPath/Target/Timeout（`MSBuildNodeType.cs:270-278`）；Git 在 Operation=pull 时隐藏 Prune/FetchTags（`GitNodeType.cs:129-134`） |
| `GetNodeTitle(config)` | `null`（保持原标题） | 所有内置类型都实现了；返回 `null` 时画布标题不被覆盖（`PipelineCanvasViewModel.cs:96-105`） |
| `MigrateLegacy(node)` | `null` | 旧模板（配置写在节点的扁平字段上）升级到 `Config`，见 `LegacyNodeUpgrader` |
| `AliasKinds` | `[]` | Git 覆盖 `GitPull`/`GitFetch`（`GitNodeType.cs:26-27`）；VersionSave 覆盖 `Version`（`VersionSaveNodeType.cs:20`） |

`MigrateLegacy` 的宿主侧逻辑在 `RepoForge/Pipeline/LegacyNodeUpgrader.cs:22-33`：`Config == null` 时按 `Kind` 找类型（`GetByKind` 会命中别名），迁移成功则写回 `Config` 并调用 `PipelineNodeModel.ClearLegacyFields()`（`Models/Pipeline/PipelineNodeModel.cs:255-271`），使下次保存不再携带旧字段。

### 2.3 `NodeTypeCatalog` —— 注册顺序快照

`RepoForge/Pipeline/NodeTypeCatalog.cs:9-33`。

- 构造时按 `NodeTypeId` 去重，**先注册者胜**（`:14-19`）。
- `Get(id)` 大小写不敏感、空值/null 返回 `null`（`:25-26`）。
- `GetByKind(kind)` 同时匹配 `Kind` 与 `AliasKinds`（`:29-30`）。
- 它是**构造时快照**：`new NodeTypeCatalog(_pluginLoader.NodeTypes)` 之后，插件再注册/注销节点类型不会反映到已建目录（两个组合根都在启动时建一次）。

### 2.4 `NodeCreationContext` —— 两条路径的能力差

`RepoForge/Pipeline/NodeCreationContext.cs:12-55`。

| 成员 | 主窗口（程序化） | 编辑器（模板） |
| --- | --- | --- |
| `OnOutput` | 有 | 有 |
| `OnProjectBuildOutput` / `OnProjectScriptOutput` / `OnProjectGitOutput` / `OnProjectStatus` | 有（用于分项目面板与状态配色） | **无**（编辑器刻意不设置，否则每条输出会出现两次，`PipelineWindowViewModel.cs:297-302`） |
| `Projects` / `Repos` | 有（运行时活对象） | 空集合 |
| `ResolveProject` / `ProjectsInRepo` / `ResolveRepo` | 按路径或仓库根解析出活对象 | 一律返回 `null`/空，节点自行合成等价对象 |

节点实现必须同时容忍两条路径。例：`MSBuildNodeType.ResolveProject`（`MSBuildNodeType.cs:312-330`）优先用 `config.Project` 活对象，其次 `context.ResolveProject`，最后按路径新建 `ProjectItem`。

### 2.5 `PipelineContext` —— 只读取消 + 可写属性包

`RepoForge/Pipeline/PipelineContext.cs:7-35`。

- `OnOutput`：全局日志回调。
- `CancellationToken` / `IsCancelled`：节点应在每步前检查。
- `Set<T>(key, value)` / `Get<T>(key)`：跨节点通信，底层是 `ConcurrentDictionary`（大小写不敏感），因为并行阶段会在不同线程上读写（`:9-11`）。目前 Version Read / Version Bump / Version Save 使用它（Save 通过 `VersionSaveNodeConfig.VersionInputKey` 消费上游结果，见 `Models/Pipeline/NodeConfigs.cs:207-213`）。

### 2.6 `IPipelineSummaryCallback` —— 执行状态出口

`RepoForge/Pipeline/IPipelineSummaryCallback.cs:5-24`。由两个 ViewModel 实现，执行引擎只通过它上报。

要点：`OnNodeBegin(phase, node, operationType, stepNames)` 的 `node` 参数是**身份**而不是名字（`:12-17` 的注释）。画布上两个节点完全可能同名（同一工程、同一脚本），宿主必须按对象回写状态。编辑器路径确实按对象回写（`PipelineWindowViewModel.cs:345-348`、`:420-424`）——这是提交 5e99a91 修掉「同名节点互相覆盖」之后的形态；主窗口路径仍以项目名索引一张辅助字典，仅用于清理，见 §3.4。

---

## 3. 执行引擎语义

`PipelineExecutor.RunAsync`（`RepoForge/Pipeline/PipelineExecutor.cs:22-95`）。

### 3.1 阶段串行 + 阶段内三种模式

1. **先预建 Summary 树**：遍历所有阶段与节点，逐个 `OnNodeBegin` 建出 Pending 状态的 TaskSummary，再开始执行（`:31-43`）。因此宿主收到的 `OnNodeBegin` **早于**任何节点真正执行——编辑器据此把画布节点标成"执行中"（`PipelineWindowViewModel.cs:389`），运行一开始所有节点看起来都在跑，直到各自完成/取消/跳过才复位。
2. **阶段按声明顺序串行**（`:49-77`）。
3. 每阶段按 `ExecutionMode` 分派（`:102-108`）：
   - `Sequential`：逐个 `await`；失败后（`ContinueOnFailure == false`）后续节点标记 `Skipped`，原因 `"Previous node failed"`（`:128-132`）。
   - `Parallel`：`SemaphoreSlim(int.MaxValue)` —— 无界并发，等所有节点完成（`:105`、`:145-199`）。
   - `ParallelBounded`：同样逻辑，并发上限 `stage.MaxParallelism`（默认 4，`PipelineStage.cs:33`）。
4. 某阶段失败 → 后续**所有阶段**的节点标记 Skipped、阶段标记 Skip，然后 `break`（`:65-76`）。

### 3.2 `ContinueOnFailure` 的真实约束

`PipelineStage.ContinueOnFailure` 默认 `false`（`PipelineStage.cs:43`），但它的效果取决于执行模式：

- `Sequential`：真正生效。为 `false` 时前一个失败就不再启动后一个（`:128-139`）；为 `true` 时逐个跑完。
- `ParallelBounded`：生效。失败后不再启动**尚未拿到信号量**的节点（`:180-185`）。
- `Parallel`（无界）：**实际无效**。信号量上限是 `int.MaxValue`，所有任务在第一次失败能被观察到之前就已经全部启动。这一点在 `PipelineStage.cs:35-43` 的注释里写明了。

另外注意：`failureSeen` 是闭包里的字段，用 `Volatile.Read/Write` 跨并发任务共享（`:153`、`:180`、`:189`）；它只能阻止"还没开始"的节点，不能中断"已经在跑"的节点。

### 3.3 取消语义：取消 ≠ 成功

这是本项目里被反复修过的地方，语义链条如下：

1. 阶段开始前若已取消：该阶段所有节点 `OnNodeSkip`、阶段 `Skip()`、`pipelineSuccess = false`，继续处理下一阶段（`:51-59`）。
2. 阶段内部取消：`Sequential` 里 `OnNodeSkip(task)` 且 `allSuccess = false`（`:121-126`）；`ParallelBounded` 里拿信号量失败会 `OnNodeSkip` 且结果记 `false`（`:168-175`）。
3. 节点执行中被取消：`ExecuteNodeAsync` 在返回前检查 `context.IsCancelled`，改为 `OnNodeCancel`（`:217-232`）；节点自己抛的 `OperationCanceledException`（但整条流水线并未取消）按**失败**上报并打印 `[ERROR]`，避免误导成"已取消"（`:233-239`）。
4. `finally` 里先 `OnRunComplete(run)` 让宿主按阶段聚合，然后**如果已取消就再 `run.Cancel()` 覆盖聚合结果**（`:79-88`）。原因写在注释里：取消时未启动的节点是 `Skipped`，"一个成功 + 一个跳过"会被聚合渲染成 ✔。
5. 函数返回值再兜底一次：已取消一律 `false`（`:90-94`）。

Summary 侧的分级聚合规则在 `Models/SummaryEntry.cs`：`PhaseSummary.CompleteFromTasks()`（`:164-178`）与 `RunSummary.CompleteFromPhases()`（`:202-214`）都是"有失败→失败；否则有取消→取消；否则一个都没执行→跳过；否则成功"。图标映射见 `:36-45`（`⏹` 取消 / `⏭` 跳过 / `✔` 成功 / `✘` 失败）。

### 3.4 状态回写：两条路径的差异

- **主窗口**：`OnNodeBegin` 用 `node.Name`（即项目名）作 `TaskSummary.TaskLabel`，并写进 `_activeTasks[nodeName]`（`MainViewModel.cs:1038-1054`）。`_activeTasks` 只用于完成/取消/跳过时的清理；步骤状态靠 `(TaskSummary, stepName)` 复合键索引（`:37`），不受重名影响。项目级状态则由节点的 `OnProjectStatus` 回调另行映射（`:573-580`）。
- **编辑器**：`ConcurrentDictionary<IPipelineNode, PipelineNodeModel>` 建立"可执行节点 → 画布模型"的对应关系，按对象身份回写 `IsRunning`/`RunSuccess`（`PipelineWindowViewModel.cs:344-348`、`:420-437`）。取消与跳过都把 `RunSuccess` 置 `null`（中性色），不计入失败数（`:403-417`）。

---

## 4. 两条执行路径对照

| 维度 | 主窗口（程序化） | 画布编辑器（模板） |
| --- | --- | --- |
| 入口 | `MainViewModel.BuildAsync` / `GitPullAsync` / `GitFetchAsync`（`MainViewModel.cs:350`、`:612`、`:698`）；另有「▶ 模板」按钮 → `RunTemplateFileAsync` 直接运行 `.pipeline.json` | `PipelineWindowViewModel.ExecuteAsync`（`PipelineWindowViewModel.cs:95`） |
| 阶段怎么来 | 拓扑排序 + `BuildWaves` 分波，每波一个阶段（`MainViewModel.cs:443-485`、`:543-564`） | 画布连线做 Kahn 分层，每层一个阶段（`PipelineCanvasViewModel.cs:271-326`） |
| 阶段内模式 | 可配置：`BuildExecutionMode` / `GitExecutionMode`（默认 Build=Sequential、Git=Parallel，`MainViewModel.cs:47-50`） | 可配置且**随模板保存**：`PipelineCanvasViewModel.ExecutionMode / MaxParallelism / ContinueOnFailure`，建模阶段时套用（默认仍为 Sequential） |
| 部分运行 | —（按钮没有该能力） | 「Run Selected」：从选中节点沿连线取下游，只校验/执行这部分阶段（`PipelineCanvasViewModel.TopologicalStagesFor`） |
| 节点来源 | 直接用配置 `CreateNode`，只用到 MSBuild / Script / Git 三个类型 | 模板反序列化 → `Config` → 按 `NodeTypeId` 建节点，9 种都可能 |
| 运行时对象 | 注入 `Projects`；MSBuild 配置直接挂 `ProjectItem` 活对象（`MainViewModel.cs:526-538`） | 不注入任何运行时集合，节点按路径合成等价对象 |
| 输出路由 | 全局 + 分项目四路回调（`MainViewModel.cs:433-441`、`:590-600`） | 只有 `OnOutput`，全部进同一个日志 |
| 构建后脚本 | 所有构建波次结束后，追加一个统一的 `Scripts` 阶段（`:477-488`），脚本结果经 `OnProjectStatus → ApplyBuildStatus` 回写 `ProjectItem.BuildStatus` | 由 `Script` 节点自己连线决定顺序 |
| 配置来源 | 当前工作区的 `projects.json` + 界面勾选 | `*.pipeline.json`（默认存到工作区 `templates\`） |
| 取消 | 有取消按钮，`_cts.Cancel()`（`:520`） | 有 Stop 按钮 → `StopCommand` → `_cts.Cancel()`；取消后状态显示 `Cancelled`（取消不算成功） |
| 校验失败处理 | 依赖 `config.Validate()`，不通过由节点自己报错 | 先弹窗汇总未配置节点，用户可选择"只跑有效节点"（`:133-177`） |
| 结果回写 | `ProjectItem.BuildStatus` / `GitStatus` + 运行历史 JSON | 画布节点 `IsRunning` / `RunSuccess` |
| Summary | 绑定到 `MainWindow.xaml:418` 的 TreeView | 绑定到底部「Summary」标签页的 TreeView；`OnStepStatus` 已实现，步骤状态会实时更新 |
| 插件 | 内置 4 个 + 扫描 `plugins\` 目录 | 同样扫描 `plugins\` 目录（与主窗口一致） |
| 环检测 | 拓扑排序抛 `InvalidOperationException`，输出错误后中止（`MainViewModel.cs:378-382`、`Services/TopologicalSorter.cs:21-22`） | 画布分层返回 `unordered`，明确拒绝运行（`PipelineWindowViewModel.cs:111-118`） |

结论：编辑器现在具备并行执行设置、外部插件可见性、Summary 面板与运行中取消，主窗口也能直接运行编辑器保存的模板；剩余差距主要是主窗口的按项目状态回调更完整。反过来编辑器能编排主窗口按钮里没有的操作（Commit / Tag / Push / Version 系列）。

关于"构建后脚本"的时序：`Scripts` 阶段固定排在所有构建阶段之后（`MainViewModel.cs:477-485`），因此是"全部编译完再跑脚本"；任一构建阶段失败时后续阶段都会被跳过（`PipelineExecutor.cs:65-76`），脚本也就不会执行。需要"每个工程编译完立刻跑自己的脚本"时，目前只能到画布编辑器里自己连线。

---

## 5. 节点类型一览（9 种）

| NodeTypeId | 显示名 | Kind（含别名） | 实际执行 | 真正生效的字段 |
| --- | --- | --- | --- | --- |
| `MSBuild` | MSBuild | `MSBuild` | `msbuild "<项目>" /t:<Target> /p:Configuration="..." /p:Platform="..." [/p:OutputPath="..."] /nologo /verbosity:<V> [开关] [额外参数]`（`Services/MSBuildRequest.cs:38-60`）；`msbuild.exe` 先用 `vswhere` 定位，失败退回 PATH 上的 `msbuild`（`Services/BuildService.cs:12-42`） | `ProjectPath`、`Configuration`、`Platform`、`Target`、`Verbosity`、`Switches`、`ExtraArguments`、`OutputDirectory`、`TimeoutSeconds` |
| `Git` | Git | `Git` + `GitPull`/`GitFetch` | `git pull` 或 `git fetch`；fetch 时按配置加 `--prune` / `--tags`；指定分支时追加 `<remote> <branch>`（`Plugins/Git/GitNode.cs:119-150`） | `RepoRoot`、`Operation`、`Remote`、`Branch`、`Prune`、`FetchTags`、`TimeoutSeconds` |
| `GitCommit` | Git Commit | `GitCommit` | `git add "<相对路径>"` → `git diff --cached --quiet -- "<路径>"` → `git commit -m "<消息>" -- "<路径>"`；无暂存变化时**算成功**（`Services/GitService.cs`）。提交范围**限定到目标文件**，不会带走用户先前暂存的其它文件 | `RepoRoot`、`FilePath`（空→仓库根，等价于提交全部）、`Message`（空→`Bump version`） |
| `GitTag` | Git Tag | `GitTag` | `git tag "<名>"` 或 `git tag -a "<名>" -m "<消息>"`（`GitService.cs:69-76`） | `RepoRoot`、`TagName`、`Message`（空→`Release <tag>`） |
| `GitPush` | Git Push | `GitPush` | `git push`；若 `PushTags && TagName 非空` 再 `git push origin "<tag>"`（`Plugins/Git/GitPushNode.cs:32-40`） | `RepoRoot`、`PushTags`、`TagName` |
| `Script` | Script | `Script` | 按扩展名选解释器：`.ps1`→`powershell -File`、`.bat/.cmd`→`cmd /c`、`.py`→`py.exe`/`python`、`.sh`→bash（优先 Git for Windows，避开 WSL bash），其它直接执行（`Services/ScriptService.cs:29-58`） | `ScriptPath`、`Arguments`（写入 `ScriptEntry.Arguments[当前配置]`）、`ProjectPaths`（仅程序化路径） |
| `VersionSave` | Version Save | `VersionSave` + `Version` | 读模板 → 按三种写法渲染版本号 → 写入输出文件。仓库根有 `.repoforge-template.json` 时**模板只读、写输出文件**；没有该配置时退回单文件原地写（`Plugins/Version/VersionSaveNodeType.cs:148-192`、`Services/VersionService.cs:202-222`）。版本号来源优先 `VersionInputKey` 指向的 `PipelineContext` 值（`Plugins/Version/VersionNode.cs:47-59`、`:83-95`） | `VersionFilePath`、`VersionInputKey`（从上下文取版本号）、`Major`/`Minor`/`Patch`（`null` = 沿用当前值）、`RepoRoot`（仓库解析与标题） |
| `VersionRead` | Version Read | `VersionRead` | 读文件文本 → 正则解析 `x.y.z` → `context.Set(OutputKey, (M,m,P))`（`Plugins/Version/VersionReadNode.cs:29-39`） | `FilePath`、`OutputKey` |
| `VersionBump` | Version Bump | `VersionBump` | 从 `context[InputKey]` 取三元组 → 按 `Strategy` 递增 → `context[OutputKey]`（`Plugins/Version/VersionBumpNode.cs:24-46`） | `InputKey`、`Strategy`、`OutputKey` |

补充说明：

- **版本文件支持三种写法**（`VersionService.cs:34-46`、`:128-155`）：C++ 返回字面量 `return "1.2.3"`（只替换数字）；Jinja 字面量 `{{ '1.2.3' }}`；占位符 `{{ version }}`（首次保存渲染成纯值）。三种都不存在时 `ApplyVersion` 抛 `InvalidOperationException`、`SaveVersion` 不写盘（`:117-122`、`:202-222`）——这是"不再伪成功"的关键约定。仓库里的样例模板是 `CI/version.h.j2`，内容为 `return "{{ version }}"`。
- **Git 子进程统一非交互 + 写操作有超时**：`RunGitAsync` 会给每个 git 进程设置 `GIT_TERMINAL_PROMPT=0` / `GCM_INTERACTIVE=never` / `GIT_PAGER=cat` / `GIT_OPTIONAL_LOCKS=0`（`Services/GitService.cs:130-136`、`:151`）；`commit` / `tag` / `push` 默认 300s 超时（`:14`、`:77`、`:90`、`:98`、`:111`），超时会 Kill 整个进程树并打印原因（`:182-190`）。pull / fetch 走 `GitNode` 自己的超时（`Plugins/Git/GitNode.cs:77-81`）。
- **命令回显不完整**：MSBuild 会打印 `[CMD] msbuild <全部参数>`（`Plugins/Build/BuildNode.cs:75`），Git 只打印仓库根与操作（`GitNode.cs:74`），不带完整参数——排查"参数是否真的生效"时 MSBuild 更友好。
- **Git 分支名归一化**：裸分支名会被补成 `<remote> <branch>` 两段（只给一个裸名 git 会当成仓库名报错）；`origin/main` 这类已经带远端名的原样使用；`feature/x` 这种"带斜杠的本地分支"通过 `git remote` 查前缀来判断（`GitNode.cs:139-166`）。这一步在后台线程执行，避免同步子进程卡住 UI（`:68-70`）。

---

## 6. 插件加载机制

### 6.1 契约

`IPlugin`（`Plugins/IPlugin.cs:6-18`）：`Id`、`DisplayName`、`Activate(IPluginRegistry)`。`IPluginRegistry`（`Plugins/IPluginRegistry.cs:8-18`）只有 `RegisterNodeType` / `UnregisterNodeType`。

### 6.2 内置插件

| 插件 Id | 注册的节点类型 | 位置 |
| --- | --- | --- |
| `RepoForge.Plugins.Build` | `MSBuild`（构造注入 `BuildService`） | `Plugins/Build/BuildPlugin.cs:20-23` |
| `RepoForge.Plugins.Git` | `Git`、`GitCommit`、`GitTag`、`GitPush` | `Plugins/Git/GitPlugin.cs:8-14` |
| `RepoForge.Plugins.Script` | `Script` | `Plugins/Script/ScriptPlugin.cs:11-14` |
| `RepoForge.Plugins.Version` | `VersionSave`、`VersionRead`、`VersionBump` | `Plugins/Version/VersionPlugin.cs:13-18` |

### 6.3 `PluginLoader` 的行为

`Plugins/PluginLoader.cs`：

- **注册**：`Register(plugin)` 包一层 `RecordingRegistry` 记录该插件注册过哪些 `NodeTypeId`；`Activate` 抛异常时回滚**本插件新增**的类型（`:27-50`）——注意不是"全量回滚"，否则一个与内置类型同名的失败 DLL 会把 MSBuild 一起注销。
- **注册冲突**：`RegisterNodeType` 用 `TryAdd`，先注册者胜，后注册者静默丢弃（`:122-126`）。
- **卸载**：`Unload(pluginId)` 注销该插件名下、且没有其他插件共享的节点类型；当最后一个使用该 ALC 的插件被卸载时才真正 `ctx.Unload()`（`:56-78`）。
- **外部 DLL 扫描**：`LoadFromDirectory(directory)` 只扫**顶层** `*.dll`（`SearchOption.TopDirectoryOnly`，`:85`）；每个 DLL 建一个 `isCollectible: true` 的 `AssemblyLoadContext`（`:90`），`LoadFromAssemblyPath` 后取 `GetExportedTypes()` 里的 `IPlugin` 实现（`:92-94`）；DLL 里没有插件就立刻 `Unload` 掉 ALC（`:96-101`）；全部插件都激活失败也会丢弃 ALC（`:110-116`），避免重复扫描堆积。
- **扫描位置**：`PluginHost.Shared` 首次访问时扫 `AppDomain.CurrentDomain.BaseDirectory\plugins`（`Plugins/PluginHost.cs`），两个窗口共用结果。

### 6.4 外部 DLL 插件的实际限制

1. **只能用无参构造**：`Activator.CreateInstance(type)`（`PluginLoader.cs:106`），外部插件拿不到宿主的 `BuildService` 等服务（内置 BuildPlugin 的构造注入是宿主自己 `new` 的特例）。
2. ~~模板持久化会失败~~：已修——`NodeConfig` 改为 `NodeConfigConverter` + `NodeConfigRegistry` 动态注册（`Models/Pipeline/NodeConfig.cs`、`NodeConfigRegistry.cs`）。外部插件只需让 `INodeType.ConfigType` 指向自己的配置类（或让 `CreateDefaultConfig()` 返回它），`PluginLoader` 就会按 `NodeTypeId` 登记判别符，模板可正常读写。未知判别符仍会明确报错，而不是静默丢节点。
3. ~~编辑器看不到外部插件~~：已修——`PipelineWindowViewModel` 构造时同样调用 `LoadFromDirectory`，两个窗口的插件可见性一致。
4. ~~目录不递归/依赖不可解析~~ ✅ 已由 `Plugins/PluginLoadContext.cs` 实现：插件主 DLL 仍只扫顶层，依赖在插件目录及子目录中按确定性顺序探测；宿主/框架程序集交给默认上下文，路径穿越与符号链接越界有防护。
5. **注册表快照**：共享宿主在启动时建 `NodeTypeCatalog`，运行期再注册的类型不会出现在工具箱里（要生效需重启或重建宿主）。

---

## 7. 数据与持久化

| 文件 | 位置 | 结构 | 容错现状 |
| --- | --- | --- | --- |
| `app.json` | `%LocalAppData%\RepoForge\` | `{ LastWorkspaceId }`（`Services/WorkspaceService.cs` 的 `WorkspaceAppState`） | 读失败当作"没有上次工作区"（落到默认工作区）；写失败静默（下次回到默认工作区，不影响数据） |
| `workspace.json` | `%LocalAppData%\RepoForge\workspaces\<id>\` | `{ Name, CreatedAt }`；**Id 以目录名为准**，不落盘（`WorkspaceService.WorkspaceFile`） | 描述文件损坏 → 用目录名当显示名，工作区仍可用；写入为「临时文件 + 改名」 |
| `projects.json` | 每个工作区目录一份（构造时可注入，测试用临时目录） | `{ "Projects": [ { Name, FilePath, IsSelected, SelectedConfiguration, DependencyNames, DoBuild, DoRebuild, Scripts } ] }`（`Models/ProjectConfig.cs:5-36`） | 读损坏 → 改名为 `projects.json.corrupt-<时间戳>` 留档、返回空配置、`LastError` 说明（`Services/ProjectConfigService.cs:48-67`、`:109-122`），`MainViewModel` 启动时打印一次警告（`MainViewModel.cs:845-846`）；写入走「临时文件 + 改名」原子替换，失败返回 `false` 不再抛（`:90-107`），UI 只提示一次（`:949`、`:963`、`:967-972`） |
| `settings.json` | 每个工作区目录一份（同上可注入） | `{ GlobalConfiguration, BuildExecutionMode, BuildMaxParallelism, GitExecutionMode, GitMaxParallelism, GitTimeoutSeconds, AutoMigrateDuplicateProjectNames }`（`ProjectConfig.cs:13-37`） | `LoadSettings` 吞异常回默认值、**不备份**损坏文件（`:72-85`）；`SaveSettings` 与 `Save` 共用原子写（`:88`）。历史版本存过 `null` 或缺字段，读取处做了兜底（超时默认 0 = 不超时；自动迁移默认 true） |
| `*.pipeline.json` | 默认保存到工作区 `templates\`（对话框初始目录），也可另存到任意路径 | `{ Nodes: [PipelineNodeModel], Edges, ViewportX/Y/Zoom, TemplateName, ExecutionMode, MaxParallelism, ContinueOnFailure }`（`Models/Pipeline/PipelineCanvasModel.cs`） | 载入前先浅校验"根是对象且含 `Nodes` 数组"，否则抛 `InvalidDataException` 且**不动现有画布**（`PipelineCanvasViewModel.cs:362-378`）；旧模板缺执行设置时回退 Sequential / 4 / false；深层的坏数据（如未知 `$type`）会抛，由 `LoadTemplate` 捕获并提示（`PipelineWindowViewModel.cs:249-259`） |
| `.repoforge-template.json` | 目标仓库根目录 | `{ FilePath, OutputFile }`（`Models/TemplateProfile.cs:7-19`） | `Load` 吞异常回默认（`FilePath = "CI/version.h.j2"`、`OutputFile = ""`）；`Save` 无保护（`Services/TemplateProfileService.cs:34-39`） |
| `run-history.json` | 每个工作区目录一份 | `[ { Operation, StartedAt, Elapsed, Status, ProjectNames } ]`（`Services/RunHistoryService.cs`） | **内存缓存 + 防抖后台写**（约 400ms 合并）：`Append` 只改内存、不碰磁盘；写盘走临时文件 + 改名，失败会把 dirty 置回以便下次重试；`Flush()` 用于切换工作区/退出前确定性落盘，并等待在途写；快照版本号保证旧快照不覆盖新快照。最多 200 条，超出裁剪。 |

### 7.1 工作区

一个工作区 = 一套完全独立的状态：工程列表、应用设置、模板目录、运行历史。目录布局：

```text
%LocalAppData%\RepoForge\
  app.json                      { LastWorkspaceId }
  workspaces\
    Default\
      workspace.json            { Name, CreatedAt }
      projects.json
      settings.json
      run-history.json
      templates\                ← 画布模板默认保存位置
```

关键行为（`Services/WorkspaceService.cs`）：

- **身份**：目录名即 `Id`，显示名可改而目录不动；`WorkspaceInfo.Equals` 按 `Id` 比较，UI 下拉按它匹配选中项。
- **识别**：目录里只要有 `workspace.json` 或 `projects.json` 就算工作区，所以手工复制一个目录即可导入。
- **首次运行迁移**：没有任何工作区时创建 `Default`，并把旧版（程序目录）的 `projects.json` / `settings.json` 与 `%LocalAppData%\RepoForge\run-history.json` **复制**进去；旧文件保留不动，之后程序只读写工作区目录。
- **切换（W2）**：`MainViewModel.CurrentWorkspace` 的 setter 触发 `ApplyWorkspace`：先 `TearDownWorkspace`（取消并释放 CTS、关闭明细窗口、清空项目/版本 VM/输出/Summary），再重建 `ProjectConfigService` 与 `RunHistoryService`、重载设置与工程列表、写入 `LastWorkspaceId`。**运行中直接拒绝**并把下拉框恢复成实际值——"运行中"既包括 `IsOperationRunning`（构建 / Git），也包括版本页自己的 `VersionVM.IsRunning`（批量 Apply 期间切换会清掉正在用的 VM）。
- **增删改**：新建会创建目录与 `templates\`，同名时追加 `-2` 后缀；删除先切到别的工作区再删目录，**始终保留至少一个**；重命名只改 `workspace.json`。
- **可发现性**：工具栏 📁 用资源管理器打开当前工作区目录；运行历史窗口标题带上工作区名，避免误以为是全局历史。
- **刷新**：⟳ 重新扫描 `workspaces\` 目录（手工拷贝一个工作区进来后无需重启）；当前工作区按 `Id` 重新匹配列表实例，选中项不变。
- **降级**：`%LocalAppData%` 不可写时以程序目录为工作区只读可用，而不是启动崩溃。
- **数据根覆盖**：环境变量 `REPOFORGE_DATA_ROOT` / `REPOFORGE_LEGACY_ROOT` 可把数据根与旧配置目录整体指向别处，用于窗口级测试与便携模式（`WorkspaceService.DefaultRootDirectory` / `DefaultLegacyDirectory`）。

> 已知边界：不校验"另一个进程正在使用同一工作区"；两个 RepoForge 实例同时打开同一工作区时，后保存的一方覆盖前者（与旧版单文件行为一致）。

两个关键格式细节：

1. **`Kind` 与执行模式按字符串落盘**。`PipelineNodeKind`（`Models/Pipeline/PipelineNodeModel.cs`）与 `StageExecutionMode`（`Pipeline/PipelineStage.cs`）都标了 `[JsonConverter(typeof(JsonStringEnumConverter))]`：新保存的模板写 `"Kind": "VersionSave"`、settings 写 `"BuildExecutionMode": "ParallelBounded"`。`JsonStringEnumConverter` 默认仍接受整数，因此**旧模板里的 `"Kind": 8` 能直接读入**，下次保存自动升级为字符串。回归：`SerializationCompatibilityTests`（字符串写出、数字读入、数字模板保存后升级、settings 数字兼容），以及 `WindowUiTests.PipelineEditor_LoadsLegacyNumericTemplate_AndSavesStringKinds`（真实窗口载入旧模板）。**结论：枚举现在可以自由重排/插值；新增值仍建议追加，但不再是硬约束。**
2. **`Config` 用 `$type` 判别，且判别符可动态注册**。`NodeConfig` 标了 `[JsonConverter(typeof(NodeConfigConverter))]`：写入时从 `NodeConfigRegistry` 取判别符，读取时按判别符解析具体类型。内置 9 种在注册表静态构造里登记（名称与历史模板一致），外部插件由 `PluginLoader` 按 `NodeTypeId` 自动登记。落盘字段名断言见 `RepoForge.Tests/PipelineNodeConfigTests.cs`（迁移后的节点只剩 `Id/Kind/Config/DisplayName/X/Y` 六个字段）。

---

## 8. 新增一种节点类型（最实用的清单）

以现有 9 种为模板。**行数是参考量级**，取自同类节点文件的实际规模。

| 步骤 | 文件 | 改动 | 参考行数 |
| --- | --- | --- | --- |
| 1 | `RepoForge/Models/Pipeline/NodeConfigs.cs` | 新增 `XxxNodeConfig : NodeConfig`：属性 + `Validate()` + `Clone()` | 30-55 行（`MSBuildNodeConfig` 55 行，`GitPushNodeConfig` 24 行） |
| 2 | `RepoForge/Plugins/<Category>/XxxNodeType.cs` | 声明 `ConfigType => typeof(XxxNodeConfig)`（或让 `CreateDefaultConfig()` 返回它），`PluginLoader` 会按 `NodeTypeId` 自动登记判别符。**外部插件必做；内置类型也建议显式声明** | 1 行 |
| 3 | `RepoForge/Models/Pipeline/PipelineNodeModel.cs` | 在 `PipelineNodeKind` 追加枚举值；枚举已按字符串落盘，重排/插值不再漂移（旧数字模板仍可读） | 1-2 行 |
| 4 | `RepoForge/Plugins/<Category>/XxxNodeType.cs` | `INodeType` 实现：元数据 5 项 + `CreateDefaultConfig` + `ParameterGroups` + `Validate` + `CreateNode`，按需实现 5 个可选钩子 | 85-195 行（`VersionReadNodeType` 85 行，`GitPushNodeType` 99 行，带仓库解析的 `VersionSaveNodeType` 193 行；带动态选项/别名的 `GitNodeType` 307 行、`MSBuildNodeType` 331 行） |
| 5 | `RepoForge/Plugins/<Category>/XxxNode.cs` | `IPipelineNode` 实现：`Name` + `ExecuteAsync`，按需实现 `IOperationTypeProvider` / `IStepNamesProvider` | 40-115 行（`GitPushNode` 46 行，`ScriptNode` 115 行） |
| 6 | 插件注册 | 在现有插件的 `Activate` 里加一行 `registry.RegisterNodeType(new XxxNodeType())`；新开插件则要多写一个 `IPlugin` 实现，并在**两个组合根**各注册一行（`MainViewModel.cs:191-194`、`PipelineWindowViewModel.cs:55-58`） | 1-20 行 |
| 7（可选） | `RepoForge/ViewModels/Pipeline/PipelineCanvasViewModel.cs` | `DefaultName` 的 switch 加一条 `Kind → 默认显示名` | 1 行（`:403-417`） |
| 8（可选） | `RepoForge/Views/Pipeline/PipelineWindow.xaml` | 工具箱配色 `DataTrigger`（现有 5 个配色触发器，`Kind` 值需与枚举一致） | 4-5 行（`:74-94`） |
| 9 | `RepoForge.Tests/XxxNodeTypeTests.cs` | 至少四条：① 参数 Key 必须对应配置属性；② 分组结构合法（Key 唯一）；③ `CreateNode` 字段映射；④ 若拼命令行，断言最终字符串 | 100-250 行（`VersionNodeTypeTests` 400 行，`GitNodeTypeTests` 465 行） |

容易漏的两处，按踩坑概率排序：

1. **`ConfigType` 声明**（第 2 步）——外部插件漏了它，模板保存后再次载入会报"未知的节点配置类型"。
2. **两处组合根**（第 6 步）——只在主窗口注册，编辑器工具箱里就没有这个类型。

如果新类型要和其他节点通过 `PipelineContext` 串数据（像 `Version Read → Version Bump → Version Save` 那样），记得在 `ParameterGroups` 里把 key 暴露成参数，并在 `CreateNode` 里把 key 传给节点（参考 `VersionSaveNodeConfig.VersionInputKey`，`Models/Pipeline/NodeConfigs.cs:207-213`）。key 拼错不会编译报错，只会表现为运行期"找不到版本"。

---

## 9. 测试策略

现状：76 个测试文件、**751 个用例**。`RepoForge.Tests/RepoForge.Tests.csproj:8` 启用了 `UseMSTestRunner`。

用例数怎么来的：718 个 `[TestMethod]` 方法 + 34 个 `[DataRow]`；其中 1 个 `[TestMethod]` 自带 4 个 `[DataRow]`（`VersionServiceTests.cs:57-62`，等价于跑 4 次而不是 1 次），另有 4 个 `[DataTestMethod]`。因此 `(718 − 1) + 34 = 751`。

分类概览：

| 分类 | 文件（用例数） |
| --- | --- |
| 执行引擎与编排 | `PipelineExecutorTests`(12)、`TopologicalSorterTests`(8)、`BuildWavesTests`(6) |
| 构建规划 | `BuildPlannerTests`(8)：GitOnly 排除、仅脚本、构建+脚本、依赖波次、同名大小写、环异常、空选择 |
| 运行生命周期 | `RunCoordinatorTests`(10)：成功/失败/取消、异常清理、重复 Cancel、Dispose、连续运行、MainViewModel 取消历史 |
| 节点类型行为 | `GitNodeTypeTests`(38)、`VersionNodeTypeTests`(25)、`ScriptNodeTypeTests`(19)、`MSBuildNodeTypeTests`(16)、`GitBranchOptionsTests`(17)、`MSBuildParameterWiringTests`(9)、`DynamicParameterOptionsTests`(9) |
| 画布与属性面板 | `PipelineCanvasViewModelTests`(26)（含节点颜色元数据绑定）、`ParameterPanelTests`(8)、`PanelRenderDiagnosticTests`(7)、`PanelSelectionTests`(3) |
| 契约 / 序列化 / 升级 | `PipelineNodeConfigTests`(12)、`LegacyNodeUpgraderTests`(11)、`NodeCreationContextTests`(7)、`NodeTypeCatalogTests`(6) |
| 版本链与持久化 | `VersionServiceTests`(17)、`RobustnessTests`(13) |
| 工作区 | `WorkspaceServiceTests`(15)：迁移、唯一目录名、重命名/删除约束、上次使用记忆、切换隔离、运行中拒绝切换 |
| 模板运行 | `PipelineTemplateRunTests`(9)：执行设置往返、旧模板回退、主窗口运行模板端到端、成环拒绝、未知类型跳过、部分运行（含未选中时提示）、编辑器取消 |
| 序列化兼容 | `SerializationCompatibilityTests`(6)：枚举字符串化、旧数字读入、数字模板保存升级、settings 兼容、执行设置往返、Git 超时默认值 |
| 窗口级 UI | `WindowUiTests`(8)：真实窗口 + 临时数据根；工作区下拉绑定/标题、迁移落点、工作区按钮命令绑定、编辑器运行按钮绑定、旧数字模板载入并可保存、外部插件配置类型载入、Git 超时输入框绑定 |
| 异步选项 | `AsyncOptionsTests`(7)：占位替换、过期结果丢弃、null 回退静态项、占位不清用户值、分组透传；`GitOptionsWindowTests`(1)：真实窗口 + 真实仓库，选中 Git 节点不阻塞且下拉异步填充 |
| 运行历史 | `RunHistoryServiceTests`(10)：内存即时可见、Flush 落盘、200 条截断、并发 Append、防抖写盘、Flush 后重启循环、写失败重试、并发 Flush 与内存一致 |
| Git 超时设置 | `GitTimeoutSettingTests`(2)：默认 0（不超时）、夹紧到 0..3600、按工作区持久化并在启动时恢复 |
| 窗口渲染冒烟 | `WindowRenderSmokeTests`(6)：About / RunHistory / ProjectManager / ProjectDetail / OperationConfirm / ApplyConfirm 真实 Show + UpdateLayout，含图标资源与关键绑定断言 |
| 全链路集成 | `PipelineIntegrationTests`(5)：真实 `cmd` 脚本执行与失败跳过、Version Read→Bump→Save + 真实 git commit/tag、未知 `$type` 报错、启动前取消语义 |
| 主界面编排 | `MainViewModelScriptRunTests`(3)：临时工作区 + 只跑脚本的项目，验证确认框脚本列、脚本真实执行/失败回写、运行历史按工作区落盘、同名工程不崩溃 |
| 持久化回归 | `PersistenceRegressionTests`(6)：同仓库多工程模板编辑不被跳过、无改动不写 profile、新增脚本默认空路径、勾选/单工程配置跨重启保留、空闲退出等待、新增工程/仓库唯一命名 |
| 旧数据迁移 | `DuplicateNameMigrationTests`(12)：重名后缀、大小写、后缀冲突、同目录/最长前缀选择、未知依赖/自依赖、幂等、备份、开关关闭、MainViewModel 集成 |
| 服务与模型覆盖 | `CoverageServicesTests`(38)：ConfigurationReader、TemplateProfile、VersionService 渲染/保存、RunHistory/ProjectDetail/ScriptEntry VM、Workspace/NodeCreationContext/ProjectItem/OutputLine |
| 执行内核覆盖 | `CoveragePipelineTests`(24)：并行上限/阶段串行/Summary 顺序、拓扑/序列化、旧模板升级、配置注册表、目录/插件卸载、节点克隆 |
| UI 覆盖 | `CoverageUiTests`(15)：命令 CanExecute/启用态、工作区切换、批量勾选落盘、输出染色、编辑器渲染/快捷键、工程管理器与历史窗口 |
| Summary 投影 | `PipelineProjectorTests`(9)：主窗口/编辑器同序列结果一致、画布状态映射、Pending/Running 结算、Clear/共享集合 |
| 主界面重设计 | `RedesignUiTests`(5)：命令栏/设置抽屉/四页签/范围摘要/固定状态栏；筛选只影响可见行；详情卡与紧凑摘要/明细展开；「下一步」空态→就绪态与底部面板默认折叠。`PipelineEditorDirtyTests`(3)：编辑器脏状态与载入复位 |
| 全局主题 | `UnifiedThemeTests`(3)：所有窗口共享背景/字体/图标；对话框主操作使用 PrimaryButtonStyle；Pipeline 去掉系统 ToolBar；ComboBox/TextBox/CheckBox 使用统一模板 |
| 控件契约 | `ThemeContractTests`(3)：视图禁止 3–8 位颜色/字体字面量/ControlTemplate；局部基础控件 Style 必须 BasedOn；公共控件键齐全；所有窗口使用 AppWindowStyle |
| 统一消息框 | `FluentMessageDialogTests`(9)：窗口壳、语义色、按钮组合/返回值、YesNoCancel、长文本滚动、无 Application 安全回退 |
| 状态样式 | `StatusStyleTests`(5)：公共 StatusDot/BuildStatusDot/RunStatusBadge/RunStatusTemplate；六种 BuildStatus 与四种历史状态颜色 |
| 运行历史显示 | `RunHistoryDisplayTests`(2)：旧英文操作/状态到中文的转换与未知值透传 |
| DPI/视觉回归 | `VisualDpiTests`(5)：MainWindow/ReleaseWizard/Pipeline/Apply/Operation 在 96/120/144 DPI 渲染、像素尺寸缩放、关键控件边界 |
| 空画布 | `PipelineEmptyCanvasTests`(3)：生产构造零节点、空态可见且不拦截命中、显式示例节点时隐藏空态 |
| 单实例 | `SingleInstanceGuardTests`(7)：同名互斥、Dispose 重获、名称隔离、幂等、启动路径守卫 |
| 单实例激活 | `SingleInstanceActivationTests`(8)：同进程激活回调、无服务端快速失败、监听循环、App 启动顺序 |
| 插件依赖 | `PluginLoadContextTests`(10)：子目录依赖、宿主共享、缺失/大小写/确定性、路径穿越拒绝、真实最小插件 DLL |
| 命令面板 | `CommandPaletteTests`(14)：过滤、排序、上下选择、Enter 执行、禁用命令、窗口渲染 |
| 任务栏进度 | `TaskbarProgressServiceTests`(14)：Attach/复用/Detach、运行/错误/完成状态、跨线程 |
| 主窗口集成 | `MainWindowIntegrationTests`(8)：Inspector 开关、任务栏运行/成功/失败/取消/连续运行、命令目录手势、工作区名称显示 |
| 内联完整编辑 | `ProjectInspectorEditorTests`(18)：依赖增删/循环、脚本/参数、模板脏/保存/取消、脏切换保护 |
| 运行历史管理 | `RunHistoryManagementTests`(15)：Clear/Export/搜索/筛选/窗口控件 |
| 系统通知 | `RunNotificationServiceTests`(15)：成功/失败/取消文案、关闭/前台不弹、设置持久化 |
| 主窗口可访问性 | `MainWindowAccessibilityTests`(7)：命名扫描、Tab 顺序、真实键盘焦点进入/返回 |
| 其他窗口可访问性 | `AccessibilityTests`(9)：10 窗口命名/焦点/空态 |
| 主题 | `ThemeModeTests`(17)：三字典一致、运行时切换、对比度、持久化、ScrollBar/Separator |
| Golden 视觉 | `GoldenImageTests`(6)：Light/Dark 主窗口、Inspector、RunHistory、CommandPalette 基线 + 路径环境无关契约 |
| 发布元数据 | `ReleaseMetadataTests`(7)：Version/AssemblyVersion/FileVersion、公司/产品/版权/语言与 Directory.Build.props 一致 |
| 版本页批量 | `VersionManagerViewModelTests`(7)：Save→Commit→Tag→Push 顺序、DoSave=false、非 git 仓库、提交中取消不再打 tag、异常不逃出 async void、确认取消不执行、无改动提交不谎报 |
| 子进程兜底 | `ChildProcessRegistryTests`(3)：登记后 KillAll 终止、Untrack 后不被误杀、已退出进程安全忽略 |
| 插件扩展 | `NodeConfigRegistryTests`(16)：内置判别符解析、幂等/冲突注册、插件自动登记配置类型、外部配置往返、未知/缺失 `$type` 报错 |
| 组合根 | `PluginHostTests`(2)：共享宿主单例与内置类型齐全、主窗口与编辑器引用同一份类型目录 |
| 插件宿主 | `PluginHostingTests`(6) |
| 回归审计 | `AuditRound2Tests`(28)、`AuditFixTests`(14)、`AsyncRelayCommandTests`(6) |

四个值得注意的做法：

## UI 控件层（单一来源）

界面控件按“资源层 → 控件层 → 视图层”三层组织，视图只负责布局和绑定：

| 层 | 文件 | 内容 |
| --- | --- | --- |
| Token | `RepoForge/Themes/Tokens.xaml` | 颜色、字体、语义色（Success/Warning/Error/Console）、圆角 |
| 控件 | `RepoForge/Themes/Controls.xaml` | 主/次/幽灵按钮、`IconTextButton` 模板、卡片/警告卡/控制台、分隔条、标题栏按钮、排版文字样式 |
| 基础控件 | `RepoForge/Themes/AppTheme.xaml` | Window/WindowChrome、Button 默认、TextBox、ComboBox、CheckBox、ToggleButton、TabItem、Menu/ContextMenu、ListViewItem/ListBoxItem |

约定：

- 窗口 XAML 不再定义 `ControlTemplate`，也不手拼“图标 + 文字”按钮；需要图标按钮时用 `controls:IconTextButton` + `IconTextButtonStyle` / `PrimaryIconTextButtonStyle`。
- 新颜色/字号先加到 Tokens，新控件变体先加到 Controls；视图只引用 `{StaticResource ...}`。
- 当前视图 XAML 的颜色字面量与 `ControlTemplate` 已清零；剩余的局部 `Style` 只用于状态点、节点画布、列表行等域特定展示，基础控件局部 Style 必须 `BasedOn` 全局样式。`ThemeContractTests` 会阻止新增颜色字面量/模板或裸局部样式。

1. **STA 真渲染测试**。`PanelRenderDiagnosticTests` 在专用 STA 线程上真实 `new Window{...}.Show()` + `UpdateLayout()`（`RepoForge.Tests/PanelRenderDiagnosticTests.cs:21-36`），用 20 秒 `Join` 超时把"渲染期死循环"变成失败而不是挂住测试进程；并且断言渲染过程**不会改写**配置（如 `:74-76`），这正是数据驱动面板最容易出的问题。
2. **反射元测试：参数 Key 必须对应配置属性**。属性面板靠 `Config.GetType().GetProperty(def.Key)` 反射读写（`ParameterItemViewModel.cs:148-154`），Key 拼错只会"静默失效"而不报错。所以每个节点类型都有一条守护测试：`MSBuildNodeTypeTests.cs:55-71`、`GitNodeTypeTests.cs:38-54`（覆盖全部 Git 类型）、`ScriptNodeTypeTests.cs:47-63`。新增节点类型时**必须补上这条**。
3. **缺 git 时用 Inconclusive 跳过**。真实仓库用例先在临时目录 `git init`，失败就 `Assert.Inconclusive("环境缺少 git，跳过真实仓库用例。")`（`GitBranchOptionsTests.cs:196`、`:222`、`:247`、`:267`、`:310`；`AuditRound2Tests.cs:347`、`:376`、`:402`）。这样在没装 git 的机器上测试是"跳过"而不是"失败"。
4. **用真实临时目录验证 IO 行为**。`VersionServiceTests` / `RobustnessTests` 都在 `%TEMP%\repoforge-tests\<guid>` 下造真实文件（模板、损坏的 `projects.json`、`.repoforge-template.json`），断言"失败时不留下半成品""模板保持原样""原子写不留 `.tmp`"（`VersionServiceTests.cs:84-123`、`:231-257`；`RobustnessTests.cs:157-199`）。这类断言靠 mock 很难做对。
5. **进程内窗口级测试，不碰真实环境**。`WindowUiTests` 用环境变量把数据根指向临时目录，再真实构造并 `Show()` `MainWindow`，从可视树里找到绑定 `Workspaces` 的 ComboBox 断言选中项与标题联动。它不需要外部 UI 自动化工具，也不会读写真实的 `%LocalAppData%\RepoForge` 或用户工程——这正是"可以自动做 UI 检查，但不影响实际环境"的落地方式。

另：真正启动一次 MSBuild 的端到端测试仍不在范围内（依赖本机 Visual Studio / msbuild），`BuildService` 的进程启动路径主要靠命令行拼装的单元测试与手工验证覆盖。其余节点现在都有真实执行路径的覆盖：脚本（真实 `cmd` 进程）、版本链 + git commit/tag（真实仓库）、Git 命令（临时仓库）；Version 系列类型同样有 Key↔属性元测试（`VersionNodeTypeTests.AllTypes_ParameterKeysMapToRealConfigProperties`，覆盖 `VersionSave` / `VersionRead` / `VersionBump` 三个类型）。
