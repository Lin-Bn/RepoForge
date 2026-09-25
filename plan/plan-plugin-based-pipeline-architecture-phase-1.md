# 🎯 Plugin-Based Pipeline Architecture — Phase 1 完整实现

## Understanding
在现有的 WPF/MVVM 代码库基础上，引入插件化 Pipeline 执行架构。核心目标：
- 定义最小核心层（Pipeline 抽象 + Plugin 契约）
- 将现有 BuildService / GitService / ScriptService 包装为内置插件
- MainViewModel 通过 PipelineExecutor 驱动执行，现有 UI 保持不变
- 为未来串/并行扩展、动态插件加载预留接口

## Assumptions
- 不改动现有 UI/XAML，保持 UX 不变
- Phase 1 插件直接编译在同一程序集中（内置插件），未来通过 PluginLoader 支持外部 dll
- 并行执行在阶段（Stage）级别配置，节点（Node）在阶段内可串行或并行
- Summary tree（SummaryEntry）复用现有实现，由 PipelineExecutor 回调驱动
- 不删除现有服务类，节点作为薄包装层调用它们

## Approach
新增 `Pipeline/` 和 `Plugins/` 两个命名空间目录。Pipeline 层定义执行抽象；Plugins 层定义扩展契约和内置实现。MainViewModel 中的 BuildAsync/GitPullAsync 改为构造 PipelineDefinition 再交给 PipelineExecutor 执行，原有 Summary tree 回调逻辑保留但迁移到 PipelineExecutor 统一处理。

## Key Files
- `RepoForge/Pipeline/` - 新建：核心执行抽象
- `RepoForge/Plugins/` - 新建：插件契约 + 内置插件
- `RepoForge/ViewModels/MainViewModel.cs` - 修改：接入 PipelineExecutor

**进度**: 100% [██████████]

**上次更新时间**: 2026-05-18 13:56:36

## 📝 计划步骤
- ✅ **创建 Pipeline 核心抽象（NodeResult, PipelineContext, IPipelineNode, PipelineStage, PipelineDefinition）**
- ✅ **创建 PipelineExecutor（串行/并行调度，回调 Summary 系统）**
- ✅ **创建 Plugin 契约（IPipelineNodeFactory, IPlugin, PluginLoader）**
- ✅ **创建内置 BuildPlugin（BuildNodeFactory + BuildNode，包装 BuildService）**
- ✅ **创建内置 GitPlugin（GitPullNodeFactory + GitPullNode，包装 GitService）**
- ✅ **创建内置 ScriptPlugin（ScriptNodeFactory + ScriptNode，包装 ScriptService）**
- ✅ **注册内置插件到 PluginLoader，并在 MainViewModel 初始化**
- ✅ **重构 MainViewModel.BuildAsync() 使用 PipelineExecutor**
- ✅ **重构 MainViewModel.GitPullAsync() 使用 PipelineExecutor**
- ✅ **构建验证，确认编译通过**

