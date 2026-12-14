using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using RepoForge.Controls;
using RepoForge.Views;

namespace RepoForge.Tests;

/// <summary>
/// 统一 Fluent 消息框（<see cref="AppMessageDialog"/> / <see cref="AppMessageBox"/>）回归：
/// 真实 STA 渲染窗口壳与 Token 语义色，并用公开命令验证三种按钮组合的返回值。
/// 模态 ShowDialog 会阻塞测试线程，因此数值断言走 Primary/Secondary/Cancel 命令。
/// </summary>
[TestClass]
public class FluentMessageDialogTests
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

        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(timeoutSeconds)),
            $"消息框渲染未在 {timeoutSeconds}s 内完成——疑似 UI 线程被模态窗口阻塞。");
        if (failure != null) throw new AssertFailedException(failure.Message, failure);
    }

    private static void ShowAndLayout(Window window)
    {
        window.ShowActivated = false;
        window.Show();
        window.UpdateLayout();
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

    private static T Find<T>(FrameworkElement root, string name) where T : class
    {
        var element = root.FindName(name) as T;
        Assert.IsNotNull(element, $"消息框中找不到名为 {name} 的 {typeof(T).Name}。");
        return element!;
    }

    private static void AssertSeverityUsesTokens(
        AppMessageDialog dialog, string expectedLabel, string strongKey, string softKey)
    {
        var glyph = Find<TextBlock>(dialog, "SeverityGlyph");
        var label = Find<TextBlock>(dialog, "SeverityText");
        var badge = Find<Border>(dialog, "SeverityBadge");

        Assert.AreEqual(expectedLabel, label.Text, "语义标签应随 AppMessageSeverity 变化。");
        Assert.AreEqual(((SolidColorBrush)dialog.FindResource(strongKey)).Color,
            ((SolidColorBrush)glyph.Foreground).Color,
            "语义图标应使用 Tokens 中的强调色。");
        Assert.AreEqual(((SolidColorBrush)dialog.FindResource(strongKey)).Color,
            ((SolidColorBrush)badge.BorderBrush).Color,
            "语义徽标边框应使用 Tokens 中的强调色。");
        Assert.AreEqual(((SolidColorBrush)dialog.FindResource(softKey)).Color,
            ((SolidColorBrush)badge.Background).Color,
            "语义徽标底色应使用 Tokens 中的柔和色。");
    }

    [TestMethod]
    public void OkDialog_UsesSharedFluentChromeAndInformationSemantics()
    {
        RunOnSta(() =>
        {
            var dialog = new AppMessageDialog(
                "构建已完成。", "构建结果", AppMessageSeverity.Information);
            try
            {
                ShowAndLayout(dialog);

                Assert.AreEqual("构建结果", dialog.Title);
                Assert.IsNotNull(dialog.Icon, "消息框应使用统一窗口图标（pack URI 解析成功）。");
                Assert.AreEqual(WindowStyle.None, dialog.WindowStyle, "不应使用系统标题栏。");
                Assert.IsTrue(Descendants(dialog).OfType<WindowTitleBar>().Any(),
                    "消息框应使用 AppWindowStyle 的自绘标题栏。");
                Assert.IsNotNull(WindowChrome.GetWindowChrome(dialog),
                    "消息框应保留 WindowChrome 的拖动区域。");
                Assert.AreEqual(Color.FromRgb(0xF6, 0xF7, 0xF9),
                    (dialog.Background as SolidColorBrush)?.Color,
                    "消息框背景应使用统一 Quiet Workspace 底色。");
                StringAssert.Contains(dialog.FontFamily?.Source ?? string.Empty, "Segoe UI",
                    "消息框应使用统一字体。");

                Assert.AreEqual("构建已完成。", Find<TextBlock>(dialog, "MessageText").Text);
                AssertSeverityUsesTokens(dialog, "信息", "AccentBrush", "AccentSoftBrush");

                var primary = Find<Button>(dialog, "PrimaryButton");
                Assert.AreEqual("确定", primary.Content);
                Assert.IsTrue(primary.IsDefault, "主按钮应是默认按钮（Enter 直接确认）。");
                Assert.AreSame(dialog.FindResource("PrimaryButtonStyle"), primary.Style,
                    "主按钮应使用公共 PrimaryButtonStyle。");
                Assert.AreSame(dialog.PrimaryCommand, primary.Command,
                    "按钮应通过绑定执行消息框命令（不是仅代码里可调用）。");
                Assert.AreEqual(Visibility.Collapsed, Find<Button>(dialog, "CancelButton").Visibility);
                Assert.AreEqual(Visibility.Collapsed, Find<Button>(dialog, "SecondaryButton").Visibility);
                Assert.AreEqual(AppMessageResult.None, dialog.Result, "尚未选择时结果应为 None。");
            }
            finally { dialog.Close(); }
        });
    }

    [TestMethod]
    public void OkCancelDialog_RendersCancelAction_AndReturnsCancel()
    {
        RunOnSta(() =>
        {
            var dialog = new AppMessageDialog(
                "确定继续？", "确认", AppMessageSeverity.Warning, AppMessageButtons.OkCancel);
            try
            {
                ShowAndLayout(dialog);

                var cancel = Find<Button>(dialog, "CancelButton");
                Assert.AreEqual(Visibility.Visible, cancel.Visibility, "OkCancel 应显示取消按钮。");
                Assert.AreEqual("取消", cancel.Content);
                Assert.AreSame(dialog.FindResource("SecondaryButtonStyle"), cancel.Style,
                    "取消按钮应使用公共 SecondaryButtonStyle。");
                Assert.AreSame(dialog.CancelCommand, cancel.Command, "取消按钮应绑定 CancelCommand。");
                Assert.AreEqual(Visibility.Collapsed, Find<Button>(dialog, "SecondaryButton").Visibility);
                Assert.AreEqual("确定", Find<Button>(dialog, "PrimaryButton").Content);
                AssertSeverityUsesTokens(dialog, "警告", "WarningBrush", "WarningSoftBrush");

                // 自定义文案应原样生效（调用方可把 OK/Cancel 换成更具体的动作名）。
                var customized = new AppMessageDialog(
                    "覆盖？", "覆盖文件", AppMessageSeverity.Warning, AppMessageButtons.OkCancel,
                    primaryButtonText: "覆盖", cancelButtonText: "保留");
                try
                {
                    ShowAndLayout(customized);
                    Assert.AreEqual("覆盖", Find<Button>(customized, "PrimaryButton").Content);
                    Assert.AreEqual("保留", Find<Button>(customized, "CancelButton").Content);
                }
                finally { customized.Close(); }

                dialog.CancelCommand.Execute(null);
                Assert.AreEqual(AppMessageResult.Cancel, dialog.Result, "取消命令应返回 Cancel。");
                Assert.IsFalse(dialog.IsVisible, "选择后消息框应关闭。");
            }
            finally { dialog.Close(); }
        });
    }

    [TestMethod]
    public void YesNoDialog_ReturnsPrimaryOrSecondary()
    {
        RunOnSta(() =>
        {
            var confirmed = new AppMessageDialog(
                "有任务正在运行，确定退出吗？", "退出 RepoForge",
                AppMessageSeverity.Warning, AppMessageButtons.YesNo);
            try
            {
                ShowAndLayout(confirmed);

                var primary = Find<Button>(confirmed, "PrimaryButton");
                var secondary = Find<Button>(confirmed, "SecondaryButton");
                Assert.AreEqual("是", primary.Content, "YesNo 的主按钮语义应是“是”。");
                Assert.AreEqual("否", secondary.Content, "YesNo 的次要按钮语义应是“否”。");
                Assert.AreEqual(Visibility.Visible, secondary.Visibility, "YesNo 应显示次要按钮。");
                Assert.AreSame(confirmed.SecondaryCommand, secondary.Command,
                    "次要按钮应绑定 SecondaryCommand。");
                Assert.AreEqual(Visibility.Collapsed, Find<Button>(confirmed, "CancelButton").Visibility,
                    "YesNo 不应额外显示取消按钮。");

                confirmed.PrimaryCommand.Execute(null);
                Assert.AreEqual(AppMessageResult.Primary, confirmed.Result);
            }
            finally { confirmed.Close(); }

            var rejected = new AppMessageDialog(
                "有任务正在运行，确定退出吗？", "退出 RepoForge",
                AppMessageSeverity.Warning, AppMessageButtons.YesNo);
            try
            {
                ShowAndLayout(rejected);
                rejected.SecondaryCommand.Execute(null);
                Assert.AreEqual(AppMessageResult.Secondary, rejected.Result,
                    "“否”应返回 Secondary（调用方据此取消操作）。");
            }
            finally { rejected.Close(); }
        });
    }

    [TestMethod]
    public void YesNoCancelDialog_ShowsSaveDiscardCancelSemantics()
    {
        RunOnSta(() =>
        {
            var dialog = new AppMessageDialog(
                "当前模板有未保存的改动。",
                "关闭流水线编辑器",
                AppMessageSeverity.Warning,
                AppMessageButtons.YesNoCancel,
                primaryButtonText: "保存",
                secondaryButtonText: "放弃",
                cancelButtonText: "取消");
            try
            {
                ShowAndLayout(dialog);

                Assert.AreEqual("保存", Find<Button>(dialog, "PrimaryButton").Content);
                Assert.AreEqual(Visibility.Visible, Find<Button>(dialog, "SecondaryButton").Visibility,
                    "三按钮模式应显示“放弃”。");
                Assert.AreEqual(Visibility.Visible, Find<Button>(dialog, "CancelButton").Visibility,
                    "三按钮模式应显示“取消”。");
                Assert.AreEqual("放弃", Find<Button>(dialog, "SecondaryButton").Content);

                dialog.SecondaryCommand.Execute(null);
                Assert.AreEqual(AppMessageResult.Secondary, dialog.Result,
                    "放弃应返回 Secondary，调用方关闭窗口。");
            }
            finally
            {
                if (dialog.IsLoaded) dialog.Close();
            }
        });
    }

    [TestMethod]
    public void ErrorDialog_UsesErrorTokens_AndLongStackTraceScrolls()
    {
        RunOnSta(() =>
        {
            var longMessage = string.Join(Environment.NewLine,
                Enumerable.Range(0, 80).Select(i => $"   at RepoForge.Tests.Frame{i}() in Sample.cs:line {i}"));
            var dialog = new AppMessageDialog(longMessage, "Unhandled Exception", AppMessageSeverity.Error);
            try
            {
                ShowAndLayout(dialog);

                AssertSeverityUsesTokens(dialog, "错误", "ErrorBrush", "ErrorSoftBrush");
                Assert.AreEqual(longMessage, Find<TextBlock>(dialog, "MessageText").Text,
                    "长错误信息（含堆栈）不应被截断。");

                var scroll = Find<ScrollViewer>(dialog, "MessageScroll");
                Assert.AreEqual(300d, scroll.MaxHeight, 0.5,
                    "消息区应限制最大高度，避免堆栈把窗口撑出屏幕。");
                Assert.AreEqual(ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);
                Assert.IsTrue(scroll.ExtentHeight > scroll.MaxHeight,
                    $"长消息应可滚动：extent={scroll.ExtentHeight:F1}, max={scroll.MaxHeight:F1}");
            }
            finally { dialog.Close(); }
        });
    }

    [TestMethod]
    public void ClosingWithoutChoice_ReturnsNone()
    {
        RunOnSta(() =>
        {
            var dialog = new AppMessageDialog(
                "未做选择就关闭。", "关闭", AppMessageSeverity.Information, AppMessageButtons.OkCancel);
            ShowAndLayout(dialog);

            dialog.Close();
            Assert.AreEqual(AppMessageResult.None, dialog.Result,
                "标题栏关闭没有确认任何操作，调用方应视为未确认。");
        });
    }

    [TestMethod]
    public void Facade_WithoutApplicationOrOwner_ReturnsNoneWithoutBlocking()
    {
        RunOnSta(() =>
        {
            Assert.IsNull(Application.Current,
                "测试进程不应创建 Application；这条路径用于验证 VM/无头环境的安全回退。");

            var result = AppMessageBox.Show(
                null, "无头环境下不应真的弹窗。", "测试", AppMessageSeverity.Error);

            Assert.AreEqual(AppMessageResult.None, result,
                "没有 owner / Application 时应直接返回 None（视为未确认），而不是阻塞测试线程。");
        });
    }

    [TestMethod]
    public void Facade_WithOwner_ShowsFluentDialogAndReturnsPrimary()
    {
        RunOnSta(() =>
        {
            var owner = new Window
            {
                Title = "Owner",
                Width = 200,
                Height = 120,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, _) =>
            {
                var dialog = owner.OwnedWindows.OfType<AppMessageDialog>().FirstOrDefault();
                if (dialog == null) return;
                timer.Stop();
                dialog.PrimaryCommand.Execute(null);
            };

            try
            {
                owner.Show();
                owner.UpdateLayout();
                timer.Start();

                // 真实模态路径：ShowDialog 的嵌套消息循环里由定时器点击主按钮。
                var result = AppMessageBox.Show(
                    owner, "模态对话框应能返回主操作。", "模态测试",
                    AppMessageSeverity.Information);

                Assert.AreEqual(AppMessageResult.Primary, result,
                    "AppMessageBox 应把用户选择回传给调用方。");
            }
            finally
            {
                timer.Stop();
                owner.Close();
            }
        });
    }

    [TestMethod]
    public void CallSites_UseUnifiedDialogInsteadOfNativeMessageBox()
    {
        var root = RepoRoot();
        // 注意：不能直接用 Contains("MessageBox.Show")——AppMessageBox.Show 也含该子串。
        var nativeMessageBox = new Regex(@"\bMessageBox\.Show\b");
        foreach (var relative in new[]
                 {
                     Path.Combine("RepoForge", "MainWindow.xaml.cs"),
                     Path.Combine("RepoForge", "ViewModels", "MainViewModel.cs"),
                     Path.Combine("RepoForge", "ViewModels", "ProjectManagerViewModel.cs"),
                     Path.Combine("RepoForge", "Views", "WorkspaceNameWindow.xaml.cs")
                 })
        {
            var text = File.ReadAllText(Path.Combine(root, relative));
            Assert.IsFalse(nativeMessageBox.IsMatch(text),
                $"{relative} 不应再调用系统 MessageBox.Show，应改用 AppMessageBox。");
        }

        // 启动期异常必须保留系统 MessageBox 兜底（自定义对话框/主题加载失败时仍要可见）。
        var app = File.ReadAllText(Path.Combine(root, "RepoForge", "App.xaml.cs"));
        StringAssert.Contains(app, "AppMessageBox.Show", "App.xaml.cs 应优先使用统一对话框。");
        Assert.IsTrue(nativeMessageBox.IsMatch(app), "App.xaml.cs 必须保留启动异常兜底。");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "RepoForge.slnx")))
            dir = dir.Parent;
        Assert.IsNotNull(dir, "找不到 RepoForge.slnx，无法定位仓库根目录。");
        return dir!.FullName;
    }
}
