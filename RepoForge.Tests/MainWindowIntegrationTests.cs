using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using System.Windows.Media;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;

namespace RepoForge.Tests;

/// <summary>主窗口集成：内联 Inspector 与任务栏进度由 MainWindow 真正驱动。</summary>
[TestClass]
public class MainWindowIntegrationTests
{
    [TestMethod]
    public void MainWindow_Inspector_TracksSelectedProjectAndToggle()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                var project = new ProjectItem { Name = "Demo", FilePath = @"C:\demo\Demo.csproj" };
                vm.Projects.Add(project);
                vm.SelectedProject = project;

                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                var inspector = Descendants(window).OfType<ProjectInspectorEditorView>().Single();
                Assert.IsFalse(inspector.IsVisible, "默认不展开右侧 Inspector。");

                vm.IsProjectInspectorOpen = true;
                window.UpdateLayout();
                Assert.IsTrue(inspector.IsVisible, "打开详情后 Inspector 应显示。");
                var editor = inspector.DataContext as ProjectInspectorViewModel;
                Assert.IsNotNull(editor, "Inspector 应绑定完整编辑 ViewModel。");
                Assert.AreSame(project, editor!.Project,
                    "Inspector 编辑器应绑定当前选中工程。");

                vm.CloseProjectInspectorCommand.Execute(null);
                window.UpdateLayout();
                Assert.IsFalse(inspector.IsVisible);
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    [TestMethod]
    public void MainWindow_TaskbarProgress_TracksOperationRunning()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                Assert.IsNotNull(window.TaskbarItemInfo, "MainWindow 应挂接 TaskbarItemInfo。");
                Assert.AreEqual(TaskbarItemProgressState.None, window.TaskbarItemInfo!.ProgressState);

                vm.IsBuilding = true;
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate,
                    window.TaskbarItemInfo.ProgressState,
                    "运行中任务栏应显示不确定进度。");

                vm.IsBuilding = false;
                Assert.AreEqual(TaskbarItemProgressState.None,
                    window.TaskbarItemInfo.ProgressState,
                    "运行结束后应清除任务栏进度。");
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    [TestMethod]
    public void MainWindow_CommandPaletteCatalog_ExposesCoreCommandsAndGestures()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                window = new MainWindow(vm) { ShowActivated = false };

                var commands = window.BuildPaletteCommands(vm);
                Assert.IsTrue(commands.Count >= 10, "命令面板应暴露主窗口核心命令。");
                Assert.AreEqual("F5", commands.Single(c => c.Title == "运行所选工程").Gesture);
                Assert.AreEqual("Ctrl+Shift+G", commands.Single(c => c.Title == "Git Pull").Gesture);
                Assert.AreEqual("F1", commands.Single(c => c.Title == "快捷键帮助").Gesture);
                Assert.IsNotNull(commands.SingleOrDefault(c => c.Title == "切换工程详情侧栏"),
                    "命令面板应能切换内联工程详情。");
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    [TestMethod]
    public void MainWindow_TaskbarProgress_Succeeded_ShowsCompletedThenResetsToNone()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                // 浏览器测试不等待真实的 2 秒：注入复位调度，手动决定何时执行。
                var resets = new List<Action>();
                window.TaskbarResultResetScheduler = resets.Add;

                vm.CompleteRunSummary(succeeded: 2, failed: 0, cancelled: false);

                Assert.IsNotNull(window.TaskbarItemInfo, "MainWindow 应挂接 TaskbarItemInfo。");
                Assert.AreEqual(TaskbarItemProgressState.Normal,
                    window.TaskbarItemInfo!.ProgressState,
                    "成功结束应显示完成状态。");
                Assert.AreEqual(1d, window.TaskbarItemInfo.ProgressValue);
                Assert.AreEqual(RunOutcome.Succeeded, vm.LastRunResult?.Outcome);
                Assert.AreEqual(2, vm.LastRunResult!.SucceededCount);
                Assert.AreEqual(1, resets.Count, "成功后应安排一次短暂停留后的复位。");

                resets[0]();
                Assert.AreEqual(TaskbarItemProgressState.None,
                    window.TaskbarItemInfo.ProgressState,
                    "短暂停留后应复位为无进度。");
                Assert.AreEqual(0d, window.TaskbarItemInfo.ProgressValue);
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    [TestMethod]
    public void MainWindow_TaskbarProgress_Failed_ShowsErrorThenResetsToNone()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                var resets = new List<Action>();
                window.TaskbarResultResetScheduler = resets.Add;

                vm.CompleteRunSummary(succeeded: 0, failed: 1, cancelled: false);

                Assert.IsNotNull(window.TaskbarItemInfo);
                Assert.AreEqual(TaskbarItemProgressState.Error,
                    window.TaskbarItemInfo!.ProgressState,
                    "失败结束应显示错误状态。");
                Assert.AreEqual(1d, window.TaskbarItemInfo.ProgressValue);
                Assert.AreEqual(RunOutcome.Failed, vm.LastRunResult?.Outcome);
                Assert.AreEqual(1, vm.LastRunResult!.FailedCount);
                Assert.AreEqual(1, resets.Count);

                resets[0]();
                Assert.AreEqual(TaskbarItemProgressState.None,
                    window.TaskbarItemInfo.ProgressState,
                    "短暂停留后应复位为无进度。");
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    [TestMethod]
    public void MainWindow_TaskbarProgress_Cancelled_ClearsImmediately()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                var resets = new List<Action>();
                window.TaskbarResultResetScheduler = resets.Add;

                vm.IsBuilding = true;
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate,
                    window.TaskbarItemInfo!.ProgressState);

                vm.IsBuilding = false;
                vm.CompleteRunSummary(succeeded: 0, failed: 0, cancelled: true);

                Assert.AreEqual(TaskbarItemProgressState.None,
                    window.TaskbarItemInfo.ProgressState,
                    "取消不应残留完成/错误状态。");
                Assert.AreEqual(RunOutcome.Cancelled, vm.LastRunResult?.Outcome);
                Assert.IsTrue(vm.LastRunResult!.Cancelled);
                Assert.AreEqual(0, resets.Count, "取消直接清除，不需要延时复位。");
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    [TestMethod]
    public void MainWindow_TaskbarProgress_ConsecutiveRuns_DoNotLeaveStaleResult()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                var resets = new List<Action>();
                window.TaskbarResultResetScheduler = resets.Add;

                // 第一次成功：完成状态 + 待复位回调 R0
                vm.CompleteRunSummary(succeeded: 1, failed: 0, cancelled: false);
                Assert.AreEqual(TaskbarItemProgressState.Normal,
                    window.TaskbarItemInfo!.ProgressState);
                Assert.AreEqual(1, resets.Count);
                var staleReset = resets[0];

                // 连续第二次运行开始：不确定进度，旧复位不能清掉它
                vm.IsBuilding = true;
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate,
                    window.TaskbarItemInfo.ProgressState);
                staleReset();
                Assert.AreEqual(TaskbarItemProgressState.Indeterminate,
                    window.TaskbarItemInfo.ProgressState,
                    "第一次运行的复位回调不应清掉第二次运行的不确定进度。");

                // 第二次失败结束：错误状态；第一次的过期复位仍不能清掉它
                vm.IsBuilding = false;
                vm.CompleteRunSummary(succeeded: 0, failed: 2, cancelled: false);
                Assert.AreEqual(TaskbarItemProgressState.Error,
                    window.TaskbarItemInfo.ProgressState);
                staleReset();
                Assert.AreEqual(TaskbarItemProgressState.Error,
                    window.TaskbarItemInfo.ProgressState,
                    "过期回调不应清掉后一次运行的结果。");

                // 只有第二次运行自己的复位回调生效
                Assert.AreEqual(2, resets.Count);
                resets[1]();
                Assert.AreEqual(TaskbarItemProgressState.None,
                    window.TaskbarItemInfo.ProgressState,
                    "最后一次运行的结果应正常复位。");
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    [TestMethod]
    public void MainWindow_WorkspaceCombo_ShowsWorkspaceName_NotTypeName()
    {
        RunOnSta(() =>
        {
            var root = NewTempDir();
            var legacy = NewTempDir();
            MainWindow? window = null;
            try
            {
                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                var combo = Descendants(window).OfType<ComboBox>()
                    .First(c => ReferenceEquals(c.ItemsSource, vm.Workspaces));
                var expected = vm.CurrentWorkspace?.Name;
                Assert.IsFalse(string.IsNullOrWhiteSpace(expected));
                Assert.IsTrue(Descendants(combo).OfType<TextBlock>()
                        .Any(t => t.Text == expected),
                    "工作区下拉应显示名称，而不是 WorkspaceInfo 类型名。");
                Assert.IsFalse(Descendants(combo).OfType<TextBlock>()
                        .Any(t => t.Text.Contains("WorkspaceInfo", StringComparison.Ordinal)),
                    "工作区下拉不应显示类型名。");
            }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                Cleanup(root, legacy);
            }
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), "主窗口集成测试超时。");
        if (failure != null) throw new AssertFailedException(failure.ToString(), failure);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(params string[] dirs)
    {
        foreach (var dir in dirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
