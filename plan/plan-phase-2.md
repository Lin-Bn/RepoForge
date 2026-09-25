# 🎯 继续整体方案实现 — Phase 2

## Understanding
Phase 1 已完成：Pipeline核心、Plugin合约、内置Build/Git/Script插件、MainViewModel重构，构建通过。
本阶段继续实现以下遗留内容：
1. **外部插件 DLL 动态加载**（PluginLoader 扩展）
2. **Version 编辑能力插件化**（VersionPlugin）
3. **UI 阶段并行设置暴露**（PipelineStageSettings 配置对话框或侧栏）
4. **健壮性补全**：GitPullNode 重用 GitService 的共享 RunGitAsync，避免代码重复

## Key Files
- RepoForge\Plugins\PluginLoader.cs - 需增加外部DLL加载
- RepoForge\Plugins\IPlugin.cs - 插件合约
- RepoForge\Services\VersionService.cs - Version 服务逻辑
- RepoForge\ViewModels\VersionManagerViewModel.cs - 现有版本管理VM
- RepoForge\Pipeline\PipelineStage.cs - 并行模式配置
- RepoForge\ViewModels\MainViewModel.cs - 驱动层

## Approach
- 先读取关键文件内容确认现状
- 外部DLL加载：在 PluginLoader 添加 `LoadFromDirectory(string dir)` 方法，扫描目录下的 .dll 文件，通过 AssemblyLoadContext 加载并反射实例化所有 `IPlugin` 实现
- Version 插件化：新建 `RepoForge\Plugins\Version\` 目录，创建 `VersionNode`/`VersionNodeFactory`/`VersionPlugin`，封装现有 `VersionService`
- UI 并行配置：在 MainViewModel 暴露 `StageExecutionMode` 和 `MaxParallelism` 属性供 XAML 绑定
- GitPullNode 代码整合：让它复用 `GitService.RunGitAsync`（将 `RunGitAsync` 改为 `internal static`）

**进度**: 100% [██████████]

**上次更新时间**: 2026-05-18 14:08:55

## 📝 计划步骤
- ✅ **读取并理解 PluginLoader、IPlugin、VersionService、MainViewModel 全貌**
- ✅ **扩展 PluginLoader 添加外部 DLL 动态加载能力**
- ✅ **新建 VersionPlugin（VersionNode + VersionNodeFactory + VersionPlugin）**
- ✅ **修改 GitPullNode 复用 GitService.RunGitAsync（避免代码重复）**
- ✅ **MainViewModel 增加并行配置属性（ExecutionMode + MaxParallelism）并连接到 BuildAsync 的阶段定义**
- ✅ **执行构建验证**

