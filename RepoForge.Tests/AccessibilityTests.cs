using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RepoForge.Models;
using RepoForge.Plugins;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;
using RepoForge.Views.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// B6 非主窗口可访问性回归：真实 STA 渲染每个窗口，扫描可视化树中
/// Button / TextBox / ComboBox / CheckBox / RadioButton 的 AutomationProperties.Name，
/// 并校验窗口级 Tab 导航模式、显式 AutomationId 唯一性与统一焦点可视样式。
/// <para>
/// 白名单（明确不在本任务范围）：自绘标题栏 <see cref="RepoForge.Controls.WindowTitleBar"/>
/// 由 Controls 层提供；Pipeline 的节点属性面板 <see cref="NodePropertiesPanel"/> 是独立子视图。
/// 这两处的交互控件由各自归属的任务补齐，本测试不对其做命名断言。
/// </para>
/// <para>
/// 测试不接触真实用户数据：所有需要落盘依赖的窗口都使用
/// <c>%TEMP%\repoforge-tests\&lt;guid&gt;</c> 独立目录。
/// </para>
/// </summary>
[TestClass]
public class AccessibilityTests
{
    private const int DefaultTimeoutSeconds = 60;

    // ── STA 执行 / 可视化树 ─────────────────────────────────────────────────

    private static void RunOnSta(Action action, int timeoutSeconds = DefaultTimeoutSeconds)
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
            $"窗口可访问性扫描未在 {timeoutSeconds}s 内完成——疑似 BAML 加载死循环或 UI 线程被阻塞。");
        if (error != null) throw new AssertFailedException(error.Message, error);
    }

    private static void ShowAndLayout(Window window)
    {
        window.ShowActivated = false;
        window.Show();
        window.UpdateLayout();
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDirectory(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 清理尽力而为：临时目录残留不应遮住测试本身的结论。 */ }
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

    private static bool HasAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent != null;
             parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is T) return true;
        }
        return false;
    }

    private static bool IsInteractive(Control control)
        => control is Button or TextBox or ComboBox or CheckBox or RadioButton;

    /// <summary>本任务范围外的复合控件：标题栏（Controls 层）与节点属性面板（独立子视图）。</summary>
    private static bool IsOutOfScope(Control control)
        => HasAncestor<RepoForge.Controls.WindowTitleBar>(control)
           || HasAncestor<NodePropertiesPanel>(control);

    private static List<Control> InteractiveControls(Window window)
        => Descendants(window)
            .OfType<Control>()
            .Where(IsInteractive)
            .Where(control => !IsOutOfScope(control))
            .ToList();

    private static string Describe(Control control)
    {
        var text = control switch
        {
            Button button => button.Content?.ToString(),
            TextBox textBox => textBox.Text,
            ComboBox comboBox => comboBox.SelectedItem?.ToString(),
            CheckBox checkBox => checkBox.Content?.ToString(),
            RadioButton radio => radio.Content?.ToString(),
            _ => null
        };
        if (text is { Length: > 24 }) text = text[..24] + "…";
        return $"{control.GetType().Name}(x:Name='{control.Name}', text='{text}', " +
               $"AutomationId='{AutomationProperties.GetAutomationId(control)}')";
    }

    private static void AssertHasAccessibleName(Window window, string expectedName)
    {
        Assert.IsTrue(InteractiveControls(window)
                .Any(control => AutomationProperties.GetName(control) == expectedName),
            $"{window.GetType().Name} 中找不到可访问名称为「{expectedName}」的交互控件——" +
            "控件可能没有被真实实例化，或命名被意外删除。");
    }

    /// <summary>
    /// 窗口级可访问性契约：显式 Cycle 的 Tab 导航；每个真实实例化的交互控件都有
    /// 非空 AutomationProperties.Name、统一 FocusVisualStyle 且仍可被 Tab 聚焦；
    /// 显式 AutomationId 在窗口内唯一。
    /// </summary>
    private static void AssertWindowAccessibility(
        Window window, string label, bool requireInteractiveControls = true)
    {
        Assert.AreEqual(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(window),
            $"{label}: 窗口必须显式设置 KeyboardNavigation.TabNavigation=\"Cycle\"，" +
            "让键盘焦点在窗口内循环而不是在缺失 Tab 顺序时落到不可见区域。");

        var controls = InteractiveControls(window);
        if (requireInteractiveControls)
        {
            Assert.IsTrue(controls.Count > 0,
                $"{label}: 未扫描到任何交互控件——窗口可能没有渲染，或测试扫描逻辑失效。");

            var visibleControls = controls.Where(control => control.IsVisible).ToList();
            Assert.IsTrue(visibleControls.Count > 0, $"{label}: 未扫描到任何可见交互控件。");
            Assert.IsTrue(visibleControls.Any(control => control.IsTabStop),
                $"{label}: 可见控件里没有任何 Tab 停靠点，键盘用户无法到达内容。");
        }

        foreach (var control in controls)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)),
                $"{label}: {Describe(control)} 缺少 AutomationProperties.Name——" +
                "屏幕阅读器只能读到一个没有语义的控件。");

            Assert.IsNotNull(control.FocusVisualStyle,
                $"{label}: {Describe(control)} 未应用统一 FocusVisualStyle——键盘焦点不可见。");

            if (control.IsVisible)
            {
                Assert.IsTrue(control.IsTabStop,
                    $"{label}: 可见控件 {Describe(control)} 不是 Tab 停靠点（IsTabStop=false）。");
            }
        }

        var duplicateIds = controls
            .Select(control => (Id: AutomationProperties.GetAutomationId(control), Control: control))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Id))
            .GroupBy(entry => entry.Id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key} → {string.Join(", ", group.Select(entry => Describe(entry.Control)))}")
            .ToList();

        Assert.AreEqual(0, duplicateIds.Count,
            $"{label}: 显式 AutomationId 必须唯一（避免测试/自动化脚本命中错误控件）：" +
            string.Join("; ", duplicateIds));
    }

    private static T Find<T>(FrameworkElement root, string name) where T : class
    {
        var element = root.FindName(name) as T;
        Assert.IsNotNull(element, $"找不到名为 {name} 的 {typeof(T).Name}。");
        return element!;
    }

    // ── 用例 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 简单模态对话框（关于 / 工作区命名 / 操作确认 / 发布确认 / 消息框）：
    /// 每个窗口都应满足命名 + 焦点 + Tab 契约。
    /// </summary>
    [TestMethod]
    public void SimpleDialogs_HaveNamedInteractiveControlsAndFocusVisuals()
    {
        RunOnSta(() =>
        {
            var about = new AboutWindow([]);
            try
            {
                ShowAndLayout(about);
                AssertWindowAccessibility(about, "AboutWindow");
            }
            finally { about.Close(); }

            var workspace = new WorkspaceNameWindow("工作区名称", "Default");
            try
            {
                ShowAndLayout(workspace);
                AssertWindowAccessibility(workspace, "WorkspaceNameWindow");
                AssertHasAccessibleName(workspace, "工作区名称");
                AssertHasAccessibleName(workspace, "确定工作区名称");
            }
            finally { workspace.Close(); }

            var confirm = new OperationConfirmWindow(new OperationConfirmArgs(
                "确认构建", "以下工程将被构建。", "工程", "动作",
                [new OperationConfirmRow("Demo", "构建")]));
            try
            {
                ShowAndLayout(confirm);
                AssertWindowAccessibility(confirm, "OperationConfirmWindow");
                AssertHasAccessibleName(confirm, "确认操作");
                AssertHasAccessibleName(confirm, "取消操作");
            }
            finally { confirm.Close(); }

            var apply = new ApplyConfirmWindow(
                [new RepoApplyRow("Demo", "v1.0.0")], ["tag", "push"]);
            try
            {
                ShowAndLayout(apply);
                AssertWindowAccessibility(apply, "ApplyConfirmWindow");
                AssertHasAccessibleName(apply, "应用发布");
                AssertHasAccessibleName(apply, "取消发布");
            }
            finally { apply.Close(); }

            var dialog = new AppMessageDialog(
                "构建已完成。", "构建结果", AppMessageSeverity.Information,
                AppMessageButtons.YesNoCancel, "保存", "放弃", "取消");
            try
            {
                ShowAndLayout(dialog);
                AssertWindowAccessibility(dialog, "AppMessageDialog");
            }
            finally { dialog.Close(); }
        });
    }

    /// <summary>AppMessageDialog 打开后逻辑焦点应落在主操作按钮上（Enter 直接确认）。</summary>
    [TestMethod]
    public void AppMessageDialog_OpensWithFocusOnPrimaryAction()
    {
        RunOnSta(() =>
        {
            var dialog = new AppMessageDialog(
                "确定删除这条记录？", "确认删除",
                AppMessageSeverity.Warning, AppMessageButtons.OkCancel);
            try
            {
                ShowAndLayout(dialog);

                var primary = Find<Button>(dialog, "PrimaryButton");
                Assert.IsTrue(primary.IsDefault, "主按钮应是默认按钮（Enter 直接确认）。");
                Assert.IsTrue(primary.IsTabStop, "主按钮应可被 Tab 聚焦。");

                var focused = FocusManager.GetFocusedElement(dialog);
                Assert.IsInstanceOfType(focused, typeof(Control),
                    "对话框打开后应把逻辑焦点交给窗口内的可交互区域。");
                Assert.AreSame(primary, focused,
                    "对话框打开后逻辑焦点应在主操作按钮上；否则键盘用户先要盲找确认按钮。");

                Assert.AreEqual(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(dialog),
                    "消息框窗口应使用 Cycle Tab 导航模式。");
            }
            finally { dialog.Close(); }
        });
    }

    /// <summary>
    /// 动态文案按钮（确定/是/保存/覆盖…）必须保留固定的语义名称，
    /// 否则同一按钮在不同调用点获得不同可访问名称，自动化测试与使用者的肌肉记忆都会失效。
    /// </summary>
    [TestMethod]
    public void AppMessageDialog_DynamicCaptions_KeepStableSemanticNames()
    {
        RunOnSta(() =>
        {
            var dialog = new AppMessageDialog(
                "当前模板有未保存的改动。", "关闭流水线编辑器",
                AppMessageSeverity.Warning, AppMessageButtons.YesNoCancel,
                primaryButtonText: "保存",
                secondaryButtonText: "放弃",
                cancelButtonText: "取消");
            try
            {
                ShowAndLayout(dialog);

                var primary = Find<Button>(dialog, "PrimaryButton");
                var secondary = Find<Button>(dialog, "SecondaryButton");
                var cancel = Find<Button>(dialog, "CancelButton");

                Assert.AreEqual("保存", primary.Content, "按钮可见文案由调用点决定。");
                Assert.AreEqual("确认", AutomationProperties.GetName(primary),
                    "主操作按钮应使用固定语义名，而不是跟随调用点文案漂移。");
                Assert.AreEqual("次要操作", AutomationProperties.GetName(secondary));
                Assert.AreEqual("取消", AutomationProperties.GetName(cancel));

                Assert.AreEqual("MessageDialogPrimaryButton", AutomationProperties.GetAutomationId(primary));
                Assert.AreEqual("MessageDialogSecondaryButton", AutomationProperties.GetAutomationId(secondary));
                Assert.AreEqual("MessageDialogCancelButton", AutomationProperties.GetAutomationId(cancel));
            }
            finally { dialog.Close(); }
        });
    }

    /// <summary>运行历史工具栏：搜索框 / 状态筛选 / 清空 / 导出 都需可被辅助技术定位。</summary>
    [TestMethod]
    public void RunHistoryWindow_ToolbarControls_AreNamed()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var window = new RunHistoryWindow(
                    new RunHistoryService(Path.Combine(dir, "run-history.json")));
                try
                {
                    ShowAndLayout(window);
                    AssertWindowAccessibility(window, "RunHistoryWindow");

                    foreach (var expected in new[]
                             {
                                 "搜索运行历史", "运行状态筛选", "清空运行历史", "导出运行历史"
                             })
                        AssertHasAccessibleName(window, expected);
                }
                finally { window.Close(); }
            });
        }
        finally { TryDeleteDirectory(dir); }
    }

    /// <summary>
    /// 工程管理：4 个 Tab 的真实内容都要扫描。TabControl 只实例化当前 Tab，
    /// 因此逐个选中后再断言，确保依赖 / 脚本 / 版本页的控件也被覆盖。
    /// </summary>
    [TestMethod]
    public void ProjectManagerWindow_EveryTab_HasNamedInteractiveControls()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var demoFile = Path.Combine(dir, "Demo.sln");
                File.WriteAllText(demoFile, string.Empty);
                var otherFile = Path.Combine(dir, "Other.csproj");
                File.WriteAllText(otherFile, string.Empty);
                var seedScript = Path.Combine(dir, "seed.ps1");
                File.WriteAllText(seedScript, "Write-Host 'seed'");

                var demo = new ProjectItem { Name = "Demo", FilePath = demoFile };
                demo.DependencyNames.Add("Other");
                demo.Scripts.Add(new ScriptEntry
                {
                    Name = "Seed",
                    ScriptPath = seedScript,
                    Arguments = new Dictionary<string, string>
                    {
                        ["Debug|Any CPU"] = string.Empty,
                        ["Release|Any CPU"] = string.Empty
                    }
                });

                var vm = new ProjectManagerViewModel(
                    [demo, new ProjectItem { Name = "Other", FilePath = otherFile }]);
                var window = new ProjectManagerWindow { DataContext = vm };
                try
                {
                    ShowAndLayout(window);

                    var tabControl = Descendants(window).OfType<TabControl>().Single();
                    Assert.AreEqual(4, tabControl.Items.Count,
                        "工程管理应有 常规 / 依赖 / 脚本 / 版本 四个 Tab。");

                    for (var index = 0; index < tabControl.Items.Count; index++)
                    {
                        tabControl.SelectedIndex = index;
                        window.UpdateLayout();
                        AssertWindowAccessibility(window, $"ProjectManagerWindow[tab {index}]");
                    }

                    // 逐页确认控件真的被实例化（否则扫描通过可能只是「什么都没扫到」）。
                    AssertHasAccessibleName(window, "版本模板内容");
                    tabControl.SelectedIndex = 0;
                    window.UpdateLayout();
                    AssertHasAccessibleName(window, "构建配置");
                    tabControl.SelectedIndex = 1;
                    window.UpdateLayout();
                    AssertHasAccessibleName(window, "添加依赖");
                    tabControl.SelectedIndex = 2;
                    window.UpdateLayout();
                    AssertHasAccessibleName(window, "脚本名称");
                    AssertHasAccessibleName(window, "构建后自动运行脚本");
                }
                finally { window.Close(); }
            });
        }
        finally { TryDeleteDirectory(dir); }
    }

    /// <summary>工程详情：三个输出页的「清空」按钮文案相同，必须用不同的可访问名称区分。</summary>
    [TestMethod]
    public void ProjectDetailWindow_EveryTab_HasNamedInteractiveControls()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var project = new ProjectItem
                {
                    Name = "DemoDetail",
                    FilePath = Path.Combine(dir, "DemoDetail.csproj")
                };
                project.BuildOutputLines.Add(new OutputLine("Build started.", OutputLineType.Heading));

                var window = new ProjectDetailWindow
                {
                    DataContext = new ProjectDetailViewModel(project)
                };
                try
                {
                    ShowAndLayout(window);

                    var tabControl = Descendants(window).OfType<TabControl>().Single();
                    var seenNames = new HashSet<string>(StringComparer.Ordinal);
                    for (var index = 0; index < tabControl.Items.Count; index++)
                    {
                        tabControl.SelectedIndex = index;
                        window.UpdateLayout();
                        // 依赖页只有只读文本/列表，没有交互控件，允许为空。
                        AssertWindowAccessibility(
                            window, $"ProjectDetailWindow[tab {index}]",
                            requireInteractiveControls: false);
                        foreach (var control in InteractiveControls(window))
                            seenNames.Add(AutomationProperties.GetName(control));
                    }

                    foreach (var expected in new[]
                             {
                                 "清空构建输出", "清空脚本输出", "清空 Git 输出"
                             })
                        Assert.IsTrue(seenNames.Contains(expected),
                            $"工程详情缺少「{expected}」的可访问名称；三个「清空」按钮不能同名。");
                }
                finally { window.Close(); }
            });
        }
        finally { TryDeleteDirectory(dir); }
    }

    /// <summary>流水线编辑器工具栏：自定义 IconTextButton 也是 Button，必须有可访问名称。</summary>
    [TestMethod]
    public void PipelineWindow_ChromeControls_AreNamed()
    {
        RunOnSta(() =>
        {
            var window = new PipelineWindow(null, new PluginLoader());
            try
            {
                ShowAndLayout(window);
                AssertWindowAccessibility(window, "PipelineWindow");

                foreach (var expected in new[]
                         {
                             "运行流水线", "仅运行所选节点", "停止流水线", "保存流水线模板",
                             "载入流水线模板", "执行模式", "失败后继续", "清空日志"
                         })
                    AssertHasAccessibleName(window, expected);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// 发布向导：三个步骤都各有一个文案为「取消」的按钮，
    /// 必须用固定且互不冲突的语义名（取消发布 / 取消运行 / 取消推送）区分。
    /// </summary>
    [TestMethod]
    public void ReleaseWizardWindow_AllStepActions_AreDistinctlyNamed()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var template = Path.Combine(dir, "version.h");
                File.WriteAllText(template, "inline QString version() { return \"1.0.0\"; }");
                var info = new RepoVersionInfo
                {
                    RepoRoot = dir,
                    IsGitRepo = true,
                    TemplatePath = template,
                    VersionFilePath = template,
                    Major = 1,
                    Minor = 0,
                    Patch = 0
                };

                var vm = new ReleaseWizardViewModel(
                    [info], new ReleaseOptions(true, true, true, true), new FakeGit());
                var window = new ReleaseWizardWindow(vm);
                try
                {
                    ShowAndLayout(window);
                    AssertWindowAccessibility(window, "ReleaseWizardWindow");

                    var names = InteractiveControls(window)
                        .Select(AutomationProperties.GetName)
                        .ToHashSet(StringComparer.Ordinal);

                    foreach (var expected in new[]
                             {
                                 "取消发布", "开始发布", "取消运行", "取消推送", "跳过推送",
                                 "确认并推送", "关闭发布向导", "同意推送到远端"
                             })
                        Assert.IsTrue(names.Contains(expected),
                            $"发布向导缺少「{expected}」的可访问名称。");

                    // 同一窗口内两个文案为「取消」的按钮不能共用同一个可访问名称。
                    var cancelNames = InteractiveControls(window)
                        .OfType<Button>()
                        .Where(button => button.Content?.ToString() == "取消")
                        .Select(AutomationProperties.GetName)
                        .ToList();
                    Assert.AreEqual(2, cancelNames.Count, "发布向导应有 2 个文案为「取消」的按钮（预览步与推送步）。");
                    Assert.AreEqual(2, cancelNames.Distinct(StringComparer.Ordinal).Count(),
                        "两个「取消」按钮必须使用互不相同的固定语义名（取消发布 / 取消推送）。");
                }
                finally { window.Close(); }
            });
        }
        finally { TryDeleteDirectory(dir); }
    }

    /// <summary>
    /// 统一焦点可视样式：定义在 Themes/Controls.xaml，模板只引用 Tokens 的颜色，
    /// 保证浅色/深色主题切换时焦点仍然高对比可见。
    /// </summary>
    [TestMethod]
    public void SharedFocusVisualStyle_UsesThemeTokens()
    {
        RunOnSta(() =>
        {
            var about = new AboutWindow([]);
            try
            {
                var style = about.FindResource("AppFocusVisualStyle") as Style;
                Assert.IsNotNull(style,
                    "Themes/Controls.xaml 应提供统一的 AppFocusVisualStyle（窗口内的焦点可视都引用它）。");

                var setter = style!.Setters.OfType<Setter>()
                    .SingleOrDefault(candidate => ReferenceEquals(candidate.Property, Control.TemplateProperty));
                Assert.IsNotNull(setter, "焦点可视样式必须通过 Control.Template 绘制（否则不会出现焦点框）。");

                var template = setter!.Value as ControlTemplate;
                Assert.IsNotNull(template, "焦点可视样式的 Template 必须是 ControlTemplate。");

                var border = template!.LoadContent() as Border;
                Assert.IsNotNull(border, "焦点可视模板应绘制一个焦点边框。");

                var accent = (SolidColorBrush)about.FindResource("AccentBrush");
                Assert.AreEqual(accent.Color, ((SolidColorBrush)border!.BorderBrush).Color,
                    "焦点边框颜色必须来自 Tokens 的 AccentBrush，而不是硬编码颜色。");
                Assert.AreEqual(new Thickness(2), border.BorderThickness,
                    "焦点边框应足够粗（2px）以便在浅色/深色背景上都清晰可见。");
            }
            finally { about.Close(); }
        });
    }

    private sealed class FakeGit : IGitService
    {
        public Task<GitCommitResult> CommitAsync(string repoRoot, string filePath, string message,
            Action<string> onOutput, CancellationToken cancellationToken = default, int timeoutSeconds = 300)
            => Task.FromResult(GitCommitResult.Committed);

        public Task<bool> CreateTagAsync(string repoRoot, string tagName, string? message,
            Action<string> onOutput, CancellationToken cancellationToken = default, int timeoutSeconds = 300)
            => Task.FromResult(true);

        public Task<bool> PushCommitsAsync(string repoRoot, Action<string> onOutput,
            CancellationToken cancellationToken = default, int timeoutSeconds = 300)
            => Task.FromResult(true);

        public Task<bool> PushTagAsync(string repoRoot, string? tagName, Action<string> onOutput,
            CancellationToken cancellationToken = default, int timeoutSeconds = 300)
            => Task.FromResult(true);
    }
}
