# 已知缺陷清单

基线：**2026-12-14**，`develop` 分支，提交 `aa74e2c`（发布版本 1.0.1；测试总数 751）。

文中位置写成 `文件:行号`，代码改动后会漂移，请以符号名称为准。

分级口径：

- **P0**：会静默做错事或丢数据，用户从界面上看不出来。
- **P1**：会长时间挂住、或让用户配置静默失效，需要人工绕过。
- **P2**：一致性、卡顿、易用性问题，能用但不舒服。

---

## 本批已修复（2026-12-13）

以下 39 项已在工作区落地并通过测试（290 → 523，构建 0 警告 0 错误）。**不要再把它们当作未解决缺陷**；表里同时写明修复后仍然成立的口径。

| # | 项 | 修复落点（文件:行号） | 现在的行为 / 口径 |
| --- | --- | --- | --- |
| F1 | 构建后脚本现在会执行 | `RepoForge/ViewModels/MainViewModel.cs:360`（`scriptProjects`）、`:566-572`（`ScriptProjectsFor` 纯函数）、`:477-485`（用 `scriptProjects` 建 Scripts 阶段）、`:439`（`buildContext` 补 `OnProjectStatus = ApplyBuildStatus`）、`:574-584`（`ApplyBuildStatus`）、`:487-488`（运行时打印将执行脚本的项目）<br>回归：`RepoForge.Tests/RobustnessTests.cs:52-96` | 既构建又配了 `RunAfterBuild` 脚本的项目，现在也会进入 Scripts 阶段；脚本结果经 `OnProjectStatus` 回写 `ProjectItem.BuildStatus`，收尾统计不再恒为 0。<br>**口径**：Scripts 阶段统一排在**所有**构建波次之后（`:477`），所以是"全部编译完再跑脚本"，不是"每个项目编译完立刻跑"；任一构建阶段失败时该阶段会被跳过（阶段失败语义，`PipelineExecutor.cs:65-76`）。 |
| F2 | 版本写盘不再"伪成功" | `RepoForge/Services/VersionService.cs:117-122`（`ApplyVersion` 无标记时抛 `InvalidOperationException`）、`:128-155`（新增 `TryApplyVersion`）、`:202-222`（`SaveVersion` 写后回读校验）、`:86-107`（新增 `TryParseVersion`）<br>`Plugins/Version/VersionReadNode.cs:35-42`（解析不到版本直接失败，不再用 0.0.0 当哨兵）<br>`Plugins/Version/VersionBumpNode.cs:28-35`（改用可空元组，0.0.0 可正常递增）<br>回归：`RepoForge.Tests/VersionServiceTests.cs:48-123` | 模板里三种标记（`return "x.y.z"` / `{{ 'x.y.z' }}` / `{{ version }}`）都不存在时：`ApplyVersion` 抛异常，`SaveVersion` **不写盘**（测试断言文件保持原样），节点与版本页输出 ✘ 而不是 ✔；写成功后还会回读比对内容。 |
| F3 | 版本链打通（Read → Bump → Save） | `RepoForge/Models/Pipeline/NodeConfigs.cs:207-213`（新增 `VersionSaveNodeConfig.VersionInputKey`）、`:230`（`Clone` 带上该字段）<br>`Plugins/Version/VersionSaveNodeType.cs:66-73`（属性面板新增 "Version Key"）、`:139`（传给节点）<br>`Plugins/Version/VersionNode.cs:18-19`、`:47-59`、`:83-95`（上下文值优先于手填三件套）<br>回归：`VersionServiceTests.cs:175-208`（端到端）、`:211-227`（key 缺失时失败且不写盘） | `VersionSave` 节点填了 `VersionInputKey` 后，会从 `PipelineContext` 取 `(Major, Minor, Patch)` 写盘，`BumpedVersion` 不再是"写进去没人读"。<br>**口径**：不填 key 时仍走面板里的 `Major/Minor/Patch`（`null` = 沿用文件当前值）。 |
| F4 | 编辑器不再把模板原地渲染成死文件（节点侧） | `Plugins/Version/VersionSaveNodeType.cs:148-192`（新增 `BuildRepoFromConfig`）、`:129`（`ResolveRepo` 失败时回退）、`:168`（无模板配置时退回单文件原地写）<br>回归：`VersionServiceTests.cs:231-257` | 仓库根存在 `.repoforge-template.json` 时，按"模板只读 + 写入输出文件"处理，`.j2` 模板保持不变；没有该配置时仍退回单文件原地写。<br>**注意**：这一条只覆盖 `VersionSave` **节点**路径；项目管理对话框里的模板编辑见 **F8**。 |
| F5 | Git 非交互 + 写操作超时 | `RepoForge/Services/GitService.cs:14`（`DefaultWriteTimeoutSeconds = 300`）、`:130-136`（`ApplyNonInteractiveEnvironment`：`GIT_TERMINAL_PROMPT=0` / `GCM_INTERACTIVE=never` / `GIT_PAGER=cat` / `GIT_OPTIONAL_LOCKS=0`）、`:138-160`（`RunGitAsync` 增加 `timeoutSeconds` 与链接取消）、`:175-178`（`WaitForExit()` 排空输出）、`:182-190`（超时/取消时 Kill 并给出明确输出）、`:77`/`:90`/`:98`/`:111`（commit/tag/push 默认 300s）<br>回归：`RobustnessTests.cs:100-111` | `commit` / `tag` / `push` 有 300s 超时，且不再可能停在凭据提示或分页器上；超时会结束整个进程树并打印 `timed out after 300s`。<br>**口径**：主窗口程序化的 `pull` / `fetch` 仍显式 `TimeoutSeconds = 0`（`MainViewModel.cs:662`、`:746`），见 **P2-5**；节点路径的 pull/fetch 超时由 `GitNode.cs:77-81` 自己实现。 |
| F6 | 数值参数约束生效 | `RepoForge/ViewModels/Pipeline/ParameterItemViewModel.cs:279`、`:281`（写入时调用）、`:298-310`（`ClampInt` / `ClampDouble` 按 `Def.MinValue/MaxValue` 夹紧）<br>回归：`RobustnessTests.cs:125-153`（-5 → 10、99999 → 3600、非数字 → 300） | `int` / `double` 参数在写回配置前按 `ParameterDef` 声明的范围夹紧；非数字输入先回退 `DefaultValue` 再夹紧。<br>**口径**：`Step` / `MaxLength` / `Placeholder` / `KeyFieldName` / `ValueFieldName` 已在本批删除，不再有"声明了但不生效"的元数据。 |
| F7 | 持久化容错 | `RepoForge/Services/ProjectConfigService.cs:31-40`（构造可注入目录）、`:48-67`（读损坏 → 改名备份 + `LastError`）、`:69-70`、`:87-88`（`Save` / `SaveSettings` 返回 `bool`）、`:90-107`（临时文件 + 改名原子写）、`:109-122`（`TryBackupCorrupt`）<br>`RepoForge/ViewModels/MainViewModel.cs:845-846`（启动时提示）、`:949`、`:963`、`:967-972`（保存失败只提示一次）<br>回归：`RobustnessTests.cs:157-199` | `projects.json` 损坏时改名为 `projects.json.corrupt-<时间戳>` 并**以空项目列表启动**（不再抛到界面）；写入失败返回 `false` 并在输出面板提示一次，不会让属性 setter 里的保存把界面炸掉。<br>**口径**：`settings.json` 损坏仍静默回默认值（损坏的文件不会被备份，只是不加载）。 |
| F8 | 项目管理器的模板编辑不再无条件回写 | `RepoForge/ViewModels/ProjectManagerViewModel.cs:25-26`、`:85-99`（脏标记 + `LastError`）、`:174-190`（回填时抑制脏标记、只读一次）、`:217-243`（`SaveTemplateContent` 改返回 `bool`：无改动不写、不凭空创建空模板、写失败记录错误）、`:491-512`（`SaveProfiles` 汇总各仓库错误）<br>`RepoForge/ViewModels/MainViewModel.cs:284`（把保存错误输出到面板）<br>回归：`RobustnessTests.cs:211-235` | 打开项目管理器点「确定」不再重写未改动的模板，也不会在仓库里创建空的 `CI/version.h.j2`；模板写失败不再被 `catch {}` 吞掉，而是在输出面板提示。<br>**口径**：仍以"打开对话框时读到的内容"为基准做脏判断，编辑期间被外部工具改动同一文件时的合并策略没有做。 |
| F9 | `git commit` 不再卷走无关的已暂存文件 | `RepoForge/Services/GitService.cs`（`CommitAsync`：`diff --cached --quiet -- <path>` 与 `commit -m … -- <path>` 都限定到目标文件）<br>回归：`RobustnessTests.CommitAsync_DoesNotSweepOtherStagedFilesIntoTheCommit`（真实仓库：先暂存无关文件，再提交版本文件） | 提交只包含目标文件；用户先前 `git add` 的其它文件保持暂存状态不变。<br>**口径**：`FilePath` 留空时按仓库根 `.` 提交（等价于"提交全部已暂存/已跟踪改动"），这是既有配置语义。 |
| F10 | 编辑器补齐 Summary / 并行设置 / 外部插件 | `RepoForge/ViewModels/Pipeline/PipelineWindowViewModel.cs`（`OnStepStatus` 真正更新步骤状态 + `SettleSteps` 收尾；构造时 `LoadFromDirectory`；按 `Canvas.ExecutionMode/MaxParallelism/ContinueOnFailure` 建阶段）<br>`RepoForge/Models/Pipeline/PipelineCanvasModel.cs`（执行设置随模板序列化）<br>`RepoForge/Views/Pipeline/PipelineWindow.xaml`（工具栏模式/并发/失败继续控件 + 底部 Summary 标签页）<br>回归：`PipelineTemplateRunTests`（往返/旧模板回退）、`PanelRenderDiagnosticTests.PipelineEditorWindow_RendersWithRunSettingsAndSummaryTab`（STA 真加载窗口） | 编辑器能显示阶段/任务/步骤三级状态，同层可并行，外部插件与主窗口一致。<br>**口径**：模板级设置作用于**每个拓扑层**，不是逐阶段单独配置。 |
| F11 | 主窗口可直接运行模板 | `RepoForge/ViewModels/MainViewModel.cs`（`RunTemplateFileAsync`：浅校验 → 拓扑分层 → 按节点类型建节点 → 执行；工具栏「▶ 模板」）<br>回归：`PipelineTemplateRunTests`（端到端写版本文件、成环拒绝、未注册类型跳过） | 不必先打开编辑器；运行时使用主窗口的活工程集合与分项目输出，Summary 树与运行历史都会记录。<br>**口径**：模板运行不设置 `OnProjectStatus`（同一回调无法同时正确映射 Build 与 Git 状态），因此脚本节点不会刷新左列表徽标；MSBuild / Git 节点仍会直接写自己的状态。 |
| F12 | 编辑器运行中可取消 | `RepoForge/ViewModels/Pipeline/PipelineWindowViewModel.cs`（CTS 提为字段、`StopCommand`、取消后状态显示 `Cancelled`；结束时释放 CTS）<br>`RepoForge/Views/Pipeline/PipelineWindow.xaml`（Run 旁新增 Stop，`IsEnabled` 绑 `IsExecuting`）<br>回归：`PipelineTemplateRunTests.EditorStop_CancelsRunningPipelineAndReportsCancelled`（假节点无限等待 → Stop → 10s 内结束且状态为 Cancelled） | 长任务不必再等或强杀进程；取消语义与主窗口一致（取消不算成功）。 |
| F13 | 工作区收尾 | `RepoForge/ViewModels/MainViewModel.cs`（切换/新建/删除的运行中保护纳入 `VersionVM.IsRunning`；📁 `OpenWorkspaceFolderCommand`；运行历史窗口标题带工作区名）<br>`RepoForge/Views/WorkspaceNameWindow.xaml`（名称输入对话框）<br>`RepoForge/Services/RunHistoryService.cs`（`Append` 加锁、写盘改临时文件 + 改名）<br>回归：`PanelRenderDiagnosticTests.WorkspaceNameWindow_RendersWithoutXamlErrors` | 版本页批量 Apply 期间切工作区会被拒绝，不会把正在用的 VM 清掉；能一键打开工作区目录；运行历史写入不会因并发/半写损坏。 |
| F14 | 工作区打磨与分支枚举上限 | `RepoForge/Services/WorkspaceService.cs`（`List()` 按显示名排序）<br>`RepoForge/ViewModels/MainViewModel.cs`（`RefreshWorkspaceList` + ⟳：重新扫描目录、按 Id 保持选中项）<br>`RepoForge/Services/GitService.cs`（`ListBranches` / `ListRemotes` 加 `EnumerationTimeoutSeconds = 5`）<br>回归：`WorkspaceServiceTests.List_SortsByDisplayName`、`MainViewModel_RefreshWorkspaceList_PicksUpExternallyCreatedWorkspace` | 工作区按名称展示、手工拷入后无需重启即可看到；分支下拉不再可能无限冻住 UI（最多阻塞 5s）。 |
| F15 | 可自动做 UI 检查且不影响真实环境 | `RepoForge/Services/WorkspaceService.cs`（`REPOFORGE_DATA_ROOT` / `REPOFORGE_LEGACY_ROOT` 覆盖数据根）<br>`RepoForge/MainWindow.xaml.cs`（`internal MainWindow(MainViewModel)` 注入）<br>`RepoForge.Tests/WindowUiTests.cs`（真实 `MainWindow` + 临时数据根：标题、下拉选中项、迁移落点） | `dotnet test` 就能跑真实 WPF 窗口级检查，全程只读写 `%TEMP%\repoforge-tests\<guid>`，不碰真实 `%LocalAppData%\RepoForge` 与用户工程。 |
| F16 | 枚举改字符串落盘，旧模板数字仍兼容 | `RepoForge/Models/Pipeline/PipelineNodeModel.cs`、`RepoForge/Pipeline/PipelineStage.cs`（`[JsonConverter(typeof(JsonStringEnumConverter))]`）<br>回归：`SerializationCompatibilityTests`（5 例：字符串写出、数字读入、数字模板保存升级、settings 兼容、执行设置往返）、`WindowUiTests.PipelineEditor_LoadsLegacyNumericTemplate_AndSavesStringKinds` | 新模板写 `"Kind": "VersionSave"`，旧模板 `"Kind": 8` 照常载入并在下次保存时升级；枚举可以自由重排/插值，不再"静默变类型"。 |
| F17 | 节点配置类型可动态注册（外部插件可自定义） | `RepoForge/Models/Pipeline/NodeConfig.cs`（去掉 `[JsonDerivedType]`，改 `[JsonConverter(typeof(NodeConfigConverter))]`）<br>`RepoForge/Models/Pipeline/NodeConfigRegistry.cs`（判别符 ↔ 类型映射，内置 9 种静态登记）<br>`RepoForge/Models/Pipeline/NodeConfigConverter.cs`（写 `$type` + 按注册表读）<br>`RepoForge/Pipeline/INodeType.cs`（可选 `ConfigType`）<br>`RepoForge/Plugins/PluginLoader.cs`（注册节点类型时自动登记配置类型，失败不阻断加载）<br>回归：`NodeConfigRegistryTests`（15 例）、`WindowUiTests.PipelineEditor_LoadsExternalPluginConfigType`（真实窗口载入自定义 `$type`） | 外部插件的 `NodeConfig` 子类现在能正常保存/载入；未知判别符会明确报"未知的节点配置类型"，不再静默丢节点。<br>**口径**：同一配置类型被多个判别符登记时，序列化使用**先登记**的判别符（确定但依赖注册顺序）。 |
| F18 | 插件宿主收敛为共享单例 | `RepoForge/Plugins/PluginHost.cs`（`PluginHost.Shared`：内置插件 + 目录扫描 + `NodeTypeCatalog` 快照）<br>`MainViewModel` / `PipelineWindowViewModel` 均引用共享宿主（编辑器测试仍可注入独立 loader）<br>回归：`PluginHostTests`（2 例）、`WindowUiTests.MainWindowAndEditor_ShareThePluginHost` | 外部 DLL 只加载一次（一个 ALC），两个窗口的类型目录引用同一实例；新增内置插件只需改 `PluginHost` 一处。<br>**口径**：目录仍是启动快照，运行期注册新类型需要重启。 |
| F19 | Git 分支下拉异步加载，不再阻塞 UI | `RepoForge/Pipeline/INodeType.cs`（可选 `GetOptionsAsync`）<br>`RepoForge/Plugins/Git/GitNodeType.cs`（同步只读缓存/占位、后台枚举、同一仓库共享 in-flight Task）<br>`RepoForge/ViewModels/Pipeline/ParameterItemViewModel.cs`（异步 provider、版本号丢弃过期结果、占位项 `IsPlaceholder` 不参与回退、UI 线程回投、集合跨线程同步）<br>`RepoForge/Services/GitService.cs`（stderr 不再被当成分支、并发回调加锁）<br>回归：`AsyncOptionsTests`（7 例，含"占位不清空用户分支"）、`GitOptionsWindowTests`（真实窗口 + 真实仓库：选中不阻塞、下拉异步填充） | 选中 Git 节点不再因为 `git for-each-ref` 卡住界面；分支结果后台回填，配置值不会被占位项清空。<br>**口径**：同步路径仍会做一次 `Directory.Exists`（本地盘可忽略，慢 UNC 上仍有一次探测）。 |
| F20 | 运行历史改内存 + 防抖后台写 | `RepoForge/Services/RunHistoryService.cs`（内存缓存、400ms 防抖合并、临时文件 + 改名、写失败置回 dirty、`Flush()` 等待在途快照、快照版本号防旧覆盖新、`Load()` 返回深拷贝快照）<br>`RepoForge/ViewModels/MainViewModel.cs`（切换工作区前 / 退出前 `Flush()`）<br>回归：`RunHistoryServiceTests`（10 例：内存即时、Flush 落盘、200 条截断、并发 Append、防抖写盘、Flush 后重启循环、写失败重试、并发 Flush 一致） | 运行时不再在 UI 线程写 JSON；关闭/切换前能确定性落盘；写失败不会永久停写。<br>**口径**：首次 `Append`/打开历史窗口仍会同步读一次文件（几十 KB）；被取消运行的收尾记录在“取消后立刻关窗”的窗口内仍可能丢。 |
| F21 | 审查低风险项收尾 | `RepoForge/Plugins/Git/GitNodeType.cs`（分支缓存上限 32，避免逐字输入导致无界增长）<br>`RepoForge/Services/GitService.cs`（`RunGitAsync` 用两条流的 EOF + 2s 有界等待取代无参 `WaitForExit`；分支/远端解析前先取快照）<br>回归：`RunHistoryServiceTests` 的并发/失败用例间接覆盖；Git 输出排空由现有 `CommitAsync` 消息往返用例覆盖 | 孙进程持有管道时不再永久挂住调用方；最后几行输出仍尽量排空；分支缓存不会无界增长。<br>**口径**：EOF 等待超时后可能丢最后几行（有界优先于完整）。 |
| F22 | 程序化 Git Pull/Fetch 超时可配置 | `RepoForge/Models/ProjectConfig.cs`（`AppSettings.GitTimeoutSeconds`，默认 0 = 不超时）<br>`RepoForge/ViewModels/MainViewModel.cs`（属性夹紧 0..3600、按工作区持久化、pull/fetch 传给 `GitNodeConfig.TimeoutSeconds`）<br>`RepoForge/MainWindow.xaml`（工具栏「超时:」输入框）<br>回归：`GitTimeoutSettingTests`（2 例：默认/夹紧/持久化/恢复）、`SerializationCompatibilityTests.AppSettings_GitTimeout…`、`WindowUiTests.MainWindow_GitTimeoutBox_BindsAndWritesBack` | 用户可在工具栏给程序化 pull/fetch 设超时；默认仍为 0（不超时），不改变历史行为。<br>**口径**：节点编排里的超时仍由各节点配置决定，与此设置无关。 |
| F23 | 工程管理器的模板编辑不再被跳过 | `RepoForge/ViewModels/ProjectManagerViewModel.cs`（`SaveProfiles` 按仓库分组、以真正改过的工程为 owner；无改动时不写 profile；每个工程都尝试保存模板内容；新增脚本默认空路径）<br>回归：`PersistenceRegressionTests`（同仓库第二个工程的模板编辑、无改动不写 profile、AddScript 默认空路径） | 同一仓库多个工程时，非首个工程里的模板编辑/路径选择不再静默丢失；打开工程管理器点确定不再给未配置的仓库凭空写 `.repoforge-template.json`。 |
| F24 | 勾选与单工程配置会落盘 | `RepoForge/ViewModels/MainViewModel.cs`（`OnProjectPropertyChanged` 纳入 `IsSelected` / `SelectedConfiguration`；批量全选/全不选/反选与 Build/Rebuild 批量设置只写一次）<br>回归：`PersistenceRegressionTests.MainViewModel_SelectionAndConfiguration_PersistAcrossRestart` | 只切勾选或 Configuration 后重启不再回退；批量操作不会逐项触发几十次写盘。 |
| F25 | 版本页加载可失败、可作废 | `RepoForge/ViewModels/MainViewModel.cs`（`try/catch` + `[ERROR]` 输出、失败清空 `_lastLoadedProjectNames` 允许重试、`_versionLoadGeneration` 代际令牌 + 工作区校验、工程管理器确定后重置版本页） | 目录被删/无权限时不再成为未观察异常导致版本页空白；加载途中切工作区不会把旧仓库列表赋给新工作区（避免 Apply/tag 打到别的仓库）。 |
| F26 | 运行页操作期间禁用会互相干扰的命令 | `RepoForge/ViewModels/MainViewModel.cs`（`IsAnyOperationRunning` = 构建/Git/版本页批量操作；Build/Git/RunTemplate/工程管理器统一用它）<br>回归：`MainViewModel_RefusesSwitchWhileRunning`（切换工作区路径） | 版本页批量 Apply 时不能再点 Build/运行模板/工程管理器，避免同仓库并发写版本文件或提交。 |
| F27 | VersionSave 不再改共享版本信息 | `RepoForge/Models/RepoVersionInfo.cs`（`Clone()`）<br>`RepoForge/Plugins/Version/VersionSaveNodeType.cs`（建节点时复制）<br>回归：`VersionNodeTypeTests`（显式三件套/显式 0 断言节点自己的仓库值，且共享实例不变） | 运行含显式版本号的模板不再悄悄改掉版本页正在显示的数字，也不会出现两个节点互相覆盖。 |
| F28 | 同名工程不再让程序崩溃 | `RepoForge/ViewModels/MainViewModel.cs`（构建/波次的 `ToDictionary` 改 GroupBy；详情窗口与 VM 改按 **ProjectItem 实例**索引）<br>`RepoForge/ViewModels/ProjectManagerViewModel.cs`（依赖环检测的字典改 GroupBy）<br>回归：`MainViewModelScriptRunTests.BuildCommand_DuplicateProjectNames_RunsBothWithoutCrashing` | 不同目录下存在同名工程时，构建不再抛「已添加了具有相同键的项」，两个工程的脚本都会执行；双击工程打开的也是它自己的详情窗口。<br>**口径**：依赖关系仍按名字匹配，同名工程的依赖语义依然有歧义（见 P2）。 |
| F29 | 运行标志不再可能永久卡住 | `RepoForge/ViewModels/MainViewModel.cs`（Build / Git Pull / Git Fetch 的 `IsBuilding`/`IsGitRunning` 与 CTS 移到所有建节点之后、`try` 之前） | 内置节点类型缺失或插件异常导致建节点抛错时，界面不会永久显示“运行中”、所有按钮保持禁用。 |
| F30 | 工作区新建/重命名失败可见 | `RepoForge/Services/WorkspaceService.cs`（保留设备名回退 `workspace`；`WriteWorkspaceFile` 返回失败；重命名失败返回 false）<br>`RepoForge/ViewModels/MainViewModel.cs`（新建失败写入输出面板） | 名称非法/目录不可写时给出可见错误，而不是弹全局未处理异常框；重命名写盘失败不会再假装成功。 |
| F31 | 版本页批量操作可测、异常/取消安全 | `RepoForge/Services/IGitService.cs`（`GitService` 实现，`VersionManagerViewModel` 可注入假实现）<br>`RepoForge/ViewModels/VersionManagerViewModel.cs`（`RunExclusive` 捕获异常并释放 CTS；提交/取消后不再继续打 tag 或 push）<br>回归：`VersionManagerViewModelTests`（6 例：顺序、DoSave=false、非 git、提交中取消、异常、确认取消） | git 异常不会从 `async void` 命令逃逸成未观察异常；取消后不会在用户不知情时继续打 tag/push；批量顺序（Save→Commit→Tag→Push）被测试锁定。 |
| F32 | 提交结果三态，不再把“无改动”谎报为已提交 | `RepoForge/Services/IGitService.cs`（`GitCommitResult`：Committed / NothingToCommit / Failed）<br>`RepoForge/Services/GitService.cs`（`CommitAsync` 返回三态）<br>`RepoForge/Plugins/Git/GitCommitNode.cs`、`RepoForge/ViewModels/VersionManagerViewModel.cs`（分别展示三种结果）<br>回归：`AuditRound2Tests`（无改动 = NothingToCommit）、`VersionManagerViewModelTests.Apply_NothingToCommit_DoesNotClaimCommitted` | 日志不再同时出现 “No staged changes” 和 “✔ Committed.”；用户能区分“真的提交了”和“版本号没变、没产生提交”。 |
| F33 | 退出时强制终止在途子进程 | `RepoForge/Services/ChildProcessRegistry.cs`（登记/解除登记/KillAll，能杀进程树）<br>`BuildService`、`ScriptService`、`GitService`（启动后登记、结束时解除）<br>`RepoForge/MainWindow.xaml.cs`（确认退出 → 等待 3s → KillAll）<br>回归：`ChildProcessRegistryTests`（3 例：KillAll 终止、Untrack 不误杀、已退出安全忽略） | 用户确认退出后，msbuild/git/脚本不会继续留在后台跑（最坏 3s 后强制终止进程树）。 |
| F34 | 旧数据同名工程自动迁移 | `RepoForge/Services/DuplicateNameMigrator.cs`（重命名 + 依赖重映射；同目录 → 最长公共前缀 → 文件顺序；未知/自依赖告警）<br>`RepoForge/Services/ProjectConfigService.cs`（`BackupConfig`）<br>`RepoForge/ViewModels/MainViewModel.cs`（载入时迁移、写盘前备份、开关关闭时只告警）<br>`RepoForge/Models/ProjectConfig.cs`（`AutoMigrateDuplicateProjectNames`，默认 true）<br>回归：`DuplicateNameMigrationTests`（12 例：后缀/大小写/冲突、同目录/前缀选择、未知/自依赖、幂等、备份、开关、集成） | 旧 `projects.json` 里的重名工程会被唯一化并写回，依赖同步重映射；无重名时零写入，备份失败时不动原文件。<br>**口径**：运行历史里的旧工程名不迁移（历史是事实记录）。 |
| F35 | 节点颜色改由类型元数据驱动 | `RepoForge/Models/Pipeline/PipelineNodeModel.cs`（`Color`，不落盘）<br>`RepoForge/ViewModels/Pipeline/PipelineCanvasViewModel.cs`（节点/工具箱取 `INodeType.Color`，工具箱背景自动向白混合）<br>`PipelineCanvasView.xaml` / `PipelineWindow.xaml`（删除 Kind 触发器，绑定 Color/Background）<br>回归：`PipelineCanvasViewModelTests.Toolbox_AndNodes_UseTypeColorMetadata` | 新增节点类型不再需要在 2 处 XAML 补配色；GitCommit/GitTag/GitPush/VersionRead/VersionBump 在画布与工具箱中不再错误显示为“构建绿”。 |
| F36 | 插件卸载时同步注销配置判别符 | `RepoForge/Models/Pipeline/NodeConfigRegistry.cs`（`Unregister`）<br>`RepoForge/Plugins/PluginLoader.cs`（`UnregisterNodeType` 同时撤销 `$type` 注册）<br>回归：`NodeConfigRegistryTests.UnregisterNodeType_ReleasesConfigDiscriminator_ForHotReload` | 热重载同名判别符的新版插件不再因“判别符被占用”而静默失效；旧注册表也不再拖住可卸载 ALC。 |
| F37 | 输出面板样式收敛到共享资源字典 | 新增 `RepoForge/Themes/OutputPanel.xaml`（`OutputItemStyle` + `OutputLineTemplate`）<br>`MainWindow.xaml`、`Views/ProjectDetailWindow.xaml` 改为引用；版本页输出补上错误/成功/警告染色<br>回归：`WindowRenderSmokeTests` 真实渲染全部窗口 | 三份重复样式变一份；版本页输出不再与主输出/详情窗口配色不一致。 |
| F38 | 注销主判别符后序列化不再指向失效 `$type` | `RepoForge/Models/Pipeline/NodeConfigRegistry.cs`（`Unregister` 在移除 backing 判别符时把反向映射改指到仍存活的别名）<br>回归：`CoveragePipelineTests.Unregister_PrimaryDiscriminator_RepointsSerializationToRemainingAlias` | 同一配置类型有多个判别符时，注销主判别符后插件仍能正确序列化（不会写出读不回来的 `$type`）。 |
| F39 | 空 `<Configurations>` / `<Platforms>` 回退默认 | `RepoForge/Services/ConfigurationReader.cs`（空配置列表回退 `Debug|Any CPU`/`Release|Any CPU`，空平台回退 `Any CPU`）<br>回归：`CoverageServicesTests.Read_Csproj_EmptyConfigurationsOrPlatforms_FallsBackToSaneDefaults` | 老工程写了空元素时，界面的配置下拉不再为空。 |

---

## 2026-12-14 收尾修复

| # | 项 | 修复落点 | 现在的行为 / 口径 |
| --- | --- | --- | --- |
| S1 | 真实用户打开编辑器会看到 3 个示例节点 | `PipelineWindowViewModel` 的 `addDemoNodes` 默认改为 `false`；测试显式 opt-in；`PipelineWindow.xaml` 增加不拦截命中的空态引导 | 生产打开是空画布，空态提示从左侧工具箱拖入或右键添加；示例节点只用于测试 |
| S2 | 两个实例同时写同一工作区，后保存覆盖 | 新增 `Services/SingleInstanceGuard.cs`；`App` 启动先占 `Local\RepoForge.SingleInstance`，第二实例用 Fluent 对话框提示后 `Shutdown(0)`；`App.xaml` 移除 `StartupUri`，持锁后手动创建主窗口 | 同一 Windows 登录会话只允许一个实例；不同会话（RDP）可各一个；第二实例不会闪主窗口，但也不会前置已有窗口 |
| S3 | `MainViewModel` 内重复构建规划，难以单测 | 新增 `Services/BuildPlanner.cs`（`BuildPlan`/`Create`/`SelectForBuild`/`ScriptsOnlyFor`/`ScriptProjectsFor`/`OrderForBuild`/`BuildWaves`/`ApplyBuildStatus`）；`BuildAsync` 只保留确认、建节点、执行、收尾 | 纯规划可独立测试；`MainViewModel` 约 1851 行（S4 后），执行语义/确认文本/wave 名称保持不变 |
| S4 | Build/Template/Git 三条路径重复 CTS/状态/计时/清理 | `Services/RunCoordinator.cs` 统一生命周期；MainViewModel 使用 `_runCoordinator.RunAsync`，删除 `_cts`/状态字段/计时方法 | `MainViewModel` 约 1851 行；Template 现在也有每秒状态计时；取消/异常仍保证清理 |
| S5 | 外部插件依赖 DLL 放子目录时无法解析 | 新增 `Plugins/PluginLoadContext.cs`，插件主 DLL 仍只扫顶层，依赖在插件目录及子目录确定性探测；宿主/框架共享、路径穿越防护 | 带依赖的外部插件可加载；同依赖多版本仍只留一个（文档化限制） |
| S6 | 第二实例只提示，不激活已有窗口 | 命名管道 server/client；第二实例先 `TryActivate`，成功静默退出，失败才提示；第一实例恢复/前置窗口 | 最小化恢复 + 抢前台；管道未就绪/旧版本回退提示 |
| S7 | 编辑工程必须打开模态工程管理器 | 新增 `Views/ProjectInspectorEditorView` + `ProjectInspectorViewModel`，主窗口「详情」右侧内联支持依赖增删、脚本增删/路径/参数、模板编辑、Save/Cancel/脏保护 | 常用编辑不阻塞主窗口；切工程/关窗/工作区切换有未保存确认；模态工程管理器保留为高级入口 |
| S8 | 命令与快捷键不可发现 | 新增 `CommandPaletteWindow` / `CommandPaletteViewModel` / `ShortcutHelpWindow`；Ctrl+K 命令面板、F1 快捷键帮助，复用现有 ICommand | 搜索/上下/Enter/Esc；不可执行命令置灰但不隐藏 |
| S9 | 运行状态只在窗口内可见 | `TaskbarProgressService` 接入 MainWindow；运行中 Indeterminate，RunFinished 成功 Normal/失败 Error/取消 None，2s 复位 | 最小化时任务栏仍可见运行状态；连续运行不残留；不改变 RunCoordinator 语义 |
| S10 | 工作区下拉显示 `RepoForge.Services.WorkspaceInfo` 类型名 | 自定义 ComboBox 模板下 `DisplayMemberPath` 没有生成选择框模板，改为显式 `ItemTemplate` 绑定 `Name` | 工作区显示名称；主窗口集成测试锁定不出现类型名 |
| S11 | 运行历史只能看，不能管理 | `RunHistoryService.Clear/Export`；VM 搜索/状态筛选/Clear/Export；窗口搜索框/筛选/按钮/无匹配空态 | 清空确认、导出 JSON/CSV、过滤后导出所见即所得 |
| S12 | 运行结束只有运行中任务栏，无成功/失败结果 | `MainViewModel.RunFinished/LastRunResult`；MainWindow 成功/失败/取消三态 + 2s 复位，连续运行令牌防旧回调 | 成功 Normal、失败 Error、取消 None；8 个主窗口集成测试 |
| S13 | 无系统通知 | `RunNotificationService` + WinForms NotifyIcon sink，默认关闭；`NotifyOnRunComplete` 按工作区持久化；仅窗口非活动/最小化通知 | 设置抽屉开关；成功/失败/取消文案；托盘资源退出释放 |
| S14 | 无深色/高对比度主题 | `Tokens.Light/Dark/HighContrast` 同键字典 + `ThemeService` 运行时切换；`AppSettings.ThemeMode`；关键对比度 ≥4.5:1 | 不重启切换、已有/新窗口生效；设置抽屉主题下拉 |
| S15 | 无系统化可访问性 | 10 个非主窗口 + MainWindow/命令面板/帮助/Inspector 补 AutomationProperties、TabNavigation、FocusVisualStyle；主窗口 96 Name/81 Id；打开 Inspector 真实 `Keyboard.Focus` 进入面板，关闭回工程列表 | 扫描无未命名交互控件；真实键盘焦点进入/返回测试 |
| S16 | 无 golden 视觉回归 | 5 张基线（MainWindow Light/Dark、Inspector、RunHistory、CommandPalette），0.5% 像素差阈值 + 单像素上限；`REPOFORGE_UPDATE_GOLDEN` 更新 | 固定 96 DPI/`C:\RepoForgeGolden` 显示路径，不含用户名/%TEMP%；字体版本仍为机器相关已知代价 |
| S17 | 构建 300 秒被硬超时误杀 | 主窗口 `BuildTimeoutSeconds`（默认 0 = 不超时，0..3600，按工作区持久化）；`BuildConfigFor` 传入；MSBuild 节点默认也改为 0（可设 10..3600） | 设置抽屉「构建超时(秒)」；0 = 不超时；旧模板显式 300 保留 |

回归：`PipelineEmptyCanvasTests`(3)、`SingleInstanceGuardTests`(7)、`BuildPlannerTests`(8)、`RunCoordinatorTests`(10)、`PluginLoadContextTests`(10)、`SingleInstanceActivationTests`(8)、`CommandPaletteTests`(14)、`TaskbarProgressServiceTests`(14)、`MainWindowIntegrationTests`(8)、`ProjectInspectorEditorTests`(18)、`RunHistoryManagementTests`(15)、`RunNotificationServiceTests`(15)、`ThemeModeTests`(17)、`MainWindowAccessibilityTests`(7)、`AccessibilityTests`(9)、`GoldenImageTests`(6)、`BuildTimeoutSettingTests`(2)，以及更新后的 `BuildWavesTests` / `RobustnessTests` / `CoverageUiTests`。

---

## P0

当前没有已知 P0。原先唯一的 P0（项目管理器无条件回写模板、会凭空创建空模板）已在 **F8** 修复。

---

## P1

当前没有已知 P1。关闭窗口的运行中确认已补齐。

---

## P2

当前没有已知 P2。

2026-12-14 收尾的 3 项 P2 与回归：

| # | 原问题 | 修复后口径 | 回归 |
| --- | --- | --- | --- |
| P2-9 | 混合模板命中第一个标记就返回，`{{ version }}` 可能残留却报成功 | `TryApplyVersion` 依次替换 C++ `return`、Jinja 字面量、`{{ version }}`；任一命中即返回 true，混合模板全部替换 | `VersionServiceTests.TryApplyVersion_ReplacesAllMarkersInMixedTemplate` / `...RegardlessOfOrder` |
| P2-10 | 保存脚本时丢弃界面上不可见配置的 `Arguments` | `ScriptEntryViewModel` 保留所有未展示配置的参数；清空当前行只删除该配置，其他配置原样回写 | `CoverageServicesTests.ToScriptEntry_PreservesArgumentsForConfigurationsHiddenFromTheEditor` / `...BlankVisibleRowRemovesOnlyThatConfiguration` |
| P2-11 | `WorkspaceService.Create(name, preferredId)` 的 `preferredId` 未校验 | `preferredId` 也走 `Slug` + 保留名回退，`..\x`/`a:b`/`CON` 都不会逃出 `workspaces` 目录 | `WorkspaceServiceTests.Create_WithPreferredId_SanitizesPathSeparatorsAndTraversal` |

---

## 设计层面的隐患

这一节不是 bug，是"下一步会绊住人"的结构问题。

### ~~D1~~（已解决）

`NodeConfig` 的 `[JsonDerivedType]` 封闭白名单已替换为 `NodeConfigConverter` + `NodeConfigRegistry`（F17）：内置类型静态登记，外部插件由 `INodeType.ConfigType` 自动登记。判别符仍与历史 `$type` 一致，旧模板无需迁移。剩余注意点：同一配置类型被多个判别符登记时序列化用先登记的那个。

### ~~D2~~（已解决）

`PipelineNodeKind` 与 `StageExecutionMode` 已加 `[JsonConverter(typeof(JsonStringEnumConverter))]`：新文件写字符串，旧文件里的数字仍可读入，保存时自动升级（`SerializationCompatibilityTests` + `WindowUiTests.PipelineEditor_LoadsLegacyNumericTemplate_AndSavesStringKinds` 覆盖）。枚举现在可以自由重排/插值。

### ~~D3~~（已解决）

插件宿主已收敛为 `PluginHost.Shared`（F18），两个窗口共用同一份 `PluginLoader` 与 `NodeTypeCatalog`。剩余注意点：目录是启动快照，运行期注册新类型不会自动出现在工具箱里。

### ~~D4 / D5~~（已解决）

原来的 D4（编辑器不加载外部插件）与 D5（编辑器 Summary 没有 XAML 绑定、`OnStepStatus` 空实现）已在本批 **F10** 修复：编辑器构造时扫描 `plugins\`，底部新增 Summary 标签页，步骤状态实时更新。设计层面剩下的只有 **D3（两处组合根）**——它仍然意味着插件注册要改两处。

---

## 已确认的死代码 / 空转元数据

当前已确认的死代码/空转元数据为空（下方「已移除」逐项列出清理结果）。

已从本清单移除的项：

- `BumpedVersion` 无人消费（本批 F3 已打通 Read → Bump → Save，`VersionSaveNodeConfig.VersionInputKey` 会读它，见 `NodeConfigs.cs:207-213`）。
- `VersionNodeParams.TargetVersion` 死字段（本批已删除；版本号现在只来自「上下文 key」或节点创建时写入的 `RepoVersionInfo`）。
- 两个空 `ICommand`（`DeleteSelectedNodeCommand` / `ClearCanvasCommand`）：本批已删除，删除/清空继续走 code-behind。
- `VersionService` 注释里的 `TemplateProfile.Targets`：本批已修正为不存在的描述。
- `BuildService.BuildProjectAsync(string, ...)` 兼容重载、`SingleProjectBuildNodeParams.OnScriptOutput`：本批已删除（零调用点）。
- `PropertyValueType.KeyValuePairs` 与 `ParameterDef.KeyFieldName/ValueFieldName`：本批已删除（没有任何编辑器实现，也没有任何节点类型声明）。
- `ParameterDef.Placeholder/MaxLength/Step`：本批已删除（无读取者；`Step` 的 3 处赋值一并移除）。

---

## 验证状态

- **基线**：`develop` 分支，提交 `aa74e2c`（2026-12-14；发布版本 1.0.1）。
- **构建与测试**：本清单编写后由主代理运行确认：`dotnet build` 0 警告 0 错误，`dotnet test` **751 通过 / 0 失败**（2026-12-14）。静态统计与之吻合（76 个测试文件，718 个 `[TestMethod]` + 34 个 `[DataRow]`，其中 1 个 `[TestMethod]` 自带 4 个 `[DataRow]`，故用例数 = (718 − 1) + 34 = 751）。
- **核实方式**：P0/P1/P2 与两节设计隐患的每一条都通过阅读上述 `文件:行号` 处的源码确认；没有一条来自运行期观察或日志。P2-9/P2-10/P2-11 已在本轮修复并补回归。
- **明确标注「待复核」的项**：
  1. 外部插件的自定义 `NodeConfig` 子类在反序列化时的具体异常类型与消息（D1）。
  2. `Version` 系列节点类型是否也有"参数 Key ↔ 配置属性"的反射元测试（只在 MSBuild / Git / Script 三处确认到）。
- **未列入本清单但可留意**：`PipelineExecutor` 会在任何节点执行前预建 Summary 树并调用 `OnNodeBegin`（`PipelineExecutor.cs:31-43`），因此编辑器里"运行一开始所有节点都显示执行中"。这是设计选择而非缺陷，但会影响用户对进度的判断。
