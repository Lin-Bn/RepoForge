using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.Plugins;
using RepoForge.ViewModels;
using RepoForge.ViewModels.Pipeline;
using RepoForge.Views;
using RepoForge.Views.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 全局主题回归：所有窗口共享同一窗口壳（背景/字体/图标），
/// 且确认类窗口的主操作使用 PrimaryButtonStyle，而不是默认 WPF 按钮。
/// </summary>
[TestClass]
public class UnifiedThemeTests
{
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
        thread.Join(TimeSpan.FromSeconds(30));
        if (failure != null) throw new AssertFailedException(failure.Message, failure);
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

    private static void AssertSharedChrome(Window window, string name)
    {
        window.ShowActivated = false;
        window.Show();
        window.UpdateLayout();

        Assert.IsNotNull(window.Icon, $"{name} 应使用统一的窗口图标。");
        var background = (window.Background as SolidColorBrush)?.Color;
        Assert.AreEqual(Color.FromRgb(0xF6, 0xF7, 0xF9), background,
            $"{name} 应使用统一的 Quiet Workspace 背景。");
        StringAssert.Contains(window.FontFamily?.Source ?? string.Empty, "Segoe UI",
            $"{name} 应使用统一字体。");
    }

    private static Button FindButton(Window window, string content)
        => Descendants(window).OfType<Button>().First(b => b.Content?.ToString() == content);

    private static void AssertPrimary(Window window, string content)
    {
        var expected = (Style)window.FindResource("PrimaryButtonStyle");
        Assert.AreSame(expected, FindButton(window, content).Style,
            $"“{content}”应是主操作按钮。");
    }

    [TestMethod]
    public void Dialogs_UseSharedChromeAndPrimaryActions()
    {
        RunOnSta(() =>
        {
            var manager = new ProjectManagerWindow { DataContext = new ProjectManagerViewModel([]) };
            try
            {
                AssertSharedChrome(manager, "ProjectManagerWindow");
                AssertPrimary(manager, "OK");
            }
            finally { manager.Close(); }

            var apply = new ApplyConfirmWindow(
                [new RepoApplyRow("Demo", "V1.0.0")],
                ["Commit", "Tag", "Push"]);
            try
            {
                AssertSharedChrome(apply, "ApplyConfirmWindow");
                AssertPrimary(apply, "Apply");
            }
            finally { apply.Close(); }

            var confirm = new OperationConfirmWindow(new OperationConfirmArgs(
                "Confirm", "Run build", "Project", "Action",
                [new OperationConfirmRow("Demo", "Debug")]));
            try
            {
                AssertSharedChrome(confirm, "OperationConfirmWindow");
                AssertPrimary(confirm, "Confirm");
            }
            finally { confirm.Close(); }

            var name = new WorkspaceNameWindow("工作区", "Default");
            try
            {
                AssertSharedChrome(name, "WorkspaceNameWindow");
                AssertPrimary(name, "确定");
            }
            finally { name.Close(); }
        });
    }

    [TestMethod]
    public void PipelineWindow_UsesSharedChromeAndPrimaryRun_NoSystemToolBar()
    {
        RunOnSta(() =>
        {
            var window = new PipelineWindow(null, new PluginLoader());
            try
            {
                AssertSharedChrome(window, "PipelineWindow");

                Assert.AreEqual(0, Descendants(window).OfType<ToolBar>().Count(),
                    "WPF 系统 ToolBar 会带来灰底/抓手，应换成统一的自定义命令栏。");

                var vm = (PipelineWindowViewModel)window.DataContext;
                var run = Descendants(window).OfType<Button>()
                    .Single(b => ReferenceEquals(b.Command, vm.ExecuteCommand));
                Assert.AreSame((Style)window.FindResource("PrimaryButtonStyle"), run.Style,
                    "“Run Pipeline”应是主操作按钮。");
            }
            finally { window.Close(); }
        });
    }

    [TestMethod]
    public void MainWindow_Inputs_UseThemedTemplates()
    {
        RunOnSta(() =>
        {
            var root = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "legacy"));
            var window = new MainWindow(new MainViewModel(new RepoForge.Services.WorkspaceService(
                root, Path.Combine(root, "legacy"))))
            {
                ShowActivated = false
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                var combo = Descendants(window).OfType<ComboBox>().First();
                Assert.IsNotNull(combo.Template.FindName("PART_Popup", combo),
                    "所有 ComboBox 应使用统一圆角模板（而不是系统默认 3D 外观）。");

                Assert.IsTrue(Descendants(window).OfType<TextBox>().Any(b => b.IsVisible &&
                        b.Template?.FindName("PART_ContentHost", b) != null),
                    "所有 TextBox 应使用统一圆角模板。");

                Assert.IsTrue(Descendants(window).OfType<CheckBox>().Any(c => c.IsVisible &&
                        c.Template?.FindName("Box", c) != null),
                    "所有 CheckBox 应使用统一方框/蓝勾模板。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
                try { Directory.Delete(root, recursive: true); } catch { }
            }
        });
    }
}
