using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RepoForge.Controls;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;

namespace RepoForge.Tests;

/// <summary>
/// B6b 主窗口与剩余控件可访问性回归：真实 STA 渲染 MainWindow（含全部底部页签、
/// 工程明细行、内联 Inspector 与设置抽屉），扫描可视化树中
/// Button / TextBox / ComboBox / CheckBox / RadioButton 的语义名称、
/// 窗口级 Tab 循环模式、显式 AutomationId 唯一性与真实键盘焦点落点。
///
/// <para>
/// 白名单（明确不在本任务范围）：
/// <list type="bullet">
/// <item>自绘标题栏 <see cref="WindowTitleBar"/> 的 最小化/最大化/关闭 按钮由 Controls 层维护，
/// B6 已明确排除，本测试同样不重复断言；</item>
/// <item>列表/树/页签容器自身（ListView/TreeView/TabControl）不在五类交互控件扫描范围内，
/// 它们的项模板控件仍会被扫描并在下方断言。</item>
/// </list>
/// 隐藏但真实存在的控件不做白名单放行：Collapsed 的搜索工具条、工程明细行、
/// 版本页底部操作区同样必须有可访问名称，避免「看不见就等于没做」。
/// </para>
///
/// <para>测试只使用 <c>%TEMP%\repoforge-tests\&lt;guid&gt;</c> 独立目录，不接触真实用户数据。</para>
/// </summary>
[TestClass]
public class MainWindowAccessibilityTests
{
    private const int DefaultTimeoutSeconds = 60;

    // ── STA / 窗口夹具 ──────────────────────────────────────────────────────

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
            $"主窗口可访问性测试未在 {timeoutSeconds}s 内完成——疑似 BAML 加载死循环或 UI 线程被阻塞。");
        if (error != null) throw new AssertFailedException(error.Message, error);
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
            try { Directory.Delete(dir, recursive: true); }
            catch { /* 清理尽力而为：临时目录残留不应遮住测试结论。 */ }
        }
    }

    /// <summary>
    /// 构造一个带 2 个工程、1 条构建后脚本、依赖关系与真实窗口的主窗口夹具。
    /// 关闭前复位运行状态，确保关窗不会弹「任务运行中」确认框。
    /// </summary>
    private static void WithMainWindow(Action<MainWindow, MainViewModel> action, bool activate = false)
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        MainWindow? window = null;
        MainViewModel? vm = null;
        try
        {
            var repository = Path.Combine(root, "DemoRepo");
            Directory.CreateDirectory(repository);
            var demoPath = Path.Combine(repository, "Demo.csproj");
            var corePath = Path.Combine(repository, "Core.csproj");
            var scriptPath = Path.Combine(repository, "after-build.ps1");
            File.WriteAllText(demoPath, string.Empty);
            File.WriteAllText(corePath, string.Empty);
            File.WriteAllText(scriptPath, "Write-Host 'ok'");

            vm = new MainViewModel(new WorkspaceService(root, legacy));
            var demo = new ProjectItem { Name = "Demo", FilePath = demoPath };
            demo.DependencyNames.Add("Core");
            demo.Scripts.Add(new ScriptEntry
            {
                Name = "AfterBuild",
                ScriptPath = scriptPath,
                RunAfterBuild = true
            });
            var core = new ProjectItem { Name = "Core", FilePath = corePath };
            vm.Projects.Add(demo);
            vm.Projects.Add(core);
            vm.SelectedProject = demo;

            window = new MainWindow(vm) { ShowActivated = activate };
            window.Show();
            if (activate)
            {
                // 真实键盘焦点（Keyboard.FocusedElement）只在激活窗口内成立；
                // 未激活时 Keyboard.Focus 只改逻辑焦点。
                window.Activate();
                PumpUntil(() => window.IsActive, timeoutMilliseconds: 3000);
            }
            window.UpdateLayout();

            // 展开明细行与底部面板，让隐藏在折叠状态里的控件也真实实例化。
            vm.ExpandProjectDetails = true;
            vm.IsBottomPanelExpanded = true;
            window.UpdateLayout();

            action(window, vm);
        }
        finally
        {
            if (vm != null)
            {
                vm.IsBuilding = false;
                vm.IsGitRunning = false;
            }
            if (window?.IsLoaded == true) window.Close();
            else vm?.Dispose();
            Cleanup(root, legacy);
        }
    }

    // ── 可视化树 / 扫描 ─────────────────────────────────────────────────────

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

    /// <summary>本任务范围外的共享标题栏（Controls 层，B6 已单独约定）。</summary>
    private static bool IsOutOfScope(Control control) => HasAncestor<WindowTitleBar>(control);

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

    private static bool IsDescendantOf(DependencyObject ancestor, DependencyObject element)
    {
        for (var current = element; current != null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private static T? FindByAutomationId<T>(Window window, string automationId)
        where T : DependencyObject
        => Descendants(window)
            .OfType<T>()
            .FirstOrDefault(element =>
                AutomationProperties.GetAutomationId(element) == automationId);

    private static T Find<T>(FrameworkElement root, string name) where T : class
    {
        var element = root.FindName(name) as T;
        Assert.IsNotNull(element, $"找不到名为 {name} 的 {typeof(T).Name}。");
        return element!;
    }

    /// <summary>
    /// 主窗口可访问性契约：每个真实实例化的交互控件都有非空中文语义名；
    /// 可见控件仍是 Tab 停靠点；显式 AutomationId 在窗口内唯一。
    /// </summary>
    private static void AssertInteractiveControlsNamed(Window window, string label)
    {
        var controls = InteractiveControls(window);
        Assert.IsTrue(controls.Count > 0,
            $"{label}: 未扫描到任何交互控件——窗口可能没有渲染，或测试扫描逻辑失效。");

        var visibleControls = controls.Where(control => control.IsVisible).ToList();
        Assert.IsTrue(visibleControls.Count > 0, $"{label}: 未扫描到任何可见交互控件。");

        foreach (var control in controls)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)),
                $"{label}: {Describe(control)} 缺少 AutomationProperties.Name——" +
                "屏幕阅读器只能读到一个没有语义的控件。");
        }

        foreach (var control in visibleControls)
        {
            Assert.IsTrue(control.IsTabStop,
                $"{label}: 可见控件 {Describe(control)} 不是 Tab 停靠点（IsTabStop=false）。");
        }

        var duplicateIds = controls
            .Select(control => (Id: AutomationProperties.GetAutomationId(control), Control: control))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Id))
            .GroupBy(entry => entry.Id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key} → {string.Join(", ", group.Select(entry => Describe(entry.Control)))}")
            .ToList();

        Assert.AreEqual(0, duplicateIds.Count,
            $"{label}: 显式 AutomationId 必须唯一（模板内重复控件不要写死 Id）：" +
            string.Join("; ", duplicateIds));
    }

    /// <summary>
    /// 工具栏开关（设置抽屉 / 明细 / 详情 / 底部日志）也属于交互控件。
    /// ComboBox 模板内部的 ToggleButton 由 ComboBox 自身语义承载，不重复断言。
    /// </summary>
    private static void AssertToggleButtonsNamed(Window window, string label)
    {
        var toggles = Descendants(window)
            .OfType<ToggleButton>()
            .Where(toggle => !HasAncestor<ComboBox>(toggle))
            .ToList();
        Assert.IsTrue(toggles.Count >= 3,
            $"{label}: 应扫描到至少 3 个工具栏/页签开关（设置抽屉、明细、详情、底部日志）。");
        foreach (var toggle in toggles)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(AutomationProperties.GetName(toggle)),
                $"{label}: 开关按钮(x:Name='{toggle.Name}') 缺少 AutomationProperties.Name。");
        }
    }

    /// <summary>装饰性文本/图标不得成为键盘焦点，避免打断 Tab 顺序。</summary>
    private static void AssertDecorativeElementsNotFocusable(Window window)
    {
        var focusableDecorations = Descendants(window)
            .OfType<FrameworkElement>()
            .Where(element => element is TextBlock or Image or System.Windows.Shapes.Shape or Viewbox)
            .Where(element => element.Focusable)
            .Select(element => $"{element.GetType().Name}(x:Name='{element.Name}')")
            .ToList();

        Assert.AreEqual(0, focusableDecorations.Count,
            "TextBlock / Image / Path 等装饰元素不应可聚焦（会打断 Tab 顺序）：" +
            string.Join(", ", focusableDecorations));
    }

    private static void PumpDispatcher()
        => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static void PumpUntil(Func<bool> predicate, int timeoutMilliseconds)
    {
        var timer = Stopwatch.StartNew();
        while (!predicate() && timer.ElapsedMilliseconds < timeoutMilliseconds)
        {
            PumpDispatcher();
            Thread.Sleep(10);
        }
    }

    // ── 用例 ────────────────────────────────────────────────────────────────

    /// <summary>窗口根与右侧 Inspector 都必须显式使用 Cycle，键盘焦点不会逃出当前面板。</summary>
    [TestMethod]
    public void MainWindow_RootAndInspector_UseCycleTabNavigation()
    {
        RunOnSta(() => WithMainWindow((window, vm) =>
        {
            Assert.AreEqual(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(window),
                "MainWindow 根必须显式设置 KeyboardNavigation.TabNavigation=\"Cycle\"。");

            var inspector = Descendants(window).OfType<ProjectInspectorEditorView>().Single();
            Assert.AreEqual(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(inspector),
                "右侧 Inspector 是独立焦点范围，也应显式 Cycle Tab 导航。");

            vm.IsProjectInspectorOpen = true;
            window.UpdateLayout();
            Assert.IsTrue(inspector.IsVisible, "打开详情后 Inspector 应显示。");
            Assert.AreEqual(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(inspector));
        }));
    }

    /// <summary>
    /// 四个底部页签逐页真实渲染，扫描全部五类交互控件：名称非空、AutomationId 唯一、
    /// 可见控件可 Tab 聚焦，并抽查关键工具栏/页签控件确实被实例化。
    /// </summary>
    [TestMethod]
    public void MainWindow_EveryTab_InteractiveControls_AreNamedAndTabReachable()
    {
        RunOnSta(() => WithMainWindow((window, vm) =>
        {
            var previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                var tabs = window.MainTabControl;
                Assert.AreEqual(4, tabs.Items.Count, "主窗口应有 问题 / 汇总 / 构建输出 / 发布版本 四个底部页签。");

                var seenNames = new HashSet<string>(StringComparer.Ordinal);
                for (var index = 0; index < tabs.Items.Count; index++)
                {
                    tabs.SelectedIndex = index;
                    window.UpdateLayout();
                    if (index == 3) PumpUntil(() => vm.HasVersionVM, timeoutMilliseconds: 5000);
                    AssertInteractiveControlsNamed(window, $"MainWindow[tab {index}]");
                    AssertToggleButtonsNamed(window, $"MainWindow[tab {index}]");
                    foreach (var control in InteractiveControls(window))
                        seenNames.Add(AutomationProperties.GetName(control));
                }

                // 抽查：这些控件跨页签存在，漏命名说明扫描通过可能只是「什么都没扫到」。
                foreach (var expected in new[]
                         {
                             "工作区选择", "运行所选工程",
                             "搜索工程", "清除工程筛选", "打开工程详情",
                             "主题模式", "运行前确认", "运行完成后系统通知",
                             "搜索输出", "清空问题列表", "保存版本文件",
                             "打开发布向导", "直接应用发布操作", "取消发布操作"
                         })
                    Assert.IsTrue(seenNames.Contains(expected),
                        $"主窗口缺少「{expected}」的可访问名称——控件可能没有被真实实例化，或被漏命名。");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        }));
    }

    /// <summary>主题下拉与「命令面板 / 快捷键帮助」菜单项必须有稳定的语义名称与 Id。</summary>
    [TestMethod]
    public void MainWindow_ThemeAndPaletteMenuItems_AreNamed()
    {
        RunOnSta(() => WithMainWindow((window, vm) =>
        {
            var theme = FindByAutomationId<ComboBox>(window, "MainThemeComboBox");
            Assert.IsNotNull(theme, "设置抽屉里应有主题下拉（AutomationId=MainThemeComboBox）。");
            Assert.AreEqual("主题模式", AutomationProperties.GetName(theme),
                "主题下拉需要独立的语义名称，而不是仅靠旁边的「主题」TextBlock。");
            Assert.AreEqual(3, theme!.Items.Count,
                "主题下拉应提供 浅色 / 深色 / 高对比度 三个选项。");

            var paletteItem = Find<MenuItem>(window, "CommandPaletteMenuItem");
            Assert.AreEqual("打开命令面板", AutomationProperties.GetName(paletteItem));
            Assert.AreEqual("MainOpenCommandPaletteMenuItem",
                AutomationProperties.GetAutomationId(paletteItem));

            var helpItem = Find<MenuItem>(window, "ShortcutHelpMenuItem");
            Assert.AreEqual("打开快捷键帮助", AutomationProperties.GetName(helpItem));
            Assert.AreEqual("MainOpenShortcutHelpMenuItem",
                AutomationProperties.GetAutomationId(helpItem));

            // 菜单子项在弹出前不会进入可视化树，但 Items 里已有真实 MenuItem 对象：
            // 逐项断言，避免菜单打开后出现「只有图标没有名字」的条目。
            var more = FindByAutomationId<MenuItem>(window, "MainMoreMenu");
            Assert.IsNotNull(more, "工具栏「更多」菜单应带 AutomationId=MainMoreMenu。");
            var moreItems = more!.Items.OfType<MenuItem>().ToList();
            Assert.IsTrue(moreItems.Count >= 8, "「更多」菜单应包含工程/流水线/历史/命令面板等条目。");
            foreach (var item in moreItems)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(AutomationProperties.GetName(item)),
                    $"菜单项「{item.Header}」缺少 AutomationProperties.Name。");
            }
        }));
    }

    /// <summary>
    /// Inspector 打开后真实键盘焦点（Keyboard.FocusedElement）进入编辑面板；
    /// 关闭后回到工程列表。窗口真实 Show/激活，焦点由 Dispatcher 的 Render 回调设置，
    /// 因此断言前必须泵 Dispatcher，确保不是同步调用里抢焦点。
    /// </summary>
    [TestMethod]
    public void MainWindow_InspectorOpening_MovesKeyboardFocusIntoPanel_AndClosingRestoresProjectList()
    {
        RunOnSta(() => WithMainWindow((window, vm) =>
        {
            Assert.IsTrue(window.IsActive,
                "真实键盘焦点测试要求窗口处于激活状态；否则 Keyboard.FocusedElement 只反映逻辑焦点。");

            // 基线：键盘焦点确实在工程列表。
            Keyboard.Focus(window.ProjectListView);
            PumpUntil(() => ReferenceEquals(Keyboard.FocusedElement, window.ProjectListView),
                timeoutMilliseconds: 2000);
            Assert.AreSame(window.ProjectListView, Keyboard.FocusedElement,
                "测试基线：键盘焦点应在工程列表。");

            var inspector = Descendants(window).OfType<ProjectInspectorEditorView>().Single();

            vm.IsProjectInspectorOpen = true;
            PumpDispatcher();
            window.UpdateLayout();
            PumpUntil(() => Keyboard.FocusedElement is DependencyObject current
                            && IsDescendantOf(inspector, current),
                timeoutMilliseconds: 2000);

            Assert.IsTrue(inspector.IsVisible, "打开详情后 Inspector 应显示。");
            var focusedElement = Keyboard.FocusedElement;
            Assert.IsNotNull(focusedElement, "Inspector 打开后真实键盘焦点不应为空。");
            Assert.IsInstanceOfType(focusedElement, typeof(DependencyObject));
            Assert.IsTrue(IsDescendantOf(inspector, (DependencyObject)focusedElement),
                $"打开 Inspector 后真实键盘焦点必须进入编辑器内部，实际落在 {focusedElement.GetType().Name}。");

            var focusedControl = focusedElement as Control;
            Assert.IsNotNull(focusedControl, "编辑器内应把键盘焦点交给可交互控件。");
            Assert.IsTrue(focusedControl!.IsTabStop,
                $"获得键盘焦点的控件必须可 Tab 聚焦（IsTabStop={focusedControl.IsTabStop}）。");
            Assert.IsTrue(focusedControl.IsVisible, "获得键盘焦点的控件必须可见。");

            // 通过「关闭工程详情」命令（X 按钮/详情开关同一路径）关闭。
            vm.CloseProjectInspectorCommand.Execute(null);
            PumpDispatcher();
            window.UpdateLayout();
            PumpUntil(() => ReferenceEquals(Keyboard.FocusedElement, window.ProjectListView),
                timeoutMilliseconds: 2000);

            Assert.IsFalse(inspector.IsVisible, "关闭后 Inspector 应收起。");
            Assert.AreSame(window.ProjectListView, Keyboard.FocusedElement,
                "关闭 Inspector 后真实键盘焦点应回到工程列表（Keyboard.FocusedElement），" +
                "而不是停留在已折叠的面板里。");

            // 再走一次 Toggle 路径，确认不是一次性行为。
            vm.IsProjectInspectorOpen = true;
            PumpDispatcher();
            window.UpdateLayout();
            PumpUntil(() => Keyboard.FocusedElement is DependencyObject reopened
                            && IsDescendantOf(inspector, reopened),
                timeoutMilliseconds: 2000);
            Assert.IsTrue(inspector.IsVisible);
            Assert.IsTrue(Keyboard.FocusedElement is DependencyObject focusElement &&
                          IsDescendantOf(inspector, focusElement),
                "再次打开 Inspector 后真实键盘焦点仍应进入编辑器内部。");

            vm.IsProjectInspectorOpen = false;
            PumpDispatcher();
            window.UpdateLayout();
            PumpUntil(() => ReferenceEquals(Keyboard.FocusedElement, window.ProjectListView),
                timeoutMilliseconds: 2000);
            Assert.IsFalse(inspector.IsVisible);
            Assert.AreSame(window.ProjectListView, Keyboard.FocusedElement,
                "再次关闭后真实键盘焦点仍应回到工程列表。");
        }, activate: true));
    }

    /// <summary>装饰性 TextBlock / 图标不进入 Tab 顺序，可见交互控件全部保留 Tab 停靠。</summary>
    [TestMethod]
    public void MainWindow_DecorativeElements_DoNotEnterTabOrder()
    {
        RunOnSta(() => WithMainWindow((window, vm) =>
        {
            vm.IsProjectInspectorOpen = true;
            window.UpdateLayout();
            AssertDecorativeElementsNotFocusable(window);
        }));
    }

    /// <summary>
    /// 命令面板（自身只有搜索框）与快捷键帮助（关闭按钮）独立成窗，
    /// 都必须应用 Cycle、窗口级语义名，并且没有未命名的交互控件。
    /// </summary>
    [TestMethod]
    public void CommandPaletteAndShortcutHelp_AreSelfContainedAccessibleWindows()
    {
        RunOnSta(() =>
        {
            var commands = new[]
            {
                new PaletteCommand("运行所选工程", "运行", "F5", new RelayCommand(() => { })),
                new PaletteCommand("打开命令面板", "视图", "Ctrl+K", new RelayCommand(() => { })),
                new PaletteCommand("快捷键帮助", "帮助", "F1", new RelayCommand(() => { }))
            };

            var palette = new CommandPaletteWindow(commands) { ShowActivated = false };
            try
            {
                palette.Show();
                palette.UpdateLayout();

                Assert.AreEqual(KeyboardNavigationMode.Cycle,
                    KeyboardNavigation.GetTabNavigation(palette),
                    "命令面板应显式 Cycle Tab 导航。");
                Assert.AreEqual("命令面板", AutomationProperties.GetName(palette));
                AssertInteractiveControlsNamed(palette, "CommandPaletteWindow");
                Assert.AreEqual("搜索命令", AutomationProperties.GetName(palette.SearchBox));
                Assert.IsNotNull(palette.SearchBox.FocusVisualStyle,
                    "命令面板搜索框应套用统一焦点可视样式。");
                Assert.IsFalse(string.IsNullOrWhiteSpace(
                        AutomationProperties.GetName(palette.ResultsList)),
                    "命令结果列表也应有语义名称（屏幕阅读器需要知道结果区域）。");
            }
            finally
            {
                if (palette.IsLoaded) palette.Close();
            }

            var help = new ShortcutHelpWindow(commands) { ShowActivated = false };
            try
            {
                help.Show();
                help.UpdateLayout();

                Assert.AreEqual(KeyboardNavigationMode.Cycle,
                    KeyboardNavigation.GetTabNavigation(help),
                    "快捷键帮助应显式 Cycle Tab 导航。");
                Assert.AreEqual("快捷键帮助", AutomationProperties.GetName(help));
                AssertInteractiveControlsNamed(help, "ShortcutHelpWindow");
                var closeButton = FindByAutomationId<Button>(help, "ShortcutHelpCloseButton");
                Assert.IsNotNull(closeButton, "快捷键帮助窗口应有 AutomationId=ShortcutHelpCloseButton 的关闭按钮。");
                Assert.AreEqual("关闭快捷键帮助", AutomationProperties.GetName(closeButton));
            }
            finally
            {
                if (help.IsLoaded) help.Close();
            }
        });
    }

    /// <summary>
    /// 设置抽屉与主工具栏的主题/输入控件必须继承 AppTheme 的统一焦点可视样式，
    /// 保证深色/高对比度下焦点框依旧高对比可见。
    /// </summary>
    [TestMethod]
    public void MainWindow_TextBoxesAndComboBoxes_UseSharedFocusVisualStyle()
    {
        RunOnSta(() => WithMainWindow((window, vm) =>
        {
            var controls = InteractiveControls(window)
                .Where(control => control is TextBox or ComboBox or CheckBox or RadioButton)
                .ToList();
            Assert.IsTrue(controls.Count >= 10,
                "主窗口应有足够数量的输入/选择控件（主题、搜索、版本号、复选等）。");

            foreach (var control in controls)
            {
                Assert.IsNotNull(control.FocusVisualStyle,
                    $"{Describe(control)} 未应用统一 FocusVisualStyle——键盘焦点不可见。");
            }
        }));
    }
}
