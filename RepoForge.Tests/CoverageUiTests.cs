using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Plugins;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.ViewModels.Pipeline;
using RepoForge.Views;
using RepoForge.Views.Pipeline;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace RepoForge.Tests;

/// <summary>
/// UI 交互 / 命令 / 绑定补充测试：在真实 WPF 窗口（独立 STA 线程）里验证
/// 「命令 CanExecute 联动、批量勾选落盘、输出行染色、项目列表模板触发器、
/// 工作区切换、键盘 code-behind、Pipeline/ProjectManager/RunHistory/About 的关键绑定」。
/// <para>
/// 与已有用例的分工：
/// <list type="bullet">
///   <item><c>WindowRenderSmokeTests</c> 只做「构造 + 渲染 + 关闭」；本文件会断言控件/命令的实际状态；</item>
///   <item><c>WindowUiTests</c> 覆盖工作区切换/标题跟随与插件宿主共享；本文件换角度验证
///         「运行中禁止切换」「切换后版本页失效」「选择命令落盘」等；</item>
///   <item><c>PipelineCanvasViewModelTests</c>/<c>PanelRenderDiagnosticTests</c> 覆盖 VM 与属性面板；
///         本文件验证窗口可视化树里颜色、工具箱与节点模板真的按绑定渲染。</item>
/// </list>
/// </para>
/// <para>
/// 数据隔离：全部使用 <c>%TEMP%\repoforge-tests\&lt;guid&gt;</c> 下的临时数据根
/// （直接 <c>new WorkspaceService(root, legacy)</c>，不依赖进程级环境变量，避免并行用例互相覆盖）。
/// 所有用例都不点击会弹 MessageBox / 文件对话框的命令；会弹窗的窗口在 <c>finally</c> 里先复位
/// <c>IsBusy</c> 再关闭（主窗口在运行中关窗会弹「确定退出」确认框）。
/// </para>
/// </summary>
[TestClass]
public class CoverageUiTests
{
    private const int DefaultTimeoutSeconds = 60;

    // ── STA 线程 / Dispatcher ───────────────────────────────────────────────

    /// <summary>
    /// 在独立 STA 线程上执行 WPF 操作（控件必须在 STA 线程创建），并回抛断言/渲染异常。
    /// Join 超时用来捕获死循环 / UI 线程阻塞；异常先捕获再在测试线程上重抛，避免被后台线程吞掉。
    /// </summary>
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
            $"UI 操作未在 {timeoutSeconds}s 内完成——疑似死循环或界面阻塞。");
        Assert.IsNull(error, error?.ToString());
    }

    /// <summary>把当前 STA 线程的 Dispatcher 队列跑空（处理绑定回写 / 布局 / CommandManager 重查）。</summary>
    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    // ── 临时数据根 ──────────────────────────────────────────────────────────

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDirectory(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 清理尽力而为：残留的临时目录由系统回收，不应遮住测试结论。 */ }
    }

    /// <summary>在临时「数据根 + 旧配置根」下执行用例，结束后尽力清理。</summary>
    private static void WithTempRoots(Action<string, string> body)
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        try { body(root, legacy); }
        finally
        {
            TryDeleteDirectory(root);
            TryDeleteDirectory(legacy);
        }
    }

    /// <summary>在临时工作区里预写 projects.json，模拟「已有工程」的真实启动状态。</summary>
    private static void SeedProjects(WorkspaceInfo workspace, params ProjectEntry[] entries)
    {
        var saved = new ProjectConfigService(workspace.Directory)
            .Save(new ProjectConfig { Projects = [.. entries] });
        Assert.IsTrue(saved, "临时工作区的 projects.json 应能写入成功。");
    }

    private static ProjectConfig LoadSavedProjects(WorkspaceInfo workspace)
        => new ProjectConfigService(workspace.Directory).Load();

    /// <summary>断言 projects.json 里每个工程的最终勾选状态（批量命令必须落盘到最后一次状态）。</summary>
    private static void AssertSavedSelection(WorkspaceInfo workspace, params (string Name, bool Selected)[] expected)
    {
        var saved = LoadSavedProjects(workspace);
        Assert.AreEqual(expected.Length, saved.Projects.Count,
            "projects.json 里的工程数量应与预期一致（批量写盘不能写丢或写重）。");

        foreach (var (name, selected) in expected)
        {
            var entry = saved.Projects.SingleOrDefault(p => p.Name == name);
            Assert.IsNotNull(entry, $"projects.json 里应保留工程 {name}。");
            Assert.AreEqual(selected, entry!.IsSelected,
                $"{name}.IsSelected 应落盘为 {selected}——否则重启后勾选状态回退。");
        }
    }

    // ── 可视化树工具 ────────────────────────────────────────────────────────

    /// <summary>深度优先枚举可视化树子元素（定位没有 x:Name 的模板控件）。</summary>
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

    /// <summary>取 ItemsControl 为指定数据项生成的真实容器；列表有虚拟化时先滚动到可见处。</summary>
    private static T RequireItemContainer<T>(ItemsControl owner, object item, string because)
        where T : DependencyObject
    {
        owner.UpdateLayout();
        if (owner.ItemContainerGenerator.ContainerFromItem(item) is T container)
            return container;

        if (owner is ListBox listBox)
        {
            listBox.ScrollIntoView(item);
            owner.UpdateLayout();
            if (owner.ItemContainerGenerator.ContainerFromItem(item) is T scrolled)
                return scrolled;
        }

        owner.ApplyTemplate();
        owner.UpdateLayout();
        if (owner.ItemContainerGenerator.ContainerFromItem(item) is T retried)
            return retried;

        throw new AssertFailedException(
            $"{because}：ItemContainerGenerator 未能为 {item} 生成 {typeof(T).Name} 容器" +
            "（控件可能还没进入可视化树，或列表项被虚拟化）。");
    }

    private static TreeViewItem RequireTreeViewItem(TreeView tree, object item, string because)
    {
        tree.UpdateLayout();
        if (tree.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem container)
            return container;

        tree.ApplyTemplate();
        tree.UpdateLayout();
        if (tree.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem retried)
            return retried;

        throw new AssertFailedException($"{because}：TreeView 未生成根节点的 TreeViewItem 容器。");
    }

    // ── 颜色断言 ────────────────────────────────────────────────────────────

    private static Color ParseColor(string hex)
        => ((SolidColorBrush)new BrushConverter().ConvertFromString(hex)!).Color;

    private static void AssertBrushColor(Brush? brush, string expectedHex, string because)
    {
        Assert.IsTrue(brush is SolidColorBrush,
            $"{because}（期望 {expectedHex}，实际画刷类型为 {brush?.GetType().Name ?? "null"}）");
        Assert.AreEqual(ParseColor(expectedHex), ((SolidColorBrush)brush!).Color, because);
    }

    // ── MainWindow：命令状态 ────────────────────────────────────────────────

    /// <summary>
    /// 工具栏命令的 CanExecute 联动：Build/Git 必须「有工程 + 空闲」才可用；
    /// 运行中（IsBuilding / IsGitRunning）所有会修改工程集合或启动并行任务的命令都必须禁用，
    /// 而 Cancel 与「只读打开目录」保持可用。
    /// </summary>
    [TestMethod]
    public void MainWindow_BuildGitAndWorkspaceCommands_TrackProjectsAndRunningState()
    {
        WithTempRoots((root, legacy) => RunOnSta(() =>
        {
            var service = new WorkspaceService(root, legacy);
            var vm = new MainViewModel(service);
            MainWindow? window = null;
            try
            {
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                vm.IsBottomPanelExpanded = true;
                window.MainTabControl.SelectedIndex = 2;   // 构建输出
                window.UpdateLayout();

                Assert.AreEqual(0, vm.Projects.Count, "新工作区启动时工程列表应为空。");
                Assert.IsFalse(vm.BuildCommand.CanExecute(null),
                    "没有工程时 Run 应禁用——否则点了只会得到「No projects selected」的空跑。");
                Assert.IsFalse(vm.GitPullCommand.CanExecute(null), "没有工程时 Git Pull 应禁用。");
                Assert.IsFalse(vm.GitFetchCommand.CanExecute(null), "没有工程时 Git Fetch 应禁用。");
                Assert.IsFalse(vm.CancelBuildCommand.CanExecute(null), "没有任务在跑时 Cancel 应禁用。");
                Assert.IsTrue(vm.OpenProjectManagerCommand.CanExecute(null),
                    "空闲时项目管理器应可用——它正是添加第一个工程的入口。");

                // 直接往集合里加一个工程即可改变 CanExecute（命令只依赖 Projects.Count）。
                vm.Projects.Add(new ProjectItem
                {
                    Name = "Demo",
                    FilePath = Path.Combine(root, "Demo.csproj")
                });
                Assert.IsTrue(vm.BuildCommand.CanExecute(null), "有工程且空闲时 Run 应恢复可用。");
                Assert.IsTrue(vm.GitPullCommand.CanExecute(null), "有工程且空闲时 Git Pull 应可用。");
                Assert.IsTrue(vm.GitFetchCommand.CanExecute(null), "有工程且空闲时 Git Fetch 应可用。");

                vm.IsBuilding = true;
                Assert.IsTrue(vm.IsOperationRunning, "IsBuilding 应映射为 IsOperationRunning。");
                Assert.IsFalse(vm.BuildCommand.CanExecute(null), "IsBuilding=true 时 Run 必须禁用（防重入）。");
                Assert.IsFalse(vm.GitPullCommand.CanExecute(null), "构建中不能再启动 Git Pull（互斥）。");
                Assert.IsFalse(vm.OpenProjectManagerCommand.CanExecute(null),
                    "运行中不允许改工程集合（否则构建上下文与列表不一致）。");
                Assert.IsTrue(vm.CancelBuildCommand.CanExecute(null), "有任务运行时 Cancel 应可用。");
                Assert.IsFalse(vm.NewWorkspaceCommand.CanExecute(null), "运行中不允许新建工作区。");
                Assert.IsFalse(vm.RenameWorkspaceCommand.CanExecute(null), "运行中不允许重命名工作区。");
                Assert.IsFalse(vm.RefreshWorkspacesCommand.CanExecute(null), "运行中不允许重扫工作区。");
                Assert.IsTrue(vm.OpenWorkspaceFolderCommand.CanExecute(null),
                    "「打开工作区目录」是只读操作，不应被运行状态挡住。");

                vm.IsBuilding = false;
                vm.IsGitRunning = true;
                Assert.IsFalse(vm.BuildCommand.CanExecute(null), "Git 运行中同样必须禁用 Run（共享输出/取消令牌）。");
                Assert.IsFalse(vm.GitPullCommand.CanExecute(null), "Git 运行中不能再次启动 Git Pull。");
                Assert.IsTrue(vm.CancelBuildCommand.CanExecute(null), "Git 运行中 Cancel 也应可用。");

                vm.IsGitRunning = false;
                Assert.IsTrue(vm.BuildCommand.CanExecute(null), "运行标志复位后命令应恢复可用。");
                Assert.IsTrue(vm.GitPullCommand.CanExecute(null), "运行标志复位后 Git 命令应恢复可用。");
                Assert.IsFalse(vm.CancelBuildCommand.CanExecute(null), "空闲后 Cancel 应重新禁用。");
            }
            finally
            {
                // 关键：主窗口在 IsBusy 时关窗会弹 MessageBox —— 先复位再关，测试才不会挂住。
                vm.IsBuilding = false;
                vm.IsGitRunning = false;
                if (window?.IsLoaded == true) window.Close();
                else vm.Dispose();
            }
        }));
    }

    /// <summary>
    /// 工作区下拉：运行中直接改 SelectedItem 必须被拒绝并回退显示（且留下可见警告）；
    /// 运行结束后切换成功，标题、工程列表与版本页状态一起跟随。
    /// </summary>
    [TestMethod]
    public void MainWindow_WorkspaceSelector_RejectsSwitchWhileRunning_ThenFollowsTitleProjectsAndVersionState()
    {
        WithTempRoots((root, legacy) =>
        {
            var service = new WorkspaceService(root, legacy);
            var workspace = service.Create("默认工作区", WorkspaceService.DefaultWorkspaceId);
            var demoDir = Path.Combine(root, "DemoRepo");
            Directory.CreateDirectory(demoDir);
            SeedProjects(workspace, new ProjectEntry { Name = "Demo", FilePath = demoDir });
            _ = service.Create("第二个");

            RunOnSta(() =>
            {
                var previousContext = SynchronizationContext.Current;
                // 模拟真实 UI 线程：LoadVersionDataAsync 的续体要回投到本线程才能安全建 VM。
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                MainWindow? window = null;
                var vm = new MainViewModel(service);
                try
                {
                    // 触发版本页异步加载，得到非空 VersionVM —— 才能验证「切换后失效」。
                    Assert.AreEqual(1, vm.Projects.Count, "默认工作区应加载到预置的 1 个工程。");
                    vm.IsVersionTabActive = true;
                    var timer = Stopwatch.StartNew();
                    while (!vm.HasVersionVM && timer.ElapsedMilliseconds < 10000)
                    {
                        PumpDispatcher();
                        Thread.Sleep(10);
                    }
                    Assert.IsTrue(vm.HasVersionVM,
                        "选中工程并激活版本页后应异步加载出 VersionVM（10s 内未完成说明加载链路坏了）。");

                    window = new MainWindow(vm) { ShowActivated = false };
                    window.Show();
                    window.UpdateLayout();

                    var selector = Descendants(window).OfType<ComboBox>()
                        .FirstOrDefault(c => ReferenceEquals(c.ItemsSource, vm.Workspaces));
                    Assert.IsNotNull(selector, "工具栏里应有绑定 Workspaces 的下拉框。");
                    Assert.AreEqual(2, selector!.Items.Count, "两个工作区都应列在下拉框里。");
                    Assert.AreSame(vm.CurrentWorkspace, selector.SelectedItem,
                        "初始选中项应是当前工作区实例（按 Id 匹配，不是同名的新对象）。");

                    var current = vm.CurrentWorkspace!;
                    // 必须用 Workspaces 列表里的**同一个实例**：ComboBox 只会选中 Items 里的对象。
                    var other = vm.Workspaces.First(w =>
                        !string.Equals(w.Id, current.Id, StringComparison.OrdinalIgnoreCase));
                    var title = window.Title;

                    // 运行中：模拟用户在下拉框里选择另一个工作区。
                    vm.IsBuilding = true;
                    selector.SelectedItem = other;
                    PumpDispatcher();
                    window.UpdateLayout();

                    Assert.AreSame(current, vm.CurrentWorkspace,
                        "运行中切换工作区必须被拒绝，否则在途任务会写到已切换的数据目录。");
                    Assert.AreSame(current, selector.SelectedItem,
                        "被拒绝后下拉框必须回退显示实际工作区，不能停在新选择上骗用户。");
                    Assert.AreEqual(title + "  ·  运行中", window.Title,
                        "运行中标题应带状态后缀，但工作区名保持不变（切换被拒绝）。");
                    Assert.AreEqual(1, vm.Projects.Count, "切换被拒绝时工程列表应保持原样。");
                    Assert.IsTrue(vm.HasVersionVM, "切换被拒绝时版本页状态不应被清空。");
                    Assert.IsTrue(vm.OutputLines.Any(l => l.Text.Contains("已取消切换工作区")),
                        "拒绝切换应留下可见警告，而不是静默吞掉用户操作。");

                    // 空闲后同一个选择应成功生效。
                    vm.IsBuilding = false;
                    selector.SelectedItem = other;
                    PumpDispatcher();
                    window.UpdateLayout();

                    Assert.AreSame(other, vm.CurrentWorkspace, "空闲时切换工作区应真正生效。");
                    Assert.AreEqual("RepoForge — 第二个", window.Title, "标题应跟随新工作区名称。");
                    Assert.AreEqual(0, vm.Projects.Count,
                        "第二个工作区是空的，切换后工程列表应清空（而不是残留上一个工作区的工程）。");
                    Assert.IsFalse(vm.HasVersionVM,
                        "切换工作区必须让旧版本页失效（旧仓库数据不能继续显示/操作）。");
                }
                finally
                {
                    vm.IsBuilding = false;
                    vm.IsGitRunning = false;
                    if (window?.IsLoaded == true) window.Close();
                    else vm.Dispose();
                    SynchronizationContext.SetSynchronizationContext(previousContext);
                }
            });
        });
    }

    /// <summary>
    /// 全选 / 全不选 / 反选：必须改写每个工程的 IsSelected，并把**最终**状态写进 projects.json。
    /// 产品用 <c>_suppressProjectSave</c> 在批处理期间抑制逐项写盘、结束后只保存一次；
    /// 这里用磁盘最终值兜底验证（多次写盘或漏写都会让重启后的勾选状态不对）。
    /// </summary>
    [TestMethod]
    public void MainWindow_SelectionCommands_UpdateEveryProjectAndPersistFinalState()
    {
        WithTempRoots((root, legacy) =>
        {
            var service = new WorkspaceService(root, legacy);
            var workspace = service.Create("默认工作区", WorkspaceService.DefaultWorkspaceId);

            ProjectEntry BuildEntry(string name)
            {
                var dir = Path.Combine(root, name);
                Directory.CreateDirectory(dir);
                var csproj = Path.Combine(dir, name + ".csproj");
                File.WriteAllText(csproj, "<Project />");
                return new ProjectEntry { Name = name, FilePath = csproj };
            }

            SeedProjects(workspace, BuildEntry("Alpha"), BuildEntry("Beta"), BuildEntry("Gamma"));

            RunOnSta(() =>
            {
                var vm = new MainViewModel(service);
                MainWindow? window = null;
                try
                {
                    window = new MainWindow(vm) { ShowActivated = false };
                    window.Show();
                    window.UpdateLayout();

                    Assert.AreEqual(3, vm.Projects.Count, "应加载 3 个预置工程。");
                    Assert.IsTrue(vm.Projects.All(p => p.IsSelected), "projects.json 默认 IsSelected=true。");

                    Assert.IsTrue(vm.SelectAllCommand.CanExecute(null), "全选命令无前置条件，应始终可执行。");
                    Assert.IsTrue(vm.DeselectAllCommand.CanExecute(null), "全不选命令无前置条件。");
                    Assert.IsTrue(vm.InvertSelectionCommand.CanExecute(null), "反选命令无前置条件。");

                    vm.DeselectAllCommand.Execute(null);
                    window.UpdateLayout();
                    Assert.IsTrue(vm.Projects.All(p => !p.IsSelected), "全不选应把每个工程都置为未勾选。");
                    AssertSavedSelection(workspace, ("Alpha", false), ("Beta", false), ("Gamma", false));

                    vm.SelectAllCommand.Execute(null);
                    window.UpdateLayout();
                    Assert.IsTrue(vm.Projects.All(p => p.IsSelected), "全选应把每个工程都置为勾选。");
                    AssertSavedSelection(workspace, ("Alpha", true), ("Beta", true), ("Gamma", true));

                    vm.InvertSelectionCommand.Execute(null);
                    window.UpdateLayout();
                    Assert.IsTrue(vm.Projects.All(p => !p.IsSelected), "反选应逐项取反（全勾 -> 全不勾）。");
                    AssertSavedSelection(workspace, ("Alpha", false), ("Beta", false), ("Gamma", false));

                    // 单项勾选（非批处理）仍应立即落盘，作为批处理行为的对照。
                    vm.Projects[0].IsSelected = true;
                    vm.InvertSelectionCommand.Execute(null);
                    window.UpdateLayout();
                    CollectionAssert.AreEqual(
                        new[] { false, true, true },
                        vm.Projects.Select(p => p.IsSelected).ToArray(),
                        "反选应按每项当前值取反（混合状态也要正确）。");
                    AssertSavedSelection(workspace, ("Alpha", false), ("Beta", true), ("Gamma", true));
                }
                finally
                {
                    vm.IsBuilding = false;
                    vm.IsGitRunning = false;
                    if (window?.IsLoaded == true) window.Close();
                    else vm.Dispose();
                }
            });
        });
    }

    /// <summary>
    /// Summary 的 Clear 命令随 SummaryEntries 的有无自动启用/禁用；
    /// Summary 树通过 HierarchicalDataTemplate 真正渲染出运行标题，清空后命令重新禁用。
    /// </summary>
    [TestMethod]
    public void MainWindow_ClearSummaryCommand_TracksSummaryEntriesAndClearsTree()
    {
        WithTempRoots((root, legacy) => RunOnSta(() =>
        {
            var service = new WorkspaceService(root, legacy);
            var vm = new MainViewModel(service);
            MainWindow? window = null;
            try
            {
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                vm.IsBottomPanelExpanded = true;
                window.MainTabControl.SelectedIndex = 2;   // 构建输出
                window.UpdateLayout();

                Assert.IsFalse(vm.ClearSummaryCommand.CanExecute(null),
                    "没有摘要条目时 Clear 应禁用——否则点了也没有任何可清的东西。");
                Assert.AreEqual(0, window.SummaryTreeView.Items.Count);
                Assert.AreSame(vm.SummaryEntries, window.SummaryTreeView.ItemsSource,
                    "Summary 树应直接绑定 MainViewModel.SummaryEntries。");

                var run = new RunSummary(1, "Build");
                run.Phases.Add(new PhaseSummary("Build Wave 1"));
                vm.SummaryEntries.Add(run);
                vm.IsBottomPanelExpanded = true;
                window.MainTabControl.SelectedIndex = 1;   // 汇总页
                window.UpdateLayout();

                Assert.IsTrue(vm.ClearSummaryCommand.CanExecute(null),
                    "有摘要条目后 Clear 应立即变为可用。");
                Assert.AreEqual(1, window.SummaryTreeView.Items.Count,
                    "新增 RunSummary 后 Summary 树应渲染 1 个根节点。");

                var rootItem = RequireTreeViewItem(window.SummaryTreeView, run,
                    "Summary 树应生成根节点的 TreeViewItem");
                rootItem.UpdateLayout();
                Assert.IsTrue(rootItem.IsExpanded,
                    "TreeViewItem.IsExpanded 应绑定 RunSummary.IsExpanded（默认 true，运行结果一次展开可见）。");
                Assert.IsTrue(Descendants(rootItem).OfType<TextBlock>().Any(t => t.Text.Contains("Build")),
                    "根节点模板应通过 RunLabel 渲染出运行标题（HierarchicalDataTemplate 生效）。");

                vm.ClearSummaryCommand.Execute(null);
                window.UpdateLayout();
                Assert.AreEqual(0, vm.SummaryEntries.Count, "Clear 应清空 ViewModel 的摘要集合。");
                Assert.AreEqual(0, window.SummaryTreeView.Items.Count, "摘要树应同步清空（ObservableCollection 绑定）。");
                Assert.IsFalse(vm.ClearSummaryCommand.CanExecute(null), "清空后 Clear 应重新禁用。");
            }
            finally
            {
                vm.IsBuilding = false;
                vm.IsGitRunning = false;
                if (window?.IsLoaded == true) window.Close();
                else vm.Dispose();
            }
        }));
    }

    // ── MainWindow：输出行染色 ──────────────────────────────────────────────

    /// <summary>
    /// 输出面板的共享样式（Themes/OutputPanel.xaml）按 <see cref="OutputLine.Type"/> 染色：
    /// 这里在真实 ListBox 的 ListBoxItem 上断言最终 Foreground/FontWeight，
    /// 而不是只测 ViewModel——样式/模板回归只有真正布局后才暴露。
    /// </summary>
    [TestMethod]
    public void MainWindow_OutputListItems_UseTypeBasedForegroundFromSharedStyle()
    {
        WithTempRoots((root, legacy) => RunOnSta(() =>
        {
            var service = new WorkspaceService(root, legacy);
            var vm = new MainViewModel(service);
            MainWindow? window = null;
            try
            {
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                vm.IsBottomPanelExpanded = true;
                window.MainTabControl.SelectedIndex = 2;   // 构建输出
                window.UpdateLayout();

                // 分类器只认 MSBuild 风格的 ": warning "（以及 ⏭），不认 "[WARN]"；
                // 所以 Warning 用显式类型构造，验证的是样式触发器而不是分类文本。
                Assert.AreEqual(OutputLineType.Error, OutputLine.From("[ERR] C:\\x.cs(1,1): boom").Type,
                    "[ERR] 前缀应被判为 Error（否则整行不会染红）。");
                Assert.AreEqual(OutputLineType.Warning,
                    OutputLine.From("x.cs(2,2): warning CS0168: unused variable").Type,
                    "MSBuild 风格的 ': warning ' 应被判为 Warning。");
                Assert.AreEqual(OutputLineType.Success, OutputLine.From("✔  Build succeeded.").Type,
                    "✔ 应被判为 Success。");
                Assert.AreEqual(OutputLineType.Separator, OutputLine.From(new string('─', 60)).Type,
                    "整行 U+2500 分隔线应被判为 Separator。");

                var error = new OutputLine("[ERR] C:\\x.cs(1,1): boom", OutputLineType.Error);
                var explicitWarning = new OutputLine("[WARN] something odd happened", OutputLineType.Warning);
                var classifiedWarning = OutputLine.From("x.cs(2,2): warning CS0168: unused variable");
                var success = OutputLine.From("✔  Build succeeded.");
                var heading = OutputLine.From("▶  Building: Demo");
                var separator = OutputLine.From(new string('─', 60));
                var normal = OutputLine.From("plain line");

                vm.OutputLines.Add(error);
                vm.OutputLines.Add(explicitWarning);
                vm.OutputLines.Add(classifiedWarning);
                vm.OutputLines.Add(success);
                vm.OutputLines.Add(heading);
                vm.OutputLines.Add(separator);
                vm.OutputLines.Add(normal);
                window.UpdateLayout();

                Assert.AreEqual(7, window.OutputListBox.Items.Count,
                    "输出 ListBox 应渲染 7 行（ItemsSource 绑定生效）。");
                Assert.AreSame(vm.OutputLines, window.OutputListBox.ItemsSource,
                    "输出列表应直接绑定 MainViewModel.OutputLines。");
                window.OutputListBox.UpdateLayout();
                window.OutputListBox.ScrollIntoView(error);
                window.UpdateLayout();

                var errorItem = RequireItemContainer<ListBoxItem>(window.OutputListBox, error,
                    "错误行应生成 ListBoxItem");
                AssertBrushColor(errorItem.Foreground, "#F48771", "Error 行应为偏红的前景色。");
                Assert.AreEqual(FontWeights.SemiBold, errorItem.FontWeight,
                    "Error 行应加粗，便于在长日志里定位失败。");

                var explicitWarningItem = RequireItemContainer<ListBoxItem>(window.OutputListBox, explicitWarning,
                    "[WARN] 行应生成 ListBoxItem");
                AssertBrushColor(explicitWarningItem.Foreground, "#D7BA7D",
                    "Warning 行应为偏黄的前景色（显式 OutputLineType.Warning）。");

                var classifiedWarningItem = RequireItemContainer<ListBoxItem>(window.OutputListBox, classifiedWarning,
                    "分类为 Warning 的行应生成 ListBoxItem");
                AssertBrushColor(classifiedWarningItem.Foreground, "#D7BA7D",
                    "被分类器判为 Warning 的行也应用同一前景色。");

                var successItem = RequireItemContainer<ListBoxItem>(window.OutputListBox, success,
                    "成功行应生成 ListBoxItem");
                AssertBrushColor(successItem.Foreground, "#4EC994", "Success 行应为绿色前景。");
                Assert.AreEqual(FontWeights.SemiBold, successItem.FontWeight, "Success 行应加粗。");

                var headingItem = RequireItemContainer<ListBoxItem>(window.OutputListBox, heading,
                    "标题行应生成 ListBoxItem");
                AssertBrushColor(headingItem.Foreground, "#4FC1FF", "Heading 行应为蓝色前景。");
                Assert.AreEqual(FontWeights.SemiBold, headingItem.FontWeight, "Heading 行应加粗。");

                var separatorItem = RequireItemContainer<ListBoxItem>(window.OutputListBox, separator,
                    "分隔线应生成 ListBoxItem");
                AssertBrushColor(separatorItem.Foreground, "#383838",
                    "Separator 行应使用暗色前景（不抢视觉焦点）。");

                var normalItem = RequireItemContainer<ListBoxItem>(window.OutputListBox, normal,
                    "普通行应生成 ListBoxItem");
                AssertBrushColor(normalItem.Foreground, "#D4D4D4", "普通行应使用默认浅灰前景。");
            }
            finally
            {
                vm.IsBuilding = false;
                vm.IsGitRunning = false;
                if (window?.IsLoaded == true) window.Close();
                else vm.Dispose();
            }
        }));
    }

    // ── MainWindow：键盘 code-behind ────────────────────────────────────────

    /// <summary>
    /// Esc 关闭搜索栏：<c>MainWindow.OnWindowKeyDown</c> 是 code-behind 逻辑，
    /// 这里直接向窗口派发真实的 KeyDown 事件（不依赖物理键盘），验证它被消费且面板收起。
    /// Ctrl+F / F5 需要真实修饰键状态且会启动构建，不在本用例里模拟。
    /// </summary>
    [TestMethod]
    public void MainWindow_EscapeKey_HidesOpenSearchPanel()
    {
        WithTempRoots((root, legacy) => RunOnSta(() =>
        {
            var service = new WorkspaceService(root, legacy);
            var vm = new MainViewModel(service);
            MainWindow? window = null;
            try
            {
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                // 搜索栏默认隐藏；这里模拟 Ctrl+F 已经把它打开。
                window.SearchPanel.Visibility = Visibility.Visible;
                window.UpdateLayout();
                Assert.AreEqual(Visibility.Visible, window.SearchPanel.Visibility,
                    "前置条件：搜索栏应处于可见状态。");

                var source = PresentationSource.FromVisual(window);
                Assert.IsNotNull(source,
                    "窗口 Show 之后应存在 PresentationSource（无桌面会话的宿主无法做按键派发）。");

                var key = new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, Key.Escape)
                {
                    RoutedEvent = Keyboard.KeyDownEvent
                };
                window.RaiseEvent(key);

                Assert.IsTrue(key.Handled, "Esc 应被窗口的 KeyDown 处理器消费（避免继续传给其它控件）。");
                Assert.AreEqual(Visibility.Collapsed, window.SearchPanel.Visibility,
                    "Esc 应关闭搜索栏——这是 code-behind 里显式处理的快捷键。");
            }
            finally
            {
                vm.IsBuilding = false;
                vm.IsGitRunning = false;
                if (window?.IsLoaded == true) window.Close();
                else vm.Dispose();
            }
        }));
    }

    // ── MainWindow：项目列表 DataTemplate 触发器 ────────────────────────────

    /// <summary>
    /// 左侧工程列表的模板触发器：Git Only 工程隐藏 Build/Rebuild 选项并显示「⭐ Git Only」；
    /// 未勾选工程名变灰；BuildStatus 映射为状态点颜色。这些都是已有的绑定但此前没有窗口级断言。
    /// </summary>
    [TestMethod]
    public void MainWindow_ProjectListTemplate_HidesBuildOptionsForGitOnlyAndColorsStatusDot()
    {
        WithTempRoots((root, legacy) =>
        {
            var service = new WorkspaceService(root, legacy);
            var workspace = service.Create("默认工作区", WorkspaceService.DefaultWorkspaceId);

            var alphaDir = Path.Combine(root, "Alpha");
            Directory.CreateDirectory(alphaDir);
            var alphaFile = Path.Combine(alphaDir, "Alpha.csproj");
            File.WriteAllText(alphaFile, "<Project />");

            var betaDir = Path.Combine(root, "BetaRepo");
            Directory.CreateDirectory(betaDir);

            SeedProjects(workspace,
                new ProjectEntry { Name = "Alpha", FilePath = alphaFile },
                new ProjectEntry { Name = "Beta", FilePath = betaDir });

            RunOnSta(() =>
            {
                var vm = new MainViewModel(service);
                MainWindow? window = null;
                try
                {
                    window = new MainWindow(vm) { ShowActivated = false };
                    window.Show();
                    window.UpdateLayout();

                    var alpha = vm.Projects.Single(p => p.Name == "Alpha");
                    var beta = vm.Projects.Single(p => p.Name == "Beta");
                    Assert.IsFalse(alpha.GitOnly, "Alpha 指向真实 .csproj，应被视为可构建工程。");
                    Assert.IsTrue(beta.GitOnly, "Beta 指向目录，应被视为 Git Only 工程。");

                    var projectList = Descendants(window).OfType<ListView>()
                        .FirstOrDefault(lv => ReferenceEquals(lv.ItemsSource, vm.ProjectsView));
                    Assert.IsNotNull(projectList, "左侧应有绑定 Projects 的 ListView。");

                    var alphaContainer = RequireItemContainer<ListViewItem>(projectList!, alpha,
                        "Alpha 应生成列表项容器");
                    var betaContainer = RequireItemContainer<ListViewItem>(projectList!, beta,
                        "Beta 应生成列表项容器");

                    // 按绑定路径找复选框：GitOnly 时复选框是 Collapsed，
                    // 其 ContentPresenter 可能还没生成内容，靠文本 "Build" 找会漏。
                    static System.Windows.Controls.Primitives.ToggleButton? FindBuildCheckBox(DependencyObject container) =>
                        Descendants(container).OfType<System.Windows.Controls.Primitives.ToggleButton>()
                            .FirstOrDefault(cb => BindingOperations
                                .GetBinding(cb, System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)
                                ?.Path?.Path == nameof(RepoForge.Models.ProjectItem.DoBuild));

                    var alphaBuildCheck = FindBuildCheckBox(alphaContainer);
                    var betaBuildCheck = FindBuildCheckBox(betaContainer);
                    Assert.IsNotNull(alphaBuildCheck, "可构建工程应渲染 Build 勾选框。");
                    Assert.IsNotNull(betaBuildCheck, "Git Only 工程模板里也应存在 Build 勾选框（靠触发器隐藏）。");
                    Assert.IsInstanceOfType<RadioButton>(alphaBuildCheck,
                        "构建/重新构建/跳过必须是单选 RadioButton，而不是可同时勾选的 CheckBox。");
                    Assert.AreEqual(Visibility.Visible, alphaBuildCheck!.Visibility,
                        "可构建工程的 Build 勾选应可见。");
                    Assert.AreEqual(Visibility.Collapsed, betaBuildCheck!.Visibility,
                        "Git Only 工程没有编译阶段，Build 勾选必须隐藏。");

                    var betaBadge = Descendants(betaContainer).OfType<TextBlock>()
                        .FirstOrDefault(t => t.Text == "仅 Git");
                    Assert.IsNotNull(betaBadge, "Git Only 工程应渲染「仅 Git」标记。");
                    Assert.AreEqual(Visibility.Visible, betaBadge!.Visibility, "仅 Git 标记应可见。");

                    var alphaBadge = Descendants(alphaContainer).OfType<TextBlock>()
                        .FirstOrDefault(t => t.Text == "仅 Git");
                    Assert.IsNotNull(alphaBadge, "可构建工程模板里也应存在该标记（靠触发器隐藏）。");
                    Assert.AreEqual(Visibility.Collapsed, alphaBadge!.Visibility,
                        "可构建工程不应显示 Git Only 标记。");

                    // 未勾选的工程名变灰（触发器）。
                    var alphaName = Descendants(alphaContainer).OfType<TextBlock>()
                        .First(t => t.Text == "Alpha");
                    alpha.IsSelected = false;
                    window.UpdateLayout();
                    AssertBrushColor(alphaName.Foreground, "#6B7280",
                        "未勾选工程名应变灰，让已选工程在长列表里一眼可辨。");

                    // BuildStatus -> 状态点颜色。
                    var statusDot = Descendants(betaContainer).OfType<Ellipse>()
                        .FirstOrDefault(e => ReferenceEquals(e.DataContext, beta));
                    Assert.IsNotNull(statusDot, "工程行应渲染绑定 BuildStatus 的状态点。");
                    AssertBrushColor(statusDot!.Fill, "#6B7280", "Idle 状态点应是默认灰色。");
                    beta.BuildStatus = BuildStatus.Success;
                    window.UpdateLayout();
                    AssertBrushColor(statusDot!.Fill, "#16A34A",
                        "BuildStatus=Success 时状态点应变绿（模板 DataTrigger 生效）。");
                }
                finally
                {
                    vm.IsBuilding = false;
                    vm.IsGitRunning = false;
                    if (window?.IsLoaded == true) window.Close();
                    else vm.Dispose();
                }
            });
        });
    }

    // ── PipelineWindow：真实渲染 + 颜色绑定 ────────────────────────────────

    /// <summary>
    /// 编辑器真实渲染：工具箱条目（DataTemplate 的 Border.Background/Tag/Label）与
    /// 画布节点头部背景都来自节点类型元数据的 Color 绑定；运行期新增节点也应立刻按同一规则渲染。
    /// </summary>
    [TestMethod]
    public void PipelineEditor_ToolboxAndNodeHeaders_RenderColorsFromNodeTypeMetadata()
    {
        RunOnSta(() =>
        {
            var window = new PipelineWindow { ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();

                var vm = (PipelineWindowViewModel)window.DataContext;
                Assert.IsTrue(vm.Canvas.ToolboxItems.Count > 0, "默认插件宿主应至少注册一个节点类型。");

                var toolbox = Descendants(window).OfType<ItemsControl>()
                    .FirstOrDefault(ic => ReferenceEquals(ic.ItemsSource, vm.Canvas.ToolboxItems));
                Assert.IsNotNull(toolbox, "左侧工具箱 ItemsControl 应绑定 Canvas.ToolboxItems。");
                Assert.AreEqual(vm.Canvas.ToolboxItems.Count, toolbox!.Items.Count,
                    "工具箱渲染项数应与节点目录一致（目录驱动，不是硬编码）。");

                var msToolboxItem = vm.Canvas.ToolboxItems.First(t => t.Kind == PipelineNodeKind.MSBuild);
                var msPresenter = RequireItemContainer<ContentPresenter>(toolbox, msToolboxItem,
                    "MSBuild 工具箱条目应生成 ContentPresenter");
                var msBorder = Descendants(msPresenter).OfType<Border>()
                    .FirstOrDefault(b => ReferenceEquals(b.DataContext, msToolboxItem));
                Assert.IsNotNull(msBorder, "工具箱 DataTemplate 应渲染出条目 Border。");
                Assert.AreEqual(msToolboxItem.Kind, (PipelineNodeKind)msBorder!.Tag,
                    "Border.Tag 应绑定 Kind——点击/拖拽加节点时据此判断类型。");
                AssertBrushColor(msBorder.Background, msToolboxItem.Background,
                    "工具箱背景应绑定 INodeType.Color 向白色混合后的浅色，而不是固定灰。");
                Assert.AreEqual(msToolboxItem.Label,
                    Descendants(msBorder).OfType<TextBlock>().First().Text,
                    "工具箱条目文本应绑定节点类型的 DisplayName。");

                var nodesControl = window.CanvasView.NodesControl;
                Assert.AreSame(vm.Canvas.Nodes, nodesControl.ItemsSource,
                    "画布 ItemsControl 应绑定 Canvas.Nodes。");

                // 生产构造是空画布（addDemoNodes 默认 false）：显式建一个 MSBuild 节点，
                // 验证节点头部颜色仍来自节点类型元数据（不依赖已删除的示例节点默认值）。
                var buildNode = vm.Canvas.AddNode(PipelineNodeKind.MSBuild, 100, 80);
                window.UpdateLayout();
                Assert.AreEqual(msToolboxItem.Color, buildNode.Color,
                    "画布节点颜色应来自节点类型元数据，与工具箱同源。");

                var buildPresenter = RequireItemContainer<ContentPresenter>(nodesControl, buildNode,
                    "MSBuild 节点应生成 ContentPresenter");
                var header = Descendants(buildPresenter).OfType<Border>()
                    .FirstOrDefault(b => b.Background is SolidColorBrush brush
                                         && brush.Color == ParseColor(buildNode.Color));
                Assert.IsNotNull(header, "节点头部 Border 的背景应绑定节点 Color（否则节点类型无法一眼区分）。");
                Assert.AreEqual(buildNode.DisplayName,
                    Descendants(header!).OfType<TextBlock>().First().Text,
                    "节点头部文本应绑定 DisplayName。");

                // 运行期新增节点走同一条绑定路径（不是只在初始化时染一次色）。
                var added = vm.Canvas.AddNode(PipelineNodeKind.Script, 640, 320);
                window.UpdateLayout();
                var addedPresenter = RequireItemContainer<ContentPresenter>(nodesControl, added,
                    "运行期新增的 Script 节点应生成 ContentPresenter");
                var addedHeader = Descendants(addedPresenter).OfType<Border>()
                    .FirstOrDefault(b => b.Background is SolidColorBrush brush
                                         && brush.Color == ParseColor(added.Color));
                Assert.IsNotNull(addedHeader, "新增节点应立即按自己的类型颜色渲染头部。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    /// <summary>
    /// 编辑器工具栏：Run/Selected/Stop 的 CanExecute 随 IsExecuting 联动（防并发重入），
    /// 且 StatusText 状态行真的绑定到界面。
    /// </summary>
    [TestMethod]
    public void PipelineEditor_RunAndStopCommands_FollowExecutionState()
    {
        RunOnSta(() =>
        {
            var window = new PipelineWindow { ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();

                var vm = (PipelineWindowViewModel)window.DataContext;
                var buttons = Descendants(window).OfType<Button>().ToList();
                Assert.IsTrue(buttons.Any(b => ReferenceEquals(b.Command, vm.ExecuteCommand)),
                    "工具栏 Run Pipeline 按钮应绑定 ExecuteCommand。");
                Assert.IsTrue(buttons.Any(b => ReferenceEquals(b.Command, vm.StopCommand)),
                    "工具栏 Stop 按钮应绑定 StopCommand。");

                Assert.IsTrue(vm.ExecuteCommand.CanExecute(null), "空闲时 Run 应可用。");
                Assert.IsTrue(vm.RunSelectedCommand.CanExecute(null), "空闲时 Run Selected 应可用。");
                Assert.IsFalse(vm.StopCommand.CanExecute(null), "未运行时 Stop 应禁用。");

                vm.IsExecuting = true;
                Assert.IsFalse(vm.ExecuteCommand.CanExecute(null),
                    "执行中 Run 必须禁用——否则连点会并发跑同一条流水线。");
                Assert.IsFalse(vm.RunSelectedCommand.CanExecute(null), "执行中 Run Selected 也必须禁用。");
                Assert.IsTrue(vm.StopCommand.CanExecute(null), "执行中 Stop 应可用。");

                vm.StatusText = "Running...";
                window.UpdateLayout();
                Assert.IsTrue(Descendants(window).OfType<TextBlock>().Any(t => t.Text == "Running..."),
                    "工具栏状态文本应绑定 StatusText（用户需要看到当前执行状态）。");

                vm.IsExecuting = false;
                Assert.IsTrue(vm.ExecuteCommand.CanExecute(null), "执行结束后 Run 应恢复可用。");
                Assert.IsFalse(vm.StopCommand.CanExecute(null), "执行结束后 Stop 应重新禁用。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    /// <summary>
    /// 画布 Delete 快捷键（code-behind）：删除选中节点并同步清掉与之相连的边。
    /// 真实按键经 PreviewKeyDown 派发到 PipelineCanvasView，不需要 UI 自动化 / 物理键盘。
    /// </summary>
    [TestMethod]
    public void PipelineEditor_DeleteKey_RemovesSelectedNodeAndItsEdges()
    {
        RunOnSta(() =>
        {
            var window = new PipelineWindow { ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();

                var vm = (PipelineWindowViewModel)window.DataContext;

                // 生产构造是空画布（addDemoNodes 默认 false）：显式建两个节点并连线，
                // 保留「删节点时连带清边」的原断言意图。
                var buildNode = vm.Canvas.AddNode(PipelineNodeKind.MSBuild, 100, 80);
                var scriptNode = vm.Canvas.AddNode(PipelineNodeKind.Script, 320, 160);
                vm.Canvas.Connect(buildNode.Id, scriptNode.Id);
                window.UpdateLayout();
                Assert.IsTrue(vm.Canvas.Edges.Any(e => e.SourceNodeId == buildNode.Id),
                    "前置条件：两个节点之间应已有连线，才能验证删节点时清边。");

                vm.Canvas.SelectedNode = buildNode;
                window.UpdateLayout();

                var source = PresentationSource.FromVisual(window);
                Assert.IsNotNull(source,
                    "窗口 Show 之后应存在 PresentationSource（无桌面会话的宿主无法做按键派发）。");

                var key = new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, Key.Delete)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                };
                window.CanvasView.RaiseEvent(key);

                Assert.IsTrue(key.Handled, "Delete 应被画布的 PreviewKeyDown 处理器消费。");
                Assert.IsFalse(vm.Canvas.Nodes.Contains(buildNode), "Delete 应删除当前选中节点。");
                Assert.IsFalse(vm.Canvas.Edges.Any(e =>
                        e.SourceNodeId == buildNode.Id || e.TargetNodeId == buildNode.Id),
                    "删除节点时应连带删除它相关的连线，不能留下悬空边。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    // ── ProjectManagerWindow：General / Dependencies ───────────────────────

    /// <summary>
    /// 项目管理器：左侧列表选中切换驱动 General 标签页的 DataTemplate（名称/类型徽标/构建配置显隐），
    /// Dependencies 标签页的 → / ← 按钮随选择状态启用，并能在纯内存中完成增删依赖。
    /// </summary>
    [TestMethod]
    public void ProjectManagerWindow_GeneralTemplateFollowsSelection_AndDependencyCommandsTrackState()
    {
        WithTempRoots((root, _) =>
        {
            var alphaDir = Path.Combine(root, "Alpha");
            Directory.CreateDirectory(alphaDir);
            var alphaFile = Path.Combine(alphaDir, "Alpha.csproj");
            File.WriteAllText(alphaFile, "<Project />");
            var betaDir = Path.Combine(root, "BetaRepo");
            Directory.CreateDirectory(betaDir);

            RunOnSta(() =>
            {
                var alpha = new ProjectItem { Name = "Alpha", FilePath = alphaFile };
                var beta = new ProjectItem { Name = "Beta", FilePath = betaDir };
                var vm = new ProjectManagerViewModel([alpha, beta]);
                var window = new ProjectManagerWindow { DataContext = vm, ShowActivated = false };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    Assert.AreEqual(2, vm.Projects.Count, "两个工程都应出现在管理器的 Project 列表里。");
                    Assert.AreSame(vm.Projects[0], vm.SelectedProject, "默认选中第一个工程。");

                    var alphaNameBox = Descendants(window).OfType<TextBox>()
                        .FirstOrDefault(t => ReferenceEquals(t.DataContext, vm.Projects[0]) && t.Text == "Alpha");
                    Assert.IsNotNull(alphaNameBox,
                        "General 标签页 DataTemplate 应渲染绑定 SelectedProject.Name 的只读文本框。");
                    Assert.IsTrue(Descendants(window).OfType<TextBlock>()
                            .Any(t => t.Text.Contains("构建工程")),
                        "可构建工程应显示『构建工程』类型徽标（GitOnly=False 触发器）。");

                    // 切到 GitOnly 工程：类型徽标/构建配置显隐都应跟着 SelectedProject 变。
                    vm.SelectedProject = vm.Projects[1];
                    window.UpdateLayout();
                    Assert.IsTrue(Descendants(window).OfType<TextBlock>()
                            .Any(t => t.Text.Contains("Git 仓库")),
                        "GitOnly 工程应显示仓库类型徽标。");

                    var buildConfigPanel = Descendants(window).OfType<StackPanel>()
                        .FirstOrDefault(sp => sp.Children.OfType<TextBlock>()
                            .Any(tb => tb.Text == "构建配置："));
                    Assert.IsNotNull(buildConfigPanel, "General 模板里应有『构建配置』区块。");
                    Assert.AreEqual(Visibility.Collapsed, buildConfigPanel!.Visibility,
                        "GitOnly 工程没有编译配置，该区块必须折叠。");

                    // Dependencies 标签页：按钮可用性由“是否选中可用项/已依赖项”决定。
                    var tabs = Descendants(window).OfType<TabControl>().First();
                    tabs.SelectedIndex = 1;
                    window.UpdateLayout();

                    var addDependencyButton = Descendants(window).OfType<Button>()
                        .FirstOrDefault(b => ReferenceEquals(b.Command, vm.AddDependencyCommand));
                    Assert.IsNotNull(addDependencyButton, "Dependencies 标签页应有绑定 AddDependencyCommand 的按钮。");
                    Assert.IsFalse(vm.AddDependencyCommand.CanExecute(null),
                        "未选中可用工程时不应能添加依赖。");

                    vm.SelectedAvailable = "Alpha";
                    Assert.IsTrue(vm.AddDependencyCommand.CanExecute(null),
                        "选中可用工程后应能添加依赖。");
                    vm.AddDependencyCommand.Execute(null);
                    window.UpdateLayout();

                    Assert.IsTrue(vm.Projects[1].Dependencies.Contains("Alpha"),
                        "点击 → 应把 Alpha 加为 Beta 的依赖（纯内存操作，不弹对话框）。");
                    Assert.IsFalse(vm.AddDependencyCommand.CanExecute(null),
                        "已添加后 SelectedAvailable 被清空，命令应重新禁用。");

                    var dependencyList = Descendants(window).OfType<ListBox>()
                        .FirstOrDefault(lb => ReferenceEquals(lb.ItemsSource, vm.Projects[1].Dependencies));
                    Assert.IsNotNull(dependencyList, "『Depends On』列表应绑定 SelectedProject.Dependencies。");
                    Assert.AreEqual(1, dependencyList!.Items.Count, "依赖列表应同步渲染新增的依赖。");

                    vm.SelectedDependent = "Alpha";
                    Assert.IsTrue(vm.RemoveDependencyCommand.CanExecute(null),
                        "选中已依赖项后 ← 应可用。");
                    vm.RemoveDependencyCommand.Execute(null);
                    Assert.AreEqual(0, vm.Projects[1].Dependencies.Count, "← 应移除选中的依赖。");
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                }
            });
        });
    }

    // ── ProjectManagerWindow：Scripts / Version ────────────────────────────

    /// <summary>
    /// Scripts 标签页：+ Add / − Remove 按钮绑定与 CanExecute 联动，增删脚本是纯内存操作；
    /// Version 标签页：无模板时渲染空编辑器（当前实现没有单独的占位文案），
    /// 在编辑框中输入会写回 ViewModel 并置上「已修改」脏标记（关闭时据此决定是否写盘）。
    /// </summary>
    [TestMethod]
    public void ProjectManagerWindow_ScriptsCommandsWork_AndVersionTabBindsEmptyTemplateAndDirtyFlag()
    {
        WithTempRoots((root, _) =>
        {
            var repoDir = Path.Combine(root, "Repo");
            Directory.CreateDirectory(repoDir);
            var projectFile = Path.Combine(repoDir, "App.csproj");
            File.WriteAllText(projectFile, "<Project />");

            RunOnSta(() =>
            {
                var project = new ProjectItem { Name = "App", FilePath = projectFile };
                var vm = new ProjectManagerViewModel([project]);
                var window = new ProjectManagerWindow { DataContext = vm, ShowActivated = false };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    var item = vm.Projects[0];
                    var tabs = Descendants(window).OfType<TabControl>().First();

                    tabs.SelectedIndex = 2;   // Scripts
                    window.UpdateLayout();

                    var addScriptButton = Descendants(window).OfType<Button>()
                        .FirstOrDefault(b => ReferenceEquals(b.Command, item.AddScriptCommand));
                    Assert.IsNotNull(addScriptButton, "Scripts 标签页应有绑定 AddScriptCommand 的 + Add 按钮。");
                    Assert.IsTrue(item.AddScriptCommand.CanExecute(null),
                        "+ Add 没有前置条件，应随时可用。");
                    Assert.IsFalse(item.RemoveScriptCommand.CanExecute(null),
                        "没有选中脚本时 − Remove 应禁用。");

                    item.AddScriptCommand.Execute(null);
                    window.UpdateLayout();
                    Assert.AreEqual(1, item.Scripts.Count, "+ Add 应新增一条脚本条目。");
                    Assert.IsTrue(item.RemoveScriptCommand.CanExecute(null),
                        "新增后会自动选中该脚本，− Remove 应可用。");

                    var scriptsList = Descendants(window).OfType<ListBox>()
                        .FirstOrDefault(lb => ReferenceEquals(lb.ItemsSource, item.Scripts));
                    Assert.IsNotNull(scriptsList, "脚本列表应绑定 SelectedProject.Scripts。");
                    Assert.AreEqual(1, scriptsList!.Items.Count, "脚本列表应同步渲染新增条目。");

                    item.RemoveScriptCommand.Execute(null);
                    window.UpdateLayout();
                    Assert.AreEqual(0, item.Scripts.Count, "− Remove 应删除当前选中的脚本。");
                    Assert.AreEqual(0, scriptsList.Items.Count, "脚本列表应同步移除。");

                    tabs.SelectedIndex = 3;   // Version
                    window.UpdateLayout();

                    var templatePathBox = Descendants(window).OfType<TextBox>()
                        .FirstOrDefault(t => BindingOperations.GetBinding(t, TextBox.TextProperty)?.Path?.Path
                            == nameof(ProjectManagerItemViewModel.TemplateFilePath));
                    Assert.IsNotNull(templatePathBox,
                        "Version 标签页应渲染绑定 TemplateFilePath 的文本框。");
                    Assert.AreEqual("CI/version.h.j2", templatePathBox!.Text,
                        "没有 profile 时使用默认模板路径 CI/version.h.j2（TemplateProfile 的默认值）。");

                    var templateContentBox = Descendants(window).OfType<TextBox>()
                        .FirstOrDefault(t => BindingOperations.GetBinding(t, TextBox.TextProperty)?.Path?.Path
                            == nameof(ProjectManagerItemViewModel.TemplateContent));
                    Assert.IsNotNull(templateContentBox,
                        "Version 标签页应渲染模板内容编辑器（无模板时是空编辑器，当前实现没有独立占位控件）。");
                    Assert.AreEqual(string.Empty, templateContentBox!.Text,
                        "没有模板文件时编辑器内容应为空，而不是凭空生成的默认文本。");
                    Assert.IsFalse(item.HasTemplateEdits,
                        "刚打开时不应被标记为「已修改」，否则点 OK 会把空内容当成用户编辑写盘。");

                    templateContentBox.Text = "{{ version }}";
                    templateContentBox.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                    window.UpdateLayout();

                    Assert.AreEqual("{{ version }}", item.TemplateContent,
                        "在编辑框中输入应通过绑定写回 ViewModel。");
                    Assert.IsTrue(item.HasTemplateEdits,
                        "编辑模板内容应把脏标记置位——关闭对话框时据此决定是否保存。");
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                }
            });
        });
    }

    // ── RunHistoryWindow：空 / 非空两种渲染 ────────────────────────────────

    /// <summary>
    /// 空历史：Entries 为空时显示引导文案（DataTrigger 控制 Visibility），列表 0 行。
    /// </summary>
    [TestMethod]
    public void RunHistoryWindow_EmptyHistory_ShowsEmptyStateAndNoRows()
    {
        WithTempRoots((root, _) => RunOnSta(() =>
        {
            var historyPath = Path.Combine(root, "run-history.json");
            var window = new RunHistoryWindow(new RunHistoryService(historyPath))
            {
                ShowActivated = false
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                var vm = (RunHistoryViewModel)window.DataContext;
                Assert.AreEqual(0, vm.Entries.Count, "历史文件不存在时 Entries 应为空。");

                var emptyState = Descendants(window).OfType<TextBlock>()
                    .FirstOrDefault(t => t.Text.StartsWith("暂无运行历史", StringComparison.Ordinal));
                Assert.IsNotNull(emptyState, "空历史应渲染引导文案。");
                Assert.AreEqual(Visibility.Visible, emptyState!.Visibility,
                    "Entries.Count=0 时空状态文案应可见（DataTrigger 生效）。");

                var list = Descendants(window).OfType<ListView>()
                    .FirstOrDefault(lv => ReferenceEquals(lv.ItemsSource, vm.Entries));
                Assert.IsNotNull(list, "历史列表应绑定 ViewModel.Entries。");
                Assert.AreEqual(0, list!.Items.Count, "空历史时列表应为 0 行。");
                Assert.AreEqual("运行历史", window.Title, "未注入标题时使用 XAML 里的默认标题。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        }));
    }

    /// <summary>
    /// 有历史：窗口从真实 <see cref="RunHistoryService"/> 读回条目并渲染行数，
    /// 同时空状态文案收起、表头计数绑定跟上。
    /// </summary>
    [TestMethod]
    public void RunHistoryWindow_WithEntries_RendersRowsAndHidesEmptyState()
    {
        WithTempRoots((root, _) =>
        {
            var historyPath = Path.Combine(root, "run-history.json");
            var seed = new RunHistoryService(historyPath);
            seed.Append(new RunHistoryEntry
            {
                Operation = "Build",
                StartedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                Elapsed = "00:00:12",
                Status = "Success",
                ProjectNames = ["Alpha", "Beta"]
            });
            seed.Append(new RunHistoryEntry
            {
                Operation = "Git Pull",
                StartedAt = new DateTime(2026, 1, 3, 4, 5, 6, DateTimeKind.Utc),
                Elapsed = "00:00:03",
                Status = "Failed",
                ProjectNames = ["Gamma"]
            });
            seed.Flush();

            RunOnSta(() =>
            {
                var window = new RunHistoryWindow(new RunHistoryService(historyPath))
                {
                    ShowActivated = false
                };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    var vm = (RunHistoryViewModel)window.DataContext;
                    Assert.AreEqual(2, vm.Entries.Count, "窗口应从磁盘读回 2 条历史记录。");
                    Assert.AreEqual("Git Pull", vm.Entries[0].Operation,
                        "最新记录应排在最前（Append 用 Insert(0, …)，所以后追加的 Git Pull 在第 0 行）。");

                    var emptyState = Descendants(window).OfType<TextBlock>()
                        .FirstOrDefault(t => t.Text.StartsWith("暂无运行历史", StringComparison.Ordinal));
                    Assert.IsNotNull(emptyState, "空状态文案应始终存在于模板里（靠触发器切换可见性）。");
                    Assert.AreEqual(Visibility.Collapsed, emptyState!.Visibility,
                        "有历史时空状态文案应收起。");

                    var list = Descendants(window).OfType<ListView>()
                        .FirstOrDefault(lv => ReferenceEquals(lv.ItemsSource, vm.Entries));
                    Assert.IsNotNull(list, "历史列表应绑定 ViewModel.Entries。");
                    Assert.AreEqual(2, list!.Items.Count, "ListView 应渲染 2 行历史记录。");

                    Assert.IsTrue(Descendants(window).OfType<TextBlock>()
                            .Any(t => t.Text == "（2 条记录）"),
                        "表头计数应通过 Entries.Count 绑定显示为 （2 条记录）。");
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                }
            });
        });
    }

    // ── AboutWindow：插件列表模板 ──────────────────────────────────────────

    /// <summary>
    /// 每个插件渲染一行：模板同时绑定 DisplayName 与 Id。
    /// （Version 行已由冒烟测试覆盖，这里专注多插件的 DataTemplate 渲染。）
    /// </summary>
    [TestMethod]
    public void AboutWindow_RendersOneRowPerPluginWithDisplayNameAndId()
    {
        RunOnSta(() =>
        {
            var plugins = new IPlugin[]
            {
                new TestExternalPlugin(),
                new SecondTestPlugin()
            };
            var window = new AboutWindow(plugins) { ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.AreEqual(2, window.PluginList.Items.Count,
                    "传入 2 个插件时应渲染 2 行。");

                foreach (var plugin in plugins)
                {
                    var presenter = RequireItemContainer<ContentPresenter>(window.PluginList, plugin,
                        $"插件 {plugin.Id} 应生成 ContentPresenter");
                    var texts = Descendants(presenter).OfType<TextBlock>()
                        .Select(t => t.Text)
                        .ToList();
                    CollectionAssert.Contains(texts, plugin.DisplayName,
                        $"插件行应显示 DisplayName（{plugin.DisplayName}）。");
                    CollectionAssert.Contains(texts, plugin.Id,
                        $"插件行应显示 Id（{plugin.Id}），便于排查加载的是哪个 DLL。");
                }
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }
}

/// <summary>第二个最小插件：用于验证 AboutWindow 的多行渲染（不注册任何节点类型）。</summary>
internal sealed class SecondTestPlugin : IPlugin
{
    public string Id => "RepoForge.Tests.Second";
    public string DisplayName => "Second Plugin";

    public void Activate(IPluginRegistry registry)
    {
        // 只用于 About 列表渲染，不需要注册节点类型。
    }
}
