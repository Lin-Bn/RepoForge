# 🎯 并行配置 UI 实现

## Understanding
MainViewModel 已有 BuildExecutionMode / BuildMaxParallelism / AvailableExecutionModes，需要在工具栏暴露给用户，并用转换器将枚举值显示为友好文字。

## Key Files
- RepoForge\MainWindow.xaml — 工具栏中加入控件
- RepoForge\ViewModels\StageExecutionModeConverter.cs — 新建枚举显示转换器

**进度**: 100% [██████████]

**上次更新时间**: 2026-05-18 14:12:31

## 📝 计划步骤
- ✅ **新建 StageExecutionModeConverter（IValueConverter：枚举 → 中文显示名）**
- ✅ **修改 MainWindow.xaml：添加命名空间、声明转换器资源、在工具栏 Config 区域后插入执行模式 ComboBox 和 MaxParallelism TextBox**
- ✅ **构建验证**

