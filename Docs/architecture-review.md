# RepoForge 架构评审（2026-12-13）

> 范围：`develop` @ `33b6b0d`，137 个 C# 文件（约 23k 行）、12 个 XAML（约 2.7k 行）、42 个测试文件 / 439 用例。
> 方式：独立只读评审 + 结构度量；结论按「先修什么」排序，而不是罗列所有可改点。

> **2026-12-14 后续进展**：`BuildPlanner` 已从 `MainViewModel` 抽出（`Services/BuildPlanner.cs`），`RunCoordinator` 统一了 Build/Template/Git 生命周期（`Services/RunCoordinator.cs`），`MainViewModel` 约 1851 行；编辑器生产路径默认空画布；单实例保护已含窗口激活；外部插件依赖可由 `PluginLoadContext` 解析；主窗口已加内联完整 Inspector、命令面板、任务栏结果/系统通知、深色/高对比主题、可访问性与 golden 回归。本文下方的 1796 行、示例节点行为等度量保留为当时评审快照。

## 1. 总体判断

**执行内核是合格的声明式插件化设计**：`INodeType` 一份声明同时驱动工具箱、属性面板、校验、建节点与序列化；`NodeConfigRegistry` 支持动态 `$type` 与旧模板别名；`PipelineExecutor` 的阶段/波次/取消语义清晰；测试密度（真实 WPF 窗口、真实 `cmd`/`git` 进程、STA 渲染）高于同规模工具项目。

**瓶颈不在“能不能扩展”，而在宿主层**：

1. `MainViewModel` 1796 行，同时承担工作区、项目持久化、4 条运行路径、版本页联动、Summary 投影、输出面板、窗口打开 —— 同一段“CTS + 清屏 + 计时 + 收尾 + 历史”生命周期写了 4 遍。
2. 没有任何 `Themes/`/`Styles/` 资源层：输出面板样式 3 份、状态色 2 套、`StatusDot` 2 份、图标 pack URI 4 处；新增节点类型还要在 2 处 XAML 手工补配色。
3. 少量“元数据空转 / 注册泄漏”：节点 `Color` 已声明但 XAML 不用；`NodeConfigRegistry` 无注销导致插件热卸载失效（本轮已修）。

## 2. 结构度量

| 文件 | 行数 | 角色 |
| --- | ---: | --- |
| `ViewModels/MainViewModel.cs` | 1796 | 工作区 + 项目 + 4 条运行路径 + Summary + 输出 |
| `ViewModels/ProjectManagerViewModel.cs` | 564 | 工程管理器（列表/依赖/模板/脚本） |
| `ViewModels/Pipeline/PipelineWindowViewModel.cs` | 546 | 编辑器宿主（画布 + 执行 + Summary） |
| `ViewModels/Pipeline/ParameterItemViewModel.cs` | 487 | 反射驱动的参数编辑 |
| `ViewModels/Pipeline/PipelineCanvasViewModel.cs` | 484 | 画布/拓扑/工具箱 |
| `Services/WorkspaceService.cs` | 426 | 工作区迁移/建删改查 |
| `Services/GitService.cs` | 312 | Git 进程 + 输出排空 |

`MainViewModel`：32 个私有字段、22 个 `ICommand`、58 个方法、9 个 `IPipelineSummaryCallback` 显式实现。它是“宿主组合根 + 编排器 + UI 投影”三合一。

## 3. 值得先修的问题（按收益/风险排序）

### 高

| # | 问题 | 证据 | 建议 |
| --- | --- | --- | --- |
| H1 | `MainViewModel` God class | 见上；`_cts` 新建 ×4、`OutputLines.Clear` ×6、`ClearSummaries()` ×6、`RecordRunHistory` ×4 | 按搬运成本拆：`BuildPlanner`（纯函数，已有 `BuildWavesTests`）→ `SummaryProjection` → `RunCoordinator`（先 Git 两条路径，再 Build） |
| H2 | Summary 回写两套同构代码 | `MainViewModel.cs:1664-1759` 与 `PipelineWindowViewModel.cs:393-535`；同一 `_activeSteps`、同一 5 分支 `OnStepStatus`、同一“残留 Pending 结算” | 抽 `PipelineRunProjector`（持树 + 结算 + 秒表），宿主只保留“节点对象 → 画布/项目状态”的 10~20 行 |
| H3 | 零资源层 | 输出样式 3 份、状态色 2 套、`StatusDot` 2 份、图标 4 处；`#CCCCCC`×24、`#888888`×22 | 建 `Themes/Colors.xaml`、`Themes/OutputPanel.xaml`、`Themes/WindowChrome.xaml`；本轮已抽出 `OutputPanel` |
| H4 | 扩展点“最后一公里”硬编码 | 工具箱/画布各 5 个 `DataTrigger`；`INodeType.Color` 不被 XAML 使用；`Git Operation` 是裸字符串 | 本轮已把节点颜色改为 `Color` 绑定；Git 操作可后续改成操作注册表 |
| H5 | `NodeConfigRegistry` 无注销 | `PluginLoader.UnregisterNodeType` 只清自身集合 | 本轮已修：卸载时同步撤销 `$type`，热重载可用 |

### 中

| # | 问题 | 建议 |
| --- | --- | --- |
| M1 | 错误处理三套策略：顶层吞、执行器转 Fail、30 处空 catch | 引入轻量 `IRunLog`，空 catch 至少写 `[WARN]`；`AsyncRelayCommand` 加 catch |
| M2 | 三套原子写 + 三处非原子写 | 抽 `AtomicFile.WriteJson/WriteText`，统一 UTF-8 无 BOM 与 `JsonSerializerOptions` |
| M3 | 身份策略不一致：部分按实例、部分按 `Name` | 依赖/Summary 逐步改实例或路径键；`GitOnly => !File.Exists(...)` 不要在 getter 里做磁盘 IO |
| M4 | 6 个长方法（`BuildAsync` 175 行、`ExecuteAsync` 140、`ApplySelectedAsync` 120…） | 随 H1/H2 一起拆；魔法字符串 `"CurrentVersion"`/`"BumpedVersion"` 抽常量 |
| M5 | 可测试性：静态调用、对话框硬编码 | 抽 `IPathResolver`/`IConfigReader`/`IVersionService`；对话框沿用 `ConfirmOperation` 的委托先例 |

### 低

- 文档漂移：`Docs/architecture.md` §8 步骤 6 仍写“两处组合根”；`known-issues.md` 基线需随提交更新（本轮已修）。
- ~~`PipelineWindowViewModel(addDemoNodes = true)`~~ ✅ 已修复（2026-12-14）：生产默认空画布，示例节点仅测试显式 opt-in。
- `NodeConfigRegistry` 静态构造 9 条内置登记与 `PluginLoader.RegisterConfigType` 重复（先登记者胜）。

## 4. 本轮已落地

| 改动 | 收益 |
| --- | --- |
| `DuplicateNameMigrator` + `AutoMigrateDuplicateProjectNames` | 旧 `projects.json` 重名工程自动唯一化并重映射依赖；备份、幂等、可关闭 |
| 节点颜色改 `INodeType.Color` 绑定 | 新增节点类型不再改 XAML；5 种节点画布/工具箱配色修正 |
| `NodeConfigRegistry.Unregister` + Loader 联动 | 插件热重载/卸载真正生效，不再拖住 ALC |
| `Themes/OutputPanel.xaml` | 三份输出样式收敛；版本页输出补上状态染色 |
| `PipelineRunProjector`（阶段 1） | 两宿主共享 Run→Phase→Task→Step 投影与结算语义；编辑器只剩画布状态映射，主窗口只剩绑定 |
| Git Pull/Fetch 生命周期合并（阶段 2） | 两条路径合并为 `RunGitOperationAsync`；新增 Git 操作只加一个入口，不再复制 CTS/清屏/历史/收尾 |

## 5. 后续路线（建议顺序）

1. ~~**`PipelineRunProjector`**（H2）~~ ✅ 已完成：新增 209 行投影器，两宿主各删约 100 行；`PipelineProjectorTests` 锁定同序列结果一致与画布状态映射。
2. ~~**`RunCoordinator`**（H1）~~ ✅ 已完成：Build/Template/Git 共用 CTS、状态条、计时器与清理；`WaitForIdle`/`ChildProcessRegistry.KillAll` 退出语义保持不变。
3. **资源层剩余部分**（H3）：状态色/`StatusDot`/窗口图标集中到 `Themes/`。
4. **`BuildPlanner`**（H1）：`BuildWaves`/`ScriptProjectsFor`/`ApplyBuildStatus` 移到服务层，宿主只做 I/O 与状态绑定。

> 测试覆盖：本轮联合 4 个 agent 新增 84 例（服务/模型 36、执行内核 24、UI 15、投影器 9），总数 439 → 523；
> 同时修复了配置注册表“注销主判别符后序列化指向失效 `$type`”与 `ConfigurationReader` 空 `<Configurations>` 返回空下拉两个测试暴露的问题。

### 不建议做（过度设计风险）

- 不引入 DI 容器/消息总线：服务只有 6 个，且切工作区时会 `new` 掉 `_configService`/`_runHistory`，容器化反而增加“可替换单例”的复杂度。
- 不拆 `INodeType` 为“执行契约 + 面板契约”：单文件声明是这个项目低成本的优点。
- 不把 `PipelineNodeKind` 完全动态化：枚举已按字符串落盘、旧数字可读，`AliasKinds`/`LegacyNodeUpgrader` 都依赖它。
- 不重写 `MainWindow.xaml.cs` 的视图逻辑（搜索/快捷键/滚动）：收益低于风险。
- 不为 `RunHistoryService` 抽 `WriteBehindCache<T>`：只有一个消费方，现有测试已锁住并发/重试/截断。

## 6. 一句话结论

执行内核已经“可扩展”；宿主层还停在“能跑”的阶段。**先拆 `MainViewModel` 的运行生命周期与 Summary 投影，再补资源层**，是在不引入新框架的前提下收益最高的两条路。
