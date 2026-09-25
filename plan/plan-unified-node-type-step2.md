# 🎯 统一节点类型（Direction ②）— Step 2：迁移其余 8 个节点

> 承接 `plan-unified-node-type-step1.md`（MSBuild 已迁移完成）。
> Step 1 的机制（`INodeType` / `NodeTypeCatalog` / `NodeCreationContext` / 数据驱动参数面板）**不再改动**，
> Step 2 只是把余下 8 个节点搬进同一套契约，并删除所有过渡代码。

---

## 1. 完成定义（DoD）

1. **9 个节点类型**全部经 `INodeType.CreateNode(config, ctx)` 创建 —— 编辑器路径与程序化路径**都**走这一条。
2. 以下过渡代码**全部删除**：
   - `PipelineWindowViewModel`：`CreateNode` 的 `switch` + 9 个 `CreateXxxNode`
   - `NodePropertiesPanel.xaml`：8 个手写 `StackPanel` 段；`.xaml.cs`：3 个 `Click` handler
   - `PipelineNodeModel`：14 个扁平配置字段（`ProjectName`…`Message`）—— ⚠️ **实施中修正**：
     这些字段是**旧模板的唯一读取入口**（`MigrateLegacy` 读它们），删除会导致旧模板无法迁移。
     改为：全部可空 + `[JsonIgnore(WhenWritingNull)]`（不再落盘）+ 迁移后 `ClearLegacyFields()`，
     并删除唯一无读者的 `DoRebuild`。详见 §10 批次 4。
   - 全部 `*NodeFactory`、`IPipelineNodeFactory`、`IPluginRegistry.RegisterFactory` /
     `PluginLoader` 的 `_factories` / `GetFactory`
   - `PipelineCanvasViewModel`：`BrowseAndLoadProject` / `BrowseAndLoadScript` /
     `BrowseVersionFile` / `LoadConfigurations` / `AvailableConfigurations` / `AvailablePlatforms`
   - 已被取代的节点类：`GitPullNode` / `GitFetchNode`（`GitNode` 已覆盖两者）
3. **模板 JSON 瘦身**：一个节点的字段只剩 `Id` / `Kind` / `Config` / `DisplayName` / `X` / `Y`。
4. 老模板（`Kind=GitPull/GitFetch/Version`、无 `Config`）载入后**自动升级**为已迁移节点，字段不丢。
5. 构建 0 错误 0 警告；测试全绿（当前 109）。

---

## 2. 现状盘点

| Kind | 工具箱 | 现有节点类 / 工厂 | 现有 Config 类 | 手写面板字段 | 程序化使用点 |
| --- | --- | --- | --- | --- | --- |
| `Git` | ✅ "Git" | `GitNode` / `GitNodeFactory` | `GitNodeConfig` | `RepoRoot`, `Prune` | — |
| `GitPull` | ❌（旧模板兼容） | `GitPullNode` / `GitPullNodeFactory` | 同上 | 同上 | `MainViewModel.GitPullAsync` |
| `GitFetch` | ❌（旧模板兼容） | `GitFetchNode` / `GitFetchNodeFactory` | 同上 | 同上 | `MainViewModel.GitFetchAsync` |
| `GitCommit` | ✅ | `GitCommitNode` / `GitCommitNodeFactory` | `GitCommitNodeConfig` | `RepoRoot`, `FilePath`, `Message` | — |
| `GitTag` | ✅ | `GitTagNode` / `GitTagNodeFactory` | `GitTagNodeConfig` | `RepoRoot`, `TagName`, `Message` | — |
| `GitPush` | ✅ | `GitPushNode` / `GitPushNodeFactory` | `GitPushNodeConfig` | `RepoRoot`, `TagName` | — |
| `Script` | ✅ | `ScriptNode` / `ScriptNodeFactory` | `ScriptNodeConfig` | `ScriptPath`, `Arguments` | `MainViewModel.BuildAsync`（Scripts stage） |
| `VersionSave`（别名 `Version`） | ✅ "Version Save" | `VersionNode` / `VersionNodeFactory` | `VersionSaveNodeConfig` | `RepoRoot`, `VersionFilePath`, `TagName` | — |
| `VersionRead` | ✅ | `VersionReadNode` / `VersionReadNodeFactory` | `VersionReadNodeConfig` | `FilePath`, `OutputKey`(只读文本) | — |
| `VersionBump` | ✅ | `VersionBumpNode` / `VersionBumpNodeFactory` | `VersionBumpNodeConfig` | 无（3 行只读文本） | — |

**有利条件**：8 个 Config 类**都已存在**（`NodeConfigs.cs`），字段基本齐备 —— Step 2 主要是「接线 + 删过渡」。

---

## 3. 设计决策（**已全部确认** · 2025-09-25）

> 4 项决策均采纳"推荐"选项；下表 `✅` 即最终结论，可直接实施。

### D1 — 一个节点类型覆盖多个 Kind（`Git` ⊃ `GitPull`/`GitFetch`）✅

`NodeTypeCatalog.GetByKind` 现在是一对一，而 `GitNode` 一个类已经同时覆盖 pull/fetch。

**✅ 结论**：`INodeType` 增加

```csharp
IReadOnlyList<PipelineNodeKind> AliasKinds => [];
```

`NodeTypeCatalog` 建 `kind → type` 索引时把 `AliasKinds` 也登记（首个注册者优先）。
`GitNodeType.Kind = Git`，`AliasKinds = [GitPull, GitFetch]`。

- 影响：`NodeTypeCatalog` 约 +6 行，其余调用方不变。
- ~~备选：保留 `GitPullNode`/`GitFetchNode` 不迁移~~ —— **已否决**（那样这两个 Kind 永远删不掉，手写面板段也删不掉）。

### D2 — 老模板兼容：**旧字段 → 合成 Config** ✅（关键决策）

**✅ 结论**：在载入模板时，对 `Config == null` 的节点，若目录里存在覆盖其 `Kind` 的节点类型，
就用一个「扁平字段 → Config」映射把值搬进 Config 并赋值给 `node.Config`。
之后 `HasConfig == true`，后续保存自然写出新格式 → **老模板自动升级**。

- 好处：`CreateNode` 的 `switch` 与 9 个 `CreateXxxNode` 可以**整体删除**（否则必须长期保留兜底分支）。
- 代价：需要为 8 个 Kind 各写一个字段映射（§5 的表就是映射规格），并用测试逐字段锁定。
- ~~备选：保留 legacy `switch` 一个版本~~ —— **已否决**（DoD 第 2 项无法达成）。

### D3 — 运行时对象解析（键 → 对象）

| 节点类型 | Config 里的「键」 | 程序化路径（`ctx.Projects` 非空） | 编辑器路径（`ctx` 为空） |
| --- | --- | --- | --- |
| `Git` | `RepoRoot` | `ctx.ProjectsInRepo(RepoRoot)`（已存在） | 合成 1 个 `ProjectItem{ Name=节点标题, FilePath=RepoRoot }` |
| `Script` | **新增** `List<string> ProjectPaths` | 逐路径 `ctx.ResolveProject` → 取该项目的 `Scripts`（按 `RunAfterBuild` 过滤） | 合成 1 个 `ProjectItem` + 由 Config 合成 1 个 `ScriptEntry` |
| `VersionSave` | `RepoRoot` / `VersionFilePath` | `ctx.ResolveRepo(RepoRoot)` | 合成 `RepoVersionInfo{ RepoRoot, TemplatePath=VersionFilePath, VersionFilePath=VersionFilePath }` |
| 其余 6 个 | 纯键，不需要运行时对象 | — | — |

> 与 Step 1 的 MSBuild 完全同构（P1-b：对象可由键重建），不引入新机制。

### D4 — 迁移时**必须补齐**的接线缺口（否则会出现「设了不生效」）

| # | 缺口 | 现状 | 结论 |
| --- | --- | --- | --- |
| 1 | `GitPushNodeConfig` **缺 `TagName`** | `GitPushNodeParams.TagName` 被用（push tag），但 Config 里没有该字段 → 迁移后 `PushTags=true` 的分支永远不执行 | ✅ **补** `string? TagName` |
| 2 | `GitNodeConfig.Prune` | `GitNode` 里硬编码 `fetch --prune`，`Prune` 字段完全没用 | ✅ 接进 args：`fetch` 时 `Prune ? "--prune" : ""` |
| 3 | `GitNodeConfig.TimeoutSeconds` | `GitNodeParams` 无此字段、`GitService.RunGitAsync` 无超时 → 完全没用 | ✅ **实现超时**：`GitNodeParams.TimeoutSeconds` + 链接 CTS + `CancelAfter` + 超时杀进程并输出提示（与 MSBuild 同构） |
| 4 | `ScriptNodeConfig.Arguments`（`string?`） | `ScriptService` 按 `ScriptEntry.Arguments[configuration]` 取值（`Dictionary<string,string>`，键是 `"Debug\|Any CPU"`）→ 类型对不上 | ⚠️ **实施中修正**：`PropertyValueType.KeyValuePairs` 只有枚举声明、**无任何实现**（面板会当 TextBox 并在写回时抛 `ArgumentException`）。故批次 1 保留 `string?`，`CreateNode` 合成脚本项时把它映到**当前配置键**上；字典化 + 补 `KeyValuePairs` 控件留作独立任务（顺带修掉那个潜伏崩溃点） |
| 5 | `ScriptNodeConfig.WorkingDirectory` / `TimeoutSeconds` / `ContinueOnFailure` | `ScriptService` **均不支持**（WorkingDirectory 由脚本自身目录决定；无超时；无 continue-on-failure） | ✅ **本轮删除这 3 个字段**，避免"设了不生效"；需要时另开任务实现 |
| 6 | `VersionSaveNodeConfig.Major/Minor/Patch`（默认 `0/0/1`） | 编辑器路径原来传 `TargetVersion = null`（用各 repo 现值），只有程序化路径才指定 → 无法区分"未指定"与"指定 0" | ✅ 改为 **`int?` 三件套**；三者都有值才覆写 `RepoVersionInfo` |
| 7 | `VersionSaveNodeConfig.TagPrefix`（默认 `"V"`） | `RepoVersionInfo.TagName` 硬编码 `$"V{Major}.{Minor}.{Patch}"` | ✅ **从 Config 删除**（不牵连 VersionManager 的版本列表 UI） |

### D5 — 节点运行时 `Name`

统一规则：**能从 ctx 解析出对象 → 用对象名**（项目名 / repo 名）；否则由 Config 的键推导
（`Path.GetFileNameWithoutExtension`）。与 `INodeType.GetNodeTitle`（Step 1 已加）保持一致。

### D6 — `OperationType` / `StepNames`

`GitNode` 已按 `Operation` 返回 `"GitPull"`/`"GitFetch"`，其余为常量 —— 无需新 API。

### D7 — 程序化路径（`MainViewModel`）改造

| 方法 | 现在 | 改为 |
| --- | --- | --- |
| `GitPullAsync` | `GitPullNodeFactory` + `GitPullNodeParams` | `gitNodeType.CreateNode(new GitNodeConfig{ Operation="pull", RepoRoot=g.Key }, ctx)` |
| `GitFetchAsync` | `GitFetchNodeFactory` + `GitFetchNodeParams` | 同上，`Operation="fetch"` |
| `BuildAsync`（Scripts stage） | `ScriptNodeFactory` + `ScriptNodeParams` | `scriptNodeType.CreateNode(new ScriptNodeConfig{ ProjectPaths=[...] }, ctx)` |

> ⚠️ **行为差异要注意**：`GitPullNode` 是**直接改** `ProjectItem.GitStatus`，而 `GitNode` 走
> `OnProjectStatus` 回调。`MainViewModel` 目前靠 `p.GitStatus` 统计成功/失败，
> 因此 `NodeCreationContext` 必须传 `OnProjectStatus = (p, st) => p.GitStatus = st 对应值`。
> 这是迁移中**最容易回归**的一点，先写用例再改。

---

## 4. 迁移顺序（每批一个可独立回退的 commit）

| 批次 | 内容 | 新增节点类型 | 删除 |
| --- | --- | --- | --- |
| **1** | Script | `ScriptNodeType` | `ScriptNodeFactory`、`CreateScriptNode`、Script 手写面板段、`BrowseAndLoadScript`、`OnBrowseScriptClick` |
| **2** | Git 系列 | `GitNodeType`(±Alias)、`GitCommitNodeType`、`GitTagNodeType`、`GitPushNodeType` | 6 个工厂、`GitPullNode`/`GitFetchNode`、4 个 `CreateXxx`、4 个手写面板段 |
| **3** | Version 系列 | `VersionSaveNodeType`、`VersionReadNodeType`、`VersionBumpNodeType` | 3 个工厂、3 个 `CreateXxx`、3 个手写面板段、`BrowseVersionFile`、`OnBrowseVersionFileClick` |
| **4** | 收尾清理 | — | `PipelineNodeModel` 的旧字段噪声（见 §10 修正）、`BrowseAndLoadProject`/`LoadConfigurations`/`AvailableConfigurations`/`AvailablePlatforms`/`LegacyToolboxItems`、`RegisterFactory`/`UnregisterFactory`/`IPipelineNodeFactory`/`GetFactory`、`BuildService.BuildAsync`、`GitService.PullAsync` |

**顺序理由**：Script 只涉及 1 个类型且无 Kind 别名问题 → 先做可验证整套流程；
Git 批涉及 D1/D7 两个最难的决策；Version 批最简单但依赖 D4-6/7 的结论；
清理必须最后（那时才零引用）。

---

## 5. 各节点类型的参数表（= 数据驱动面板的规格）

### 5.1 `GitNodeType`（Kind `Git`，别名 `GitPull`/`GitFetch`，色 `#2196F3`）

| 组 | 参数 | 控件 | 备注 |
| --- | --- | --- | --- |
| Repository | `RepoRoot` | DirectoryPicker（必填） | 键 → `ctx.ProjectsInRepo` |
| | `Operation` | ComboBox：pull / fetch | `{pull, fetch}` |
| Remote | `Branch` | TextBox | 可选 |
| | `Prune` | CheckBox | 仅 fetch 生效 |
| | `FetchTags` | CheckBox | 仅 fetch 生效 |
| | `TimeoutSeconds` | Number | 见 D4-3 |

### 5.2 `GitCommitNodeType`（`#1976D2`）

| 组 | 参数 | 控件 |
| --- | --- | --- |
| Repository | `RepoRoot` | DirectoryPicker（必填） |
| Commit | `FilePath` | FilePicker |
| | `Message` | TextBox（空则 `"Bump version"`） |

### 5.3 `GitTagNodeType`（`#1565C0`）

| 组 | 参数 | 控件 |
| --- | --- | --- |
| Repository | `RepoRoot` | DirectoryPicker（必填） |
| Tag | `TagName` | TextBox（必填） |
| | `Message` | TextBox（空则 `"Release {TagName}"`） |

### 5.4 `GitPushNodeType`（`#0D47A1`）

| 组 | 参数 | 控件 |
| --- | --- | --- |
| Repository | `RepoRoot` | DirectoryPicker（必填） |
| Push | `PushTags` | CheckBox |
| | `TagName` | TextBox（**新增**，D4-1） |

### 5.5 `ScriptNodeType`（`#FF9800`）

| 组 | 参数 | 控件 | 备注 |
| --- | --- | --- | --- |
| Script | `ScriptPath` | FilePicker（必填） | 编辑器路径合成 `ScriptEntry` 用 |
| | `Arguments` | **KeyValuePairs** | ✅ 已定：键 = 配置名（如 `Debug\|Any CPU`），值 = 参数 |
| | `ProjectPaths` | MultiLineText（每行一个） | **新增**，程序化路径用；编辑器留空 |
| ~~高级~~ | ~~`TimeoutSeconds` / `WorkingDirectory` / `ContinueOnFailure`~~ | — | ✅ 已定：**删除**（服务不支持） |

### 5.6 `VersionSaveNodeType`（`#9C27B0`）

| 组 | 参数 | 控件 |
| --- | --- | --- |
| Repository | `RepoRoot` | DirectoryPicker |
| | `VersionFilePath` | FilePicker（必填） |
| Version | `Major` / `Minor` / `Patch` | Number（✅ `int?`，三者全填才覆写） |

> `TagPrefix`：✅ 已定**删除**（`RepoVersionInfo.TagName` 保持硬编码 `V`）。

### 5.7 `VersionReadNodeType`（`#7B1FA2`）

| 组 | 参数 | 控件 |
| --- | --- | --- |
| Version | `FilePath` | FilePicker（必填） |
| | `OutputKey` | TextBox（默认 `CurrentVersion`） |

### 5.8 `VersionBumpNodeType`（`#6A1B9A`）

| 组 | 参数 | 控件 |
| --- | --- | --- |
| Version | `InputKey` | TextBox（默认 `CurrentVersion`） |
| | `Strategy` | ComboBox：major / minor / patch |
| | `OutputKey` | TextBox（默认 `BumpedVersion`） |

> 原手写面板对 `VersionBump` 是 3 行**只读文本**；迁移后变为可编辑控件 —— 功能增强，无害。

---

## 6. 每批的测试计划

每批都要有：

1. **契约测试**（每类型 1 个 `XxxNodeTypeTests`）
   元数据 / `CreateDefaultConfig` / **参数 `Key` 必须对应 Config 真实属性**（Step 1 已验证该模式能防拼写失效）/
   `Validate` 各分支 / `CreateNode` 的**编辑器分支**与**上下文分支** / `GetNodeTitle`
2. **`LegacyConfigMigrationTests`**（批次 1 建立骨架，后续批次填充）
   8 个 Kind 的扁平字段 → Config 逐字段断言；断言 `Config == null` 的旧节点载入后 `HasConfig == true`
3. **画布集成**（并入 `PipelineCanvasViewModelTests`）
   工具箱含新类型、`AddNode` 挂默认配置、参数面板写入直写 Config、旧模板载入后参数面板可用
4. **面板渲染（STA）**（并入 `PanelRenderDiagnosticTests`）
   每类型选中后真实渲染无异常、且**不改写配置**
5. **参数接线**（并入 `MSBuildParameterWiringTests` 的风格）
   `GitNode` 的 args 拼装（pull/fetch/branch/prune/tags）、`ScriptNode` 的入参透传、`VersionSave` 覆写语义
6. **程序化路径回归**：`MainViewModel` 的 Git 状态回调（D7 的 ⚠️）必须有断言

---

## 7. 风险

| 风险 | 等级 | 对策 |
| --- | --- | --- |
| `FromLegacy` 映射遗漏字段 → 老模板**静默丢配置** | 🔴 高 | 每个 Kind 一个用例逐字段断言；映射只允许"字段一一对应"，不做推断 |
| 删除手写面板段后某些字段"消失" | 🟡 中 | §5 表已逐项核对老面板字段；批次 4 前用 grep 确认旧字段零引用 |
| `MainViewModel` 程序化路径行为回归（状态回调） | 🟡 中 | D7 先加 `OnProjectStatus` + 用例；并手工跑一次真实 Git pull |
| 批次 4 大量删除 | 🟡 中 | 独立 commit；删除前 `grep` 确认零引用；构建 + 全量测试后再提交 |
| `ScriptService` 不支持 timeout / continue-on-failure | 🟢 低 | D4-5 选择删除字段，避免"设了不生效" |

---

## 8. 验收清单

- [ ] 9 个节点类型全部经 `INodeType.CreateNode` 创建（编辑器 + 程序化）
- [ ] `grep -r "GetFactory\|RegisterFactory\|IPipelineNodeFactory\|CreateXxxNode" RepoForge/` 为空
- [x] **模板 JSON 的节点只剩 6 个字段**（`Id` / `Kind` / `Config` / `DisplayName` / `X` / `Y`）；
      旧扁平字段保留为「只读契约」但不再落盘（见 §10 批次 4）
- [x] `grep -r "GetFactory\|RegisterFactory\|IPipelineNodeFactory\|CreateXxxNode" RepoForge/` 为空
- [ ] 模板 JSON 一个节点 ≤ 20 行
- [ ] 旧模板（`GitPull`/`GitFetch`/`Version`，无 Config）载入 → 全部升级为已迁移节点且字段正确
- [ ] `NodePropertiesPanel.xaml` 无 `DataTrigger Binding="{Binding SelectedNode.Kind}"`
- [ ] 构建 0 错误 0 警告；测试全绿
- [ ] 手工：Run Pipeline 跑通 `Git pull` → `Script` → `VersionSave` → `GitCommit` → `GitTag` → `GitPush` 全链路

---

## 9. 决策记录（**已确认** · 2025-09-25）

| 决策 | 结论 | 影响面 |
| --- | --- | --- |
| **D1** Kind 一型多 Kind | ✅ 加 `INodeType.AliasKinds`，`Git` 覆盖 `GitPull`/`GitFetch` | `INodeType` + `NodeTypeCatalog` |
| **D2** 老模板兼容 | ✅ 载入时「扁平字段 → 合成 Config」，自动升级 | `PipelineCanvasViewModel.FromModel` + 新增 `LegacyNodeConfigMapper` |
| **D4-3** `Git.TimeoutSeconds` | ✅ 实现超时（`GitService.RunGitAsync` 加超时 + 杀进程） | `GitNode` / `GitNodeParams` / `GitService` |
| **D4-4** `Script.Arguments` | ⚠️ 修正为：保留 `string?`，合成脚本项时映到当前配置键（`KeyValuePairs` 控件不存在） | `ScriptNodeConfig` + `ScriptNodeType.Synthesize` |
| **D4-5** Script 三个未支持字段 | ✅ 删除 | `ScriptNodeConfig` |
| **D4-6** `VersionSave` 版本号 | ✅ 改 `int?` 三件套，全填才覆写 | `VersionSaveNodeConfig` + `VersionNodeType` |
| **D4-7** `VersionSave.TagPrefix` | ✅ 删除字段 | `VersionSaveNodeConfig` |

---

## 10. 实施进度

| 批次 | 内容 | 状态 | commit |
| --- | --- | --- | --- |
| 1 | Script | ✅ 完成 | `9898169` |
| 2 | Git 系列（4 个类型） | ✅ 完成 | `本次` |
| 3 | Version 系列（3 个类型） | ✅ 完成 | `本次` |
| 4 | 收尾清理 | ✅ 完成 | `本次` |

### 批次 4 交付明细（收尾清理）

**⚠️ 修正了一处计划前提：旧扁平字段不能删除**

原计划要求「删除 `PipelineNodeModel` 的 13 个扁平字段」。实施时发现它们是
**旧模板的唯一读取入口** —— `INodeType.MigrateLegacy(PipelineNodeModel)` 正是读这些字段
（`node.ProjectName` / `node.RepoRoot` / `node.ScriptPath` / …）。删掉它们，旧模板就再也无法迁移。

因此改为**「保留读取能力，消除落盘噪声」**：

- 14 个字段全部改为**可空**（原本 `Configuration = "Debug"` / `Prune = true` / `TimeoutSeconds = 300`
  这类非 null 默认值会让 `WhenWritingNull` 失效）
- 每个字段加 `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]`
  —— 只作用于**序列化**，旧 JSON 的读取完全不受影响
- 新增 `PipelineNodeModel.ClearLegacyFields()`；`LegacyNodeUpgrader` 在升级成功后调用它
  → **载入旧模板 → 保存** 即自动变成新格式
- 删除 `DoRebuild`（唯一一个零读者的字段）
- `Validate()` 简化为「校验完全委托给 Config」；无 Config 时返回明确提示（而不是旧的 Kind switch）
- 未升级的节点（插件未加载）**保留**扁平字段 → 重新保存不会静默丢配置

**宿主与插件系统清理**

- `PipelineCanvasViewModel`：删除 `BrowseAndLoadProject` / `LoadConfigurations` /
  `RefreshConfigurationsForSelectedNode` / `AvailableConfigurations` / `AvailablePlatforms` /
  `LegacyToolboxItems` —— **工具箱现在完全由节点目录驱动**
- `NodePropertiesPanel.xaml.cs`：删除 `OnBrowseProjectClick`，代码后置文件不再含任何节点专属代码
- `IPluginRegistry.RegisterFactory` / `UnregisterFactory` / `IPipelineNodeFactory.cs` /
  `PluginLoader._factories` + `GetFactory` —— **过渡期通道彻底移除**
- 死代码：`BuildService.BuildAsync`（被 `BuildProjectAsync(MSBuildRequest…)` 取代）、
  `GitService.PullAsync` + `RunGitPullAsync`（被 `GitNode` 取代）

**测试** 223 → 225

- 新增「模板 JSON 只剩 6 个字段」端到端断言（序列化后按属性名集合比对），三个场景：
  已迁移节点 / 升级后的旧节点 / **未升级的旧节点（必须保留扁平字段，无损重存）**
- 工具箱测试改为「完全由目录驱动 / 无类型时为空」
- 移除工厂通道相关用例

### 批次 3 交付明细（Version 系列）

**新增**

- `Plugins/Version/VersionSaveNodeType.cs`（`AliasKinds = [Version]`）、`VersionReadNodeType.cs`、`VersionBumpNodeType.cs`
- `Tests/VersionNodeTypeTests.cs`（25）

**修改**

- `VersionSaveNodeConfig`：`Major/Minor/Patch` 改 `int?`（D4-6，`null` = 沿用仓库当前值，
  否则区分不开「未指定」与「指定 0」）；**删除 `TagPrefix`**（D4-7，`RepoVersionInfo.TagName` 硬编码 "V"）
- `VersionNode` / `VersionReadNode` / `VersionBumpNode` → `internal`，并统一改用 `context.OnOutput`：
  - `VersionNode` 原本同时调 `context.OnOutput` 与 `_params.OnOutput` → 编辑器里**每条输出重复两次**
  - `VersionReadNode` / `VersionBumpNode` 只调 `_params.OnOutput` → 若传 null 会**完全静默**
- `PipelineWindowViewModel.CreateNode`：**最后 3 个 legacy 分支已删除**，整个 `switch` 消失 ——
  现在只剩「Config 驱动」一条路径（无 Config = 插件未加载，输出 `[SKIP]`）
- `PipelineReadNodeConfig.OutputKey` 由只读文本变为**可编辑**（旧面板是硬编码灰字）

**删除**

- 3 个工厂、`PipelineWindowViewModel` 的 3 个 `CreateVersionXxxNode`、`NodePropertiesPanel.xaml`
  的 3 段手写面板、`BrowseVersionFile` + `OnBrowseVersionFileClick`

**测试**：`PluginHostingTests` 改为断言「内置插件只注册节点类型（9 个）」+
「工厂通道仅服务外置插件」（用假插件验证，该通道在批次 4 移除）

**里程碑**：至此 **9 个节点类型全部迁移完成** —— `PipelineWindowViewModel` 中再无节点专属代码。

### 批次 2 交付明细（Git 系列）

**新增**

- `Plugins/Git/GitNodeType.cs` —— `Kind=Git` + `AliasKinds=[GitPull, GitFetch]`（D1）；
  参数：RepoRoot / Operation / Branch / Prune / FetchTags / TimeoutSeconds
- `Plugins/Git/GitCommitNodeType.cs` / `GitTagNodeType.cs` / `GitPushNodeType.cs`
- `Tests/GitNodeTypeTests.cs`（31）

**修改**

- `INodeType.AliasKinds` + `NodeTypeCatalog.GetByKind` 支持别名（D1）
- `GitNodeConfig`：`Validate` 增加 Operation 合法性；`TimeoutSeconds` 默认 120 → **300**（`<=0` 表示不超时）
- `GitPushNodeConfig`：**补 `TagName`**（D4-1，此前 push-tag 分支永远不执行）
- `GitNode`：`internal`；**`Prune` 接入 args**（D4-2，此前硬编码 `--prune`）；
  **超时**（D4-3，链接 CTS + `CancelAfter` + 超时提示）；`StepNames` 由 `git` 改为 `git pull` / `git fetch`
- `GitService.RunGitAsync`：取消 / 超时时**显式结束 git 子进程**（此前 `using` + OCE 不会 kill，git 会残留）
- `MainViewModel`：新增 `GitContext()` 与 `ApplyGitStatus()`（D7 的关键：`GitNode` 走 `OnProjectStatus`
  回调，旧 `GitPullNode` 是直接改 `GitStatus`，不补这个映射统计会静默变 0）；
  GitPull/GitFetch 改经 `GitNodeType.CreateNode`，`TimeoutSeconds = 0` 保持原有的「不超时」行为
- `PipelineWindowViewModel.BuildContext()`：**不再设置「按项目分流」回调** ——
  那些回调是为主窗口的每项目面板准备的，在编辑器里与 `AppendOutput` 同目的地，会让每条输出**重复两次**
- `GitCommitNode` / `GitTagNode` / `GitPushNode` + 各自 Params → `internal`

**删除**

- 6 个工厂（`GitNodeFactory` / `GitPullNodeFactory` / `GitFetchNodeFactory` /
  `GitCommitNodeFactory` / `GitTagNodeFactory` / `GitPushNodeFactory`）
- `GitPullNode.cs` / `GitFetchNode.cs`（已被 `GitNode` 覆盖）
- `PipelineWindowViewModel` 的 5 个 `CreateGitXxxNode` 与 switch 分支
- `NodePropertiesPanel.xaml` 的 4 段手写面板（Git / GitCommit / GitTag / GitPush）

**测试**：`PluginHostingTests` 的「未迁移节点仍用工厂」样本改用 `VersionPlugin`
（Git 已迁移，只剩 Version 系列还未迁移）

### 批次 1 交付明细（Script）

**新增**

- `Plugins/Script/ScriptNodeType.cs` —— 元数据 / 默认配置 / 参数面板 / 校验 / `GetNodeTitle` /
  `MigrateLegacy` / `CreateNode`（编辑器与程序化两条分支）
- `Pipeline/LegacyNodeUpgrader.cs` —— 按 Kind 找节点类型，委托 `INodeType.MigrateLegacy`
- `Tests/ScriptNodeTypeTests.cs`（19）、`Tests/LegacyNodeUpgraderTests.cs`（7）

**修改**

- `INodeType` 新增可选钩子 `MigrateLegacy(PipelineNodeModel)`
- `ScriptNodeConfig`：删除 `WorkingDirectory` / `TimeoutSeconds` / `ContinueOnFailure`；
  新增 `List<string> ProjectPaths`（程序化键列表，**不暴露给面板**）；校验改为「有 ProjectPaths 时无需 ScriptPath」
- `MSBuildNodeType.MigrateLegacy` —— **顺带修复一个已经存在的回归**：Step 1 删掉 MSBuild 的
  legacy 分支后，旧模板的 MSBuild 节点（无 `Config`）会静默变成「不可执行节点」
- `ScriptNode` / `ScriptNodeParams` → `internal`；`ScriptPlugin` 改注册节点类型
- `PipelineCanvasViewModel.FromModel` → 载入后 `LegacyNodeUpgrader.UpgradeAll`
- `MainViewModel.BuildAsync` 的 Scripts stage → `ScriptNodeType.CreateNode`
- `ParameterItemViewModel.Value` setter → 拒绝向 `string/int/double/bool` 之外的类型写回
  （防止把面板上的文本写进集合属性而抛 `ArgumentException`）

**删除**

- `Plugins/Script/ScriptNodeFactory.cs`、`PipelineWindowViewModel.CreateScriptNode` 与 switch 分支、
  `NodePropertiesPanel.xaml` 的 Script 手写段、`OnBrowseScriptClick`、`BrowseAndLoadScript`

**测试**：`PluginHostingTests` 中「未迁移节点仍用工厂」的用例改用 `GitPlugin` / `VersionPlugin`
（Script 已迁移，不再是「未迁移」样本）
