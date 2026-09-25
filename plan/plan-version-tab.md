# 🎯 继续方案实现：依赖波次构建 + Version Tab 仓库列表

## Understanding
两项功能互相独立，均为现有架构的自然延伸：
- 依赖波次：在 BuildAsync 中将拓扑排序结果再分层，同一波内无依赖关系的项目可真正并行
- Version Tab 仓库列表：在 Version Tab 的详情侧边栏顶部加一个 ListBox，绑定 Repos 集合，允许用户切换当前编辑的仓库

## Key Files
- RepoForge\ViewModels\MainViewModel.cs — 添加 BuildWaves 方法，修改 BuildAsync 的 Stage 构建逻辑
- RepoForge\MainWindow.xaml — Version Tab 详情面板增加仓库列表

**进度**: 100% [██████████]

**上次更新时间**: 2026-05-18 14:28:55

## 📝 计划步骤
- ✅ **在 MainViewModel 中实现 BuildWaves 静态方法**
- ✅ **修改 BuildAsync 的 Stage 构建逻辑，使用波次分组**
- ✅ **在 MainWindow.xaml Version Tab 详情面板顶部加入仓库 ListBox**
- ✅ **构建验证**

