# 🎯 统一节点类型（Direction ②）— Step 1：MSBuild 端到端

## 目标

**单一建节点入口**：`INodeType.CreateNode(NodeConfig, NodeCreationContext)`。
程序化编排（`MainViewModel` 的 Build/Git/Fetch/Script）与模板编排（`PipelineWindow`）**都走这一条路径**，
运行时对象（`ProjectItem` / `RepoVersionInfo` / 回调）经 `NodeCreationContext` 注入。

## 关键契约

```csharp
// RepoForge/Pipeline/INodeType.cs —— 一个节点类型"声明一次"
public interface INodeType
{
    string NodeTypeId { get; }            // "MSBuild"
    string DisplayName { get; }           // 工具箱/画布显示名
    string Category { get; }              // 工具箱分组
    string Color { get; }
    PipelineNodeKind Kind { get; }        // 复用既有枚举（画布/摘要兼容）

    NodeConfig CreateDefaultConfig();
    IReadOnlyList<ParameterGroup> ParameterGroups { get; }   // 属性面板数据源
    ValidationResult Validate(NodeConfig config);

    IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context);
}

// RepoForge/Pipeline/NodeCreationContext.cs —— 宿主注入的运行时上下文
public sealed class NodeCreationContext
{
    // 输出路由（程序化路径由 MainViewModel 提供；编辑器路径由 PipelineWindow 提供）
    public required Action<string> OnOutput { get; init; }
    public Action<string, ProjectItem>? OnProjectBuildOutput { get; init; }
    public Action<string, ProjectItem>? OnProjectScriptOutput { get; init; }
    public Action<string, ProjectItem>? OnProjectGitOutput { get; init; }
    public Action<ProjectItem, OperationStatus>? OnProjectStatus { get; init; }

    // 运行时对象解析（配置里只存"键"，对象由此返回）
    public IReadOnlyList<ProjectItem> Projects { get; init; } = [];
    public IReadOnlyList<RepoVersionInfo> Repos { get; init; } = [];

    public ProjectItem? ResolveProject(string filePath);          // 按路径
    public IReadOnlyList<ProjectItem> ProjectsInRepo(string repoRoot);  // 按 .git 根分组
    public RepoVersionInfo? ResolveRepo(string repoRoot);
}

// RepoForge/Pipeline/NodeTypeCatalog.cs —— 普通列表聚合（无通用插件注册表）
public sealed class NodeTypeCatalog
{
    public NodeTypeCatalog(IEnumerable<INodeType> types);
    public IReadOnlyList<INodeType> All { get; }
    public INodeType? Get(string nodeTypeId);
    public static NodeTypeCatalog CreateDefault();
}
```

## 关键设计点

### P1. 运行时对象解析：**配置存键、上下文解析对象**

程序化路径原本可直接持有 `ProjectItem`；统一后必须把对象"降级"为可序列化的键（路径 / `RepoRoot`），
再由 `NodeCreationContext` 的类型化助手还原。例如 `MSBuildNodeConfig.ProjectPath` → `ctx.ResolveProject(path)`。

### P2. 节点类型的**运行时参数记录降级为内部实现细节**

`MSBuildNodeType.CreateNode(cfg, ctx)` 内部自行 `ResolveProject` 并组装节点所需的运行时参数，
不再作为对外注册单元（原 `SingleProjectBuildNodeParams` 由 public 降为 internal）。

### P3. 渐进迁移期**新旧并存（内部）**

Step 1 只迁移 MSBuild（含程序化路径）；其余 8 个暂用既有 `IPipelineNodeFactory<TParams>`。
`PipelineStage` 只接受 `IPipelineNode`，故两者可在同一 Pipeline 中共存 → 不阻塞分步实施。

### P4. 属性面板**数据驱动、无反射**

按 `ParameterGroup` → `Expander`，按 `PropertyValueType` → 编辑器模板；
值绑定用 `new Binding(def.Key) { Source = Config, Mode = TwoWay }`（WPF 原生，不需反射 VM）。

### P5. 保留 `IPlugin` / `PluginLoader` 外壳（承载 About 插件列表）

但**唯一注册种类改为 `RegisterNodeType(INodeType)`**；`RegisterFactory` 保留供未迁移节点过渡。

## Step 1 迁移清单

**新增**

- `RepoForge/Pipeline/INodeType.cs`
- `RepoForge/Pipeline/NodeCreationContext.cs`
- `RepoForge/Pipeline/NodeTypeCatalog.cs`
- `RepoForge/Plugins/Build/MSBuildNodeType.cs`
- `RepoForge/ViewModels/Pipeline/ParameterGroupViewModel.cs`（参数面板数据源，按需）

**修改**

- `RepoForge/Plugins/IPluginRegistry.cs` / `PluginLoader.cs` — 增 `RegisterNodeType` / `GetNodeTypes`
- `RepoForge/Plugins/Build/BuildPlugin.cs` — 注册 `MSBuildNodeType`
- `RepoForge/Models/Pipeline/PipelineNodeModel.cs` — 增 `Config`；`Validate()` 委托
- `RepoForge/ViewModels/Pipeline/PipelineCanvasViewModel.cs` — 工具箱由 `NodeTypeCatalog` 驱动；`SelectedParameterGroups`
- `RepoForge/ViewModels/Pipeline/PipelineWindowViewModel.cs` — `CreateNode` 走 `INodeType`
- `RepoForge/Views/Pipeline/NodePropertiesPanel.xaml`(+`.cs`) — 数据驱动区
- `RepoForge/ViewModels/MainViewModel.cs` — `BuildAsync` 的 MSBuild 节点改经 `MSBuildNodeType`

**删除**

- `RepoForge/Plugins/Build/BuildNodeFactory.cs`（被 `MSBuildNodeType` 取代）

## 验收标准

1. MSBuild 在**两条路径**（程序化 Build / 编辑器模板）均由 `MSBuildNodeType` 创建
2. 宿主中 MSBuild 专属硬编码**被删除**：`CreateMSBuildNode`、`CreateNode` 的 MSBuild 分支、面板 MSBuild 段
3. 构建 0 错误；`dotnet test` 14/14 保持通过

## 风险

| 风险 | 等级 | 对策 |
| --- | --- | --- |
| 程序化路径"对象→键→对象"往返，可能解析失败 | 中 | `ResolveProject` 返回 null 时节点立即 `Fail` 并输出明确错误；Step 1 仅 MSBuild 单工程，路径唯一可解析 |
| Git/Script 的"多项目/多脚本"配置化较别扭 | 中 | 延后到 Step 2+；届时用 `ProjectsInRepo`/配置内项目路径列表表达 |
| 迁移期新旧机制并存 | 低 | P3，`PipelineStage` 只认 `IPipelineNode` |

**进度**: 100% [██████████]

**创建时间**: 2026-09-25

## 实施结果（已完成）

| 项 | 结果 |
| --- | --- |
| 构建 | `dotnet build --no-incremental` → 0 错误 0 警告 |
| 测试 | `dotnet test` → 14/14 通过 |
| MSBuild 双路径 | 程序化 Build（`MainViewModel.BuildAsync`）与编辑器模板（`PipelineWindowViewModel.CreateNode`）**均经 `MSBuildNodeType.CreateNode` 创建** |
| 宿主 MSBuild 硬编码 | **已删除**：`CreateMSBuildNode`、`CreateNode` 的 MSBuild 分支、`NodePropertiesPanel` 的 MSBuild 手写段、`BuildNodeFactory` |
| 属性面板 | 由 `INodeType.ParameterGroups` **数据驱动自动生成** |

### 测试覆盖（新增 57 个用例，全部通过）

| 测试类 | 用例数 | 覆盖点 |
| --- | --- | --- |
| `NodeTypeCatalogTests` | 6 | 目录聚合、注册顺序、大小写不敏感查找、重复 Id 去重、按 Kind 查找 |
| `MSBuildNodeTypeTests` | 12 | 元数据；默认配置；**参数 Key 必须对应配置真实属性**（防拼写失效）；校验（必填/超时范围/类型不符）；**P1-b 三种建节点分支** |
| `NodeCreationContextTests` | 7 | `ResolveProject` 大小写/空白/缺省；`ResolveRepo`；`ProjectsInRepo` 按最近 git 根分组（含临时目录） |
| `ParameterPanelTests` | 8 | 分组按 Order 排序；反射读写（string / int 解析 / 非法值回退默认值）；缺失属性安全空操作；编辑器标志一致 |
| `PipelineNodeConfigTests` | 7 | `Validate()` 委托（legacy vs config）；克隆复制配置但**丢弃运行时引用**；**模板 JSON 多态往返 + `[JsonIgnore]` 不落盘** |
| `PluginHostingTests` | 7 | 节点类型注册/查找/去重/注销；**已迁移（INodeType）与未迁移（Factory）共存**；外部目录缺失安全 |
| `PipelineCanvasViewModelTests` | 10 | 工具箱由目录驱动 + 未迁移回退 + 无重复 Kind；`AddNode` 自动挂默认配置；选中节点驱动参数面板；**面板编辑直写配置** |

### 测试过程中发现并修复的问题

1. **`PluginLoader.RegisterNodeType`/`UnregisterNodeType` 曾为显式接口实现**，外部（含测试）无法调用，且与公开的 `GetNodeType`/`NodeTypes` 不对称 → 改为公开方法（与既有 `UnregisterFactory` 一致）。
2. 测试工程 `UseWPF=true` 时 **`System.IO` 不在隐式 using 中** → 显式引入。
3. 🔴 **手动验证时发现：点击 MSBuild 直接 `StackOverflowException`。**
   - 根因：`Expander.IsExpanded` **默认为 TwoWay 绑定**，而 `ParameterGroupViewModel.IsExpanded` 是只读属性
     → 模板实例化抛 `XamlParseException`（只读属性不支持 TwoWay），布局反复重试最终演变为栈溢出。
   - 修复：`ParameterGroupViewModel` 改为 `: ViewModelBase` 且 `IsExpanded` 可写。
   - 顺带修复：`ComboBox` 由 `SelectedValue`+`SelectedValuePath` 改为 **`SelectedItem`**——前者在折叠状态下
     （ItemsSource 为空）会把 `null` 写回 `Value`，静默清空字符串配置（如 `ProjectPath`）；同时缓存 `Options` 实例。
   - 定位手段：新增 `RepoForge.Tests/PanelRenderDiagnosticTests.cs`，在 **STA 线程上真实加载并 `UpdateLayout()`**
     面板 → 本地复现（MSBuild 节点失败 / Script 节点通过），并新增"渲染不得改写配置"的断言防止回归。

### 与计划的偏差（实施中确定）

1. **P4 面板值绑定**：纯 XAML 无法为动态 `Key` 构造绑定路径，故改用**反射桥接** `ParameterItemViewModel`（集中一处，节点类型无需感知），而非计划中的 `new Binding(key){Source=config}`。
2. **删除 `Models/Pipeline/INodeDescriptor.cs`**：其职责被 `INodeType` 完全取代。
3. **保留 `IPluginRegistry.RegisterFactory`**：作为过渡期入口，供其余 8 个未迁移节点使用；Step 2+ 逐个迁移后即可移除。
4. 未迁移节点仍走旧路径（属性面板手写段保留），属预期的分步中间态。

### 追加实现：动态参数选项（Configuration / Platform 不再写死）

- `INodeType.GetOptions(config, def)`（默认实现返回 `null`）——节点类型可按配置**动态**提供下拉选项。
- `MSBuildNodeType.GetOptions`：用既有 `ConfigurationReader` 解析所选 `.sln / .csproj / .vcxproj`，
  得到 Configuration / Platform 列表；按 **路径 + 文件修改时间** 缓存，文件变更自动失效。
- 面板联动：`ParameterGroupViewModel` 在某参数写入后自动刷新**同组**参数的动态选项；
  取值不在新选项中时自动回退首项，避免空白选择。
- 回退策略：未选工程 / 解析失败 → 使用 `ParameterDef.Options` 的静态默认值。
- 新增 9 个用例（`DynamicParameterOptionsTests`）：解析、缓存、缓存失效、静态回退、同组联动、非法值纠正、互不干扰。

### 追加修复：选定工程后下拉框变空

- 现象：选定 `Project Path` 后 `Configuration` / `Platform` 下拉变空，需手动再点一次。
- 根因：`Options` 每次刷新都**替换列表引用** → ComboBox 重建项源并**丢失选中项**；
  `SelectedValue`+`SelectedValuePath` 也未能可靠恢复（Selector 会把自己的 SelectedValue 置空，TwoWay 不回推）。
- 修复：`Options` 改为**稳定的 `ObservableCollection` 就地增删**；绑定 `SelectedItem` 到一个
  **返回集合内同一实例**的属性（按引用匹配，确定性恢复）；并在项源变化后重新通知该属性。
  另在 `Value` setter 中拦截 ComboBox 写回的 null/空串，避免清空配置。
- 新增 3 个 UI 级用例（`PanelSelectionTests`，STA 线程真实渲染 + 调度器泵送）：
  选中项保持、非法值纠正后仍保持选中、跨参数编辑不互相破坏。

### 追加实现：MSBuild 参数接线 + 有限开关控件 + 按 Target 隐藏无效参数

- **接线**：新增 `Services/MSBuildRequest`（目标 / 配置 / 平台 / 详细级别 / 开关 / 额外参数 / 输出目录 / 超时）
  与 `ToArguments()`；`BuildProjectAsync(MSBuildRequest, ...)` 直接执行，并新增**超时**（超时杀进程并输出提示）。
  旧 `BuildProjectAsync(filePath, configuration, ...)` 重载保留，`BuildService.BuildAsync` 不受影响。
  `MSBuildNodeType.CreateNode` 把配置完整映射进 `MSBuildRequest`；`MSBuildNode` 的步骤名随 `Target` 变化
  （Build→Compile，其余显示目标名）。
- **有限开关控件**：新增 `PropertyValueType.CheckBoxList`，`MSBuildNodeConfig.Switches`（`List<string>`）由界面多选产生
  （`/m`、`/restore`、`/bl`、`/warnAsError`、`/nodeReuse:false`、`/detailedsummary`）。
  **无界**的 `/p:名称=值` 仍保留 `Extra Arguments` 自由输入（属性名与取值无法穷举）。
- **按 Target 隐藏无效参数**：`INodeType.IsParameterVisible(config, def)`；`Target = Restore` 时隐藏
  配置 / 平台 / 开关等构建专属参数。
- **跨组联动修复**：`Target` 在 "Build Options" 组却控制 "Project" 组参数的可见性，故把刷新从
  **组级**提升到**面板级**（`PipelineCanvasViewModel.RefreshParameterDynamicState`）。
- 新增 9 个用例（`MSBuildParameterWiringTests`）：命令行拼装、空值回退、全参数透传、步骤名随 Target、
  Restore 隐藏参数、跨组可见性联动、开关写回配置、开关列表深拷贝。

### Step 2+ 待办

- 逐个迁移 `Git / GitCommit / GitTag / GitPush / Script / VersionSave / VersionRead / VersionBump`
- 迁移完成后：删除 `PipelineNodeModel` 的硬编码配置字段、`NodePropertiesPanel` 的手写段、`CreateNode` 的 switch 与 `RegisterFactory`
