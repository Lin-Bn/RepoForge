using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.Services;
using RepoForge.ViewModels;

namespace RepoForge.Tests;

/// <summary>
/// 真实 WPF 窗口级测试：用**临时数据根**（环境变量覆盖）构造 <see cref="MainWindow"/>，
/// 验证工具栏工作区下拉的绑定、标题跟随与切换，全程不碰真实的 %LocalAppData% 与用户工程。
/// <para>
/// 覆盖的环境变量见 <see cref="WorkspaceService"/>：<c>REPOFORGE_DATA_ROOT</c> /
/// <c>REPOFORGE_LEGACY_ROOT</c>。
/// </para>
/// </summary>
[TestClass]
public class WindowUiTests
{
    private static void RunOnSta(Action action, int timeoutSeconds = 30)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(timeoutSeconds)),
            $"UI 操作未在 {timeoutSeconds}s 内完成——疑似死循环或界面阻塞。");
        Assert.IsNull(error, error?.ToString());
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public void MainWindow_BindsWorkspaceSelectorAndFollowsSwitch()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        var previousRoot = Environment.GetEnvironmentVariable("REPOFORGE_DATA_ROOT");
        var previousLegacy = Environment.GetEnvironmentVariable("REPOFORGE_LEGACY_ROOT");

        // 关键：把数据根整体指向临时目录，测试不会读写真实的 %LocalAppData%\RepoForge
        Environment.SetEnvironmentVariable("REPOFORGE_DATA_ROOT", root);
        Environment.SetEnvironmentVariable("REPOFORGE_LEGACY_ROOT", legacy);
        try
        {
            RunOnSta(() =>
            {
                var service = new WorkspaceService();      // 走环境变量覆盖
                var vm = new MainViewModel(service);
                var window = new MainWindow(vm);
                window.ShowActivated = false;
                window.Show();
                window.UpdateLayout();

                Assert.AreEqual("RepoForge — 默认工作区", window.Title, "标题应跟随当前工作区。");
                Assert.AreEqual(1, vm.Workspaces.Count);

                var selector = FindWorkspaceSelector(window, vm);
                Assert.IsNotNull(selector, "工具栏里应能找到绑定 Workspaces 的下拉框。");
                Assert.AreEqual(1, selector.Items.Count);
                Assert.AreSame(vm.CurrentWorkspace, selector.SelectedItem,
                    "下拉选中项应与当前工作区一致（绑定按 Id 匹配实例）。");

                // 新建并切换：标题、下拉选中项、列表项数都应同步
                var second = vm.AddWorkspace("第二个");
                window.UpdateLayout();

                Assert.AreEqual("RepoForge — 第二个", window.Title);
                Assert.AreEqual(2, selector.Items.Count);
                Assert.AreSame(second, selector.SelectedItem);

                // 切回默认工作区
                vm.CurrentWorkspace = vm.Workspaces.First(w =>
                    w.Id == WorkspaceService.DefaultWorkspaceId);
                window.UpdateLayout();

                Assert.AreEqual("RepoForge — 默认工作区", window.Title);
                Assert.AreSame(vm.CurrentWorkspace, selector.SelectedItem);

                // 临时数据根确实生效：工作区目录长在临时目录下
                StringAssert.StartsWith(vm.CurrentWorkspace!.Directory, root);

                window.Close();
                vm.Dispose();
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("REPOFORGE_DATA_ROOT", previousRoot);
            Environment.SetEnvironmentVariable("REPOFORGE_LEGACY_ROOT", previousLegacy);
        }
    }

    [TestMethod]
    public void MainWindow_ShowsMigratedWorkspaceDataWithoutTouchingRealProfile()
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        var previousRoot = Environment.GetEnvironmentVariable("REPOFORGE_DATA_ROOT");
        var previousLegacy = Environment.GetEnvironmentVariable("REPOFORGE_LEGACY_ROOT");

        // 旧版配置放在"程序目录"（这里用临时 legacy 目录模拟），应被迁移进默认工作区
        File.WriteAllText(Path.Combine(legacy, "projects.json"),
            """{"Projects":[{"Name":"Demo","FilePath":"C:\\repo\\Demo.csproj"}]}""");
        Environment.SetEnvironmentVariable("REPOFORGE_DATA_ROOT", root);
        Environment.SetEnvironmentVariable("REPOFORGE_LEGACY_ROOT", legacy);
        try
        {
            RunOnSta(() =>
            {
                var vm = new MainViewModel(new WorkspaceService());
                var window = new MainWindow(vm);
                window.ShowActivated = false;
                window.Show();
                window.UpdateLayout();

                Assert.AreEqual(1, vm.Projects.Count, "迁移过来的工程应出现在列表里。");
                Assert.AreEqual("Demo", vm.Projects[0].Name);

                var migrated = Path.Combine(root, "workspaces", WorkspaceService.DefaultWorkspaceId, "projects.json");
                Assert.IsTrue(File.Exists(migrated), "迁移目标应位于临时数据根下。");
                Assert.IsTrue(File.Exists(Path.Combine(legacy, "projects.json")), "旧文件应保留（复制而非移动）。");

                window.Close();
                vm.Dispose();
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("REPOFORGE_DATA_ROOT", previousRoot);
            Environment.SetEnvironmentVariable("REPOFORGE_LEGACY_ROOT", previousLegacy);
        }
    }

    private static ComboBox? FindWorkspaceSelector(DependencyObject root, MainViewModel vm)
    {
        foreach (var child in Descendants(root))
            if (child is ComboBox combo && ReferenceEquals(combo.ItemsSource, vm.Workspaces))
                return combo;
        return null;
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
}
