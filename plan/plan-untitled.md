# 🎯 修复剩余方案未实现项

## 理解
代码大体完整，但存在以下实际缺陷：
1. 并行节点共享 `PipelineContext` 时 `Events` 字段被竞争覆盖（数据竞争 bug）
2. 窗口关闭时 `_cts` 未释放
3. `_activeSteps` key 以 `task.TaskLabel` 为 nodeName，但并行时同名节点冲突

## 关键文件
- RepoForge\Pipeline\PipelineExecutor.cs - Events 注入处
- RepoForge\Pipeline\PipelineContext.cs - Events 字段
- RepoForge\MainWindow.xaml.cs - 窗口关闭处理
- RepoForge\ViewModels\MainViewModel.cs - _activeSteps key 冲突

**进度**: 100% [██████████]

**上次更新时间**: 2026-05-18 14:44:12

## 📝 计划步骤
- ✅ **修复并行并发 Events 竞争：将 Events 从 PipelineContext 移入 ExecuteNodeAsync 局部作用域，改用 NodeExecutionEvents 直传参数给 node.ExecuteAsync**
- ✅ **修复 _activeSteps key 冲突：用 TaskSummary 实例本身作 key 而非 string**
- ✅ **窗口关闭时取消并释放 _cts**

