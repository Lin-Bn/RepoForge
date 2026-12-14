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

                var inspector = Descendants(window).OfType<ProjectInspectorView>().Single();
                Assert.IsFalse(inspector.IsVisible, "默认不展开右侧 Inspector。");

                vm.IsProjectInspectorOpen = true;
                window.UpdateLayout();
                Assert.IsTrue(inspector.IsVisible, "打开详情后 Inspector 应显示。");
                Assert.AreSame(project, inspector.DataContext,
                    "Inspector 应绑定当前选中工程。");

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
