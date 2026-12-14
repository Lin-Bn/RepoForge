using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using System.Windows.Shell;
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
        Assert.IsTrue(Descendants(window).OfType<RepoForge.Controls.WindowTitleBar>().Any(),
            $"{name} 应使用自绘标题栏。");
        Assert.AreEqual(WindowStyle.None, window.WindowStyle,
            $"{name} 不应再使用系统标题栏。");
        Assert.IsNotNull(WindowChrome.GetWindowChrome(window),
            $"{name} 应保留 WindowChrome 的拖动/缩放区域。");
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
                var managerBar = Descendants(manager).OfType<RepoForge.Controls.WindowTitleBar>().First();
                Assert.AreEqual(Visibility.Visible,
                    ((Button)managerBar.FindName("MaximizeButton")).Visibility,
                    "可缩放窗口应显示最大化按钮。");
            }
            finally { manager.Close(); }

            var apply = new ApplyConfirmWindow(
                [new RepoApplyRow("Demo", "V1.0.0")],
                ["Commit", "Tag", "Push"]);
            try
            {
                AssertSharedChrome(apply, "ApplyConfirmWindow");
                AssertPrimary(apply, "应用");
                var applyBar = Descendants(apply).OfType<RepoForge.Controls.WindowTitleBar>().First();
                Assert.AreEqual(Visibility.Collapsed,
                    ((Button)applyBar.FindName("MaximizeButton")).Visibility,
                    "不可缩放的对话框应隐藏最大化/最小化按钮。");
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
                Assert.AreSame((Style)window.FindResource("PrimaryIconTextButtonStyle"), run.Style,
                    "“Run Pipeline”应使用公共 IconTextButton 主按钮样式。");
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

                Assert.AreEqual(WindowStyle.None, window.WindowStyle,
                    "主窗口也应使用自绘标题栏，而不是系统标题栏。");
                var titleBar = Descendants(window).OfType<RepoForge.Controls.WindowTitleBar>().FirstOrDefault();
                Assert.IsNotNull(titleBar, "主窗口应渲染 WindowTitleBar。");
                Assert.AreEqual(1d, titleBar!.TranslatePoint(new Point(0, 0), window).Y,
                    "自绘标题栏应位于窗口最顶部（不存在系统标题栏）。");

                var combo = Descendants(window).OfType<ComboBox>().First();
                Assert.IsNotNull(combo.Template.FindName("PART_Popup", combo),
                    "所有 ComboBox 应使用统一圆角模板（而不是系统默认 3D 外观）。");
                combo.IsDropDownOpen = true;
                window.UpdateLayout();
                Assert.IsTrue(((Popup)combo.Template.FindName("PART_Popup", combo)).IsOpen,
                    "ComboBox 下拉必须能打开（自定义模板不能破坏 Popup 绑定）。");

                Assert.IsTrue(Descendants(window).OfType<TextBox>().Any(b => b.IsVisible &&
                        b.Template?.FindName("PART_ContentHost", b) != null),
                    "所有 TextBox 应使用统一圆角模板。");

                var check = Descendants(window).OfType<CheckBox>().First(c => c.IsVisible);
                var checkBox = (Border)check.Template.FindName("Box", check);
                var checkContent = (ContentPresenter)check.Template.FindName("ContentSite", check);
                Assert.IsNotNull(checkBox, "所有 CheckBox 应使用统一方框/蓝勾模板。");
                Assert.IsNotNull(checkContent, "CheckBox 内容应使用公共模板。");
                var boxCenter = checkBox.TranslatePoint(new Point(0, 0), check).Y + checkBox.ActualHeight / 2;
                var contentCenter = checkContent.TranslatePoint(new Point(0, 0), check).Y + checkContent.ActualHeight / 2;
                Assert.AreEqual(boxCenter, contentCenter, 1.5,
                    $"复选框方框与文本应在同一水平线：box={boxCenter:F2}, text={contentCenter:F2}");

                Assert.AreSame((Style)window.FindResource("AppSplitterStyle"),
                    Descendants(window).OfType<GridSplitter>().First().Style,
                    "可拖动分隔条应使用 Fluent 细线样式，而不是系统灰色粗条。");

                var menuItem = Descendants(window).OfType<MenuItem>().First();
                Assert.IsNotNull(menuItem.Template.FindName("PART_Popup", menuItem),
                    "菜单应使用统一的圆角浮层模板，而不是系统菜单。");

                var syncText = (TextBlock)window.FindName("SyncText");
                var settingsText = (TextBlock)window.FindName("SettingsText");
                var syncCenter = syncText.TranslatePoint(new Point(0, 0), window).Y + syncText.ActualHeight / 2;
                var settingsCenter = settingsText.TranslatePoint(new Point(0, 0), window).Y + settingsText.ActualHeight / 2;
                Assert.AreEqual(settingsText.FontSize, syncText.FontSize,
                    $"同步/设置字号应一致：sync={syncText.FontSize}, settings={settingsText.FontSize}");
                Assert.AreEqual(settingsCenter, syncCenter, 1.5,
                    $"同步/设置文字中心应在同一水平线：sync={syncCenter:F2}, settings={settingsCenter:F2}");

                var iconButton = Descendants(window).OfType<RepoForge.Controls.IconTextButton>().FirstOrDefault();
                Assert.IsNotNull(iconButton, "主窗口应使用公共 IconTextButton。");
                Assert.IsNotNull(iconButton!.Template.FindName("Glyph", iconButton),
                    "IconTextButton 应使用 Themes/Controls.xaml 的公共图标+文字模板。");

                window.SyncButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(window.SyncButton.ContextMenu?.IsOpen == true,
                    "同步按钮应打开 Fluent ContextMenu（Git Pull / Fetch）。");
                var syncItems = window.SyncButton.ContextMenu!.Items.OfType<MenuItem>().ToList();
                Assert.AreEqual(2, syncItems.Count);
                Assert.IsTrue(syncItems.All(i => i.Command != null && i.DataContext != null),
                    "ContextMenu 必须继承主窗口 DataContext，命令才能绑定。");
                window.SyncButton.ContextMenu!.IsOpen = false;
            }
            finally
            {
                if (window.IsLoaded) window.Close();
                try { Directory.Delete(root, recursive: true); } catch { }
            }
        });
    }
}
