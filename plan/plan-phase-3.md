# 🎯 继续整体方案实现 — Phase 3

## Understanding
Phase 2 完成了外部插件加载、VersionPlugin、代码去重、并行配置属性及 UI 控件。
本阶段解决三个剩余核心问题：
1. **Pipeline 设置持久化**：BuildExecutionMode/MaxParallelism/GlobalConfiguration 重启后丢失，需保存到 projects.json
2. **Git Pull 并行配置**：与 Build 对等，暴露 GitExecutionMode + GitMaxParallelism
3. **VersionManagerViewModel → Pipeline 路由**：ApplySelectedAsync 的 Save 步骤通过 PipelineExecutor 执行，Summary 面板能显示版本操作进度

## Key Files
- RepoForge\Models\ProjectConfig.cs — 扩展 AppSettings
- RepoForge\Services\ProjectConfigService.cs — 分离应用设置存取
- RepoForge\ViewModels\MainViewModel.cs — 持久化读写、Git 并行属性
- RepoForge\MainWindow.xaml — Git Pull 并行 UI 控件

**进度**: 100% [██████████]

**上次更新时间**: 2026-05-23

## 📝 计划步骤
- ✅ **扩展 ProjectConfig：新增 AppSettings 类（存 BuildExecutionMode、BuildMaxParallelism、GitExecutionMode、GitMaxParallelism、GlobalConfiguration）**
- ✅ **扩展 ProjectConfigService：新增 LoadSettings / SaveSettings（独立 settings.json）**
- ✅ **修改 MainViewModel：构造时加载设置，各配置属性 setter 触发保存；新增 GitExecutionMode / GitMaxParallelism 属性；GitPullAsync 阶段使用 Git 并行配置**
- ✅ **修改 MainWindow.xaml：在 Git Pull 按钮附近增加 Git 并行模式控件（与 Build 对称）**
- ✅ **构建验证**

