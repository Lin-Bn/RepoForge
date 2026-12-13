using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// 主界面重设计的 UI 级回归：新的命令栏/设置抽屉/范围摘要/问题与汇总 Tab，以及工程筛选。
/// 不依赖真实运行，只验证真实窗口里的绑定与布局。
/// </summary>
[TestClass]
public class RedesignUiTests
{
    private static void RunOnSta(Action action, int timeoutSeconds = 30)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(timeoutSeconds)))
            Assert.Fail($"STA 线程超过 {timeoutSeconds}s 未结束。");
        if (failure != null)
            throw new AssertFailedException(failure.Message, failure);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var grandChild in Descendants(child))
                yield return grandChild;
        }
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string root)
    {
        try { Directory.Delete(root, recursive: true); } catch { /* 清理失败不影响结论 */ }
    }

    [TestMethod]
    public void MainWindow_NewLayout_ShowsRunScopeSettingsAndFourTabs()
    {
        RunOnSta(() =>
        {
        var root = NewTempDir();
        var legacy = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacy);
        MainWindow? window = null;
        try
        {
            var vm = new MainViewModel(new WorkspaceService(root, legacy));
            window = new MainWindow(vm) { ShowActivated = false };
            window.Show();
            window.UpdateLayout();

            Assert.IsNotNull(
                Descendants(window).OfType<Button>().FirstOrDefault(b => ReferenceEquals(b.Command, vm.BuildCommand)),
                "命令栏应有绑定 BuildCommand 的主「运行」按钮。");

            var settings = window.FindName("SettingsToggle") as ToggleButton;
            Assert.IsNotNull(settings, "命令栏应有「设置」抽屉开关。");
            Assert.AreEqual("⚙ 设置", settings!.Content?.ToString());

            settings.IsChecked = true;
            window.UpdateLayout();
            Assert.IsTrue(
                Descendants(window).OfType<CheckBox>()
                    .Any(cb => cb.Content?.ToString() == "运行前确认"),
                "打开设置抽屉后应能看到「运行前确认」开关。");

            Assert.AreEqual(4, window.MainTabControl.Items.Count,
                "底部应有 问题 / 汇总 / 构建输出 / 版本 四个页签。");
            var headers = window.MainTabControl.Items.OfType<TabItem>()
                .Select(t => (t.Header as TextBlock)?.Text ?? string.Empty)
                .ToList();
            CollectionAssert.Contains(headers, "⚠  问题");
            CollectionAssert.Contains(headers, "🌳  汇总");

            Assert.IsTrue(
                Descendants(window).OfType<TextBlock>().Any(t => t.Text.Contains("已选")),
                "命令栏应显示「已选/总数」的范围摘要。");
        }
        finally
        {
            if (window?.IsLoaded == true) window.Close();
            Cleanup(root);
        }
        });
    }

    [TestMethod]
    public void ProjectFilter_OnlyChangesVisibleRows_NotSelectionScope()
    {
        RunOnSta(() =>
        {
        var root = NewTempDir();
        var legacy = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacy);
        MainWindow? window = null;
        try
        {
            var workspace = new WorkspaceService(root, legacy).ResolveStartupWorkspace();
            new ProjectConfigService(workspace.Directory).Save(new ProjectConfig
            {
                Projects =
                [
                    new ProjectEntry { Name = "Alpha", FilePath = Path.Combine(root, "a", "Alpha.csproj") },
                    new ProjectEntry { Name = "Beta", FilePath = Path.Combine(root, "b", "Beta.csproj") }
                ]
            });

            var vm = new MainViewModel(new WorkspaceService(root, legacy));
            window = new MainWindow(vm) { ShowActivated = false };
            window.Show();
            window.UpdateLayout();

            Assert.AreEqual("2/2 已选", vm.SelectionSummary);

            vm.ProjectFilter = "Beta";
            window.UpdateLayout();

            var visible = vm.ProjectsView.Cast<ProjectItem>().Select(p => p.Name).ToList();
            CollectionAssert.AreEqual(new[] { "Beta" }, visible,
                "筛选只应影响可见行，不应改动工程集合。");
            Assert.AreEqual(2, vm.Projects.Count, "筛选不应改变批量操作的范围。");
            Assert.AreEqual("2/2 已选", vm.SelectionSummary,
                "范围摘要必须仍按全部工程计算，而不是按筛选结果。");

            var list = Descendants(window).OfType<ListView>()
                .FirstOrDefault(lv => ReferenceEquals(lv.ItemsSource, vm.ProjectsView));
            Assert.IsNotNull(list, "左侧列表应绑定 ProjectsView。");
            Assert.AreEqual(1, list!.Items.Count, "筛选后列表应只剩 Beta。");
        }
        finally
        {
            if (window?.IsLoaded == true) window.Close();
            Cleanup(root);
        }
        });
    }
}
