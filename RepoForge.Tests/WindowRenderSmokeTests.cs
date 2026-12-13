using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.Models;
using RepoForge.Plugins;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;

namespace RepoForge.Tests;

/// <summary>
/// 窗口级「真实渲染」冒烟测试：在独立 STA 线程上构造、Show 并布局每个窗口，
/// 让 BAML、资源（尤其是打包 URI 图标）、DataTemplate 与绑定在运行期真正解析一次。
/// <para>
/// 背景：<c>Icon="/Assets/AppIcon.ico"</c> 这种「相对入口程序集」的写法曾让窗口在测试宿主
/// （非入口程序集）下抛 <c>XamlParseException</c>，而这类回归只有真的打开窗口才会暴露。
/// 本文件的用例只做「构造 + 渲染 + 关闭」，不点击任何按钮、不调用任何命令，
/// 因此不会触发 MessageBox / 文件对话框。
/// </para>
/// <para>
/// 这 6 个窗口的构造函数都不依赖 <see cref="Application.Current"/>（已逐个读代码确认），
/// 只需要一个 STA 线程与 WPF 的 Dispatcher，故无需创建 Application。
/// 每个需要落盘依赖的用例都使用 <c>%TEMP%\repoforge-tests\&lt;guid&gt;</c> 独立目录，
/// 不触碰真实用户数据。
/// </para>
/// </summary>
[TestClass]
public class WindowRenderSmokeTests
{
    private const int DefaultTimeoutSeconds = 30;

    // ── STA 线程 ────────────────────────────────────────────────────────────

    /// <summary>
    /// 在独立 STA 线程上执行窗口操作（WPF 控件必须 STA），并回抛断言/渲染异常。
    /// Join 超时用于捕获 XAML 死循环 / UI 线程阻塞；异常先被捕获再在测试线程上重抛，
    /// 避免 STA 线程直接吞掉失败。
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
            $"窗口渲染未在 {timeoutSeconds}s 内完成——疑似 BAML 加载死循环或 UI 线程被阻塞。");
        Assert.IsNull(error, error?.ToString());
    }

    // ── 临时目录 ────────────────────────────────────────────────────────────

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDirectory(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 清理尽力而为：临时目录残留不应遮住测试本身的结论，系统会回收。 */ }
    }

    // ── 可视化树 ────────────────────────────────────────────────────────────

    /// <summary>深度优先枚举可视化树中的子元素（用于定位没有 x:Name 的列表控件）。</summary>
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

    // ── 用例 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// AboutWindow：XAML 使用 <c>pack://application:,,,/RepoForge;component/Assets/AppIcon.ico</c>，
    /// 且模板里还嵌了相对 URI 的 <c>Image Source="/Assets/AppIcon.ico"</c>。
    /// 在非入口程序集（测试宿主）里打开窗口，是这类资源回归最快变红的路径。
    /// </summary>
    [TestMethod]
    public void AboutWindow_RendersVersionAndPluginListFromXaml()
    {
        RunOnSta(() =>
        {
            var plugins = new IPlugin[] { new TestExternalPlugin() };
            var window = new AboutWindow(plugins);
            try
            {
                window.ShowActivated = false;
                window.Show();
                window.UpdateLayout();

                Assert.IsNotNull(window.Icon,
                    "AboutWindow 的 pack URI 图标应加载成功；失败时真实运行会在打开窗口时抛 XamlParseException。");
                Assert.AreEqual("About RepoForge", window.Title,
                    "窗口标题应来自 XAML；XAML 解析失败时根本走不到这一步。");

                // 版本行由构造函数读取程序集版本特性后写入：能读到数字说明该分支真的执行了。
                StringAssert.StartsWith(window.VersionText.Text, "Version ",
                    "版本行应以 'Version ' 开头——说明程序集版本特性读取分支执行了。");
                Assert.IsTrue(window.VersionText.Text.Any(char.IsDigit),
                    $"版本行里应含数字，实际为 '{window.VersionText.Text}'；只有 '—' 表示读版本失败。");

                // 插件列表通过 ItemsSource 绑定到构造参数，证明 ItemsControl 模板可用。
                Assert.AreEqual(1, window.PluginList.Items.Count,
                    "传入 1 个插件时，AboutWindow 的插件列表应渲染 1 项。");
                Assert.AreSame(plugins[0], window.PluginList.Items[0],
                    "插件列表项应是构造时传入的同一个 IPlugin 实例。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    /// <summary>
    /// RunHistoryWindow：与 AboutWindow 共用同一套 pack URI 图标，并新增
    /// GridView + 状态模板。这里先用真实 <see cref="RunHistoryService"/> 写一条临时记录，
    /// 再让窗口从磁盘读回并渲染，覆盖「图标 + DataTemplate + Entries 绑定」。
    /// </summary>
    [TestMethod]
    public void RunHistoryWindow_RendersEntriesLoadedFromTempFile()
    {
        var dir = NewTempDir();
        var historyPath = Path.Combine(dir, "run-history.json");
        try
        {
            // 先写一条真实历史记录。Flush 保证确定性落盘，窗口随后用新实例从磁盘读。
            var seed = new RunHistoryService(historyPath);
            seed.Append(new RunHistoryEntry
            {
                Operation = "Build",
                StartedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                Elapsed = "00:00:02",
                Status = "Success",
                ProjectNames = ["Demo"]
            });
            seed.Flush();

            RunOnSta(() =>
            {
                var window = new RunHistoryWindow(new RunHistoryService(historyPath));
                try
                {
                    window.ShowActivated = false;
                    window.Show();
                    window.UpdateLayout();

                    Assert.IsNotNull(window.Icon,
                        "RunHistoryWindow 的 pack URI 图标应加载成功；失败时真实运行会抛 XamlParseException。");
                    Assert.AreEqual("Run History", window.Title, "窗口标题应来自 XAML。");

                    var vm = window.DataContext as RunHistoryViewModel;
                    Assert.IsNotNull(vm, "RunHistoryWindow 的 DataContext 应是 RunHistoryViewModel。");
                    Assert.AreEqual(1, vm!.Entries.Count,
                        "临时历史文件里有 1 条记录，窗口加载后 Entries 应为 1。");
                    Assert.AreEqual("Build", vm.Entries[0].Operation,
                        "读回的历史条目应是写入的那条 Build 记录。");

                    // 找到真正绑定 Entries 的 ListView，证明 GridView/状态模板没有在布局时炸掉。
                    var listView = Descendants(window).OfType<ListView>()
                        .FirstOrDefault(lv => ReferenceEquals(lv.ItemsSource, vm.Entries));
                    Assert.IsNotNull(listView,
                        "窗口里应有绑定 Entries 的 ListView（GridView 列模板应能正常实例化）。");
                    Assert.AreEqual(1, listView!.Items.Count,
                        "ListView 的实际项数应与 ViewModel 的 Entries 一致（说明绑定生效）。");
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                }
            });
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// ProjectManagerWindow：构造函数无参，DataContext 由调用方注入（生产代码同样如此）。
    /// 用 1 个 FilePath 指向临时目录的 <see cref="ProjectItem"/> 构造
    /// <see cref="ProjectManagerViewModel"/>，可同时覆盖左侧项目列表与 General 标签页的
    /// <c>DataTemplate DataType="{x:Type vm:ProjectManagerItemViewModel}"</c>。
    /// </summary>
    [TestMethod]
    public void ProjectManagerWindow_RendersProjectListAndGeneralTabTemplate()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var project = new ProjectItem { Name = "Demo", FilePath = dir };
                var vm = new ProjectManagerViewModel(new[] { project });
                var window = new ProjectManagerWindow { DataContext = vm };
                try
                {
                    window.ShowActivated = false;
                    window.Show();
                    window.UpdateLayout();

                    Assert.AreEqual("Project Manager", window.Title, "窗口标题应来自 XAML。");
                    Assert.AreEqual(1, vm.Projects.Count,
                        "注入 1 个 ProjectItem 后，ViewModel 的 Projects 应为 1 项。");

                    // 左侧 ListBox 没有 x:Name：按 ItemsSource 引用相等定位，避免误抓依赖列表。
                    var projectList = Descendants(window).OfType<ListBox>()
                        .FirstOrDefault(lb => ReferenceEquals(lb.ItemsSource, vm.Projects));
                    Assert.IsNotNull(projectList,
                        "窗口左侧应有一个绑定到 Projects 的 ListBox。");
                    Assert.AreEqual(1, projectList!.Items.Count,
                        "项目列表应渲染出 1 个项目（ItemsSource 绑定生效）。");
                    Assert.AreSame(vm.Projects[0], projectList.SelectedItem,
                        "ListBox.SelectedItem 应绑定到 ViewModel 的 SelectedProject。");

                    // General 标签页默认选中；DataTemplate 会为 SelectedProject 生成只读 Name 文本框。
                    var nameBox = Descendants(window).OfType<TextBox>()
                        .FirstOrDefault(t => t.Text == "Demo");
                    Assert.IsNotNull(nameBox,
                        "General 标签页应通过 DataTemplate 渲染出绑定 SelectedProject.Name 的文本框（内容为 Demo）。");
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                }
            });
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// ProjectDetailWindow：构造无参，DataContext 由调用方注入。窗口的 Title 直接绑定
    /// <c>Name</c>，三个输出 ListBox 各自绑定 ProjectItem 的输出集合；这里往 Build 输出里
    /// 放 1 行，验证标题与输出项绑定都能在真实布局中成立。
    /// </summary>
    [TestMethod]
    public void ProjectDetailWindow_RendersHeaderAndBuildOutputBinding()
    {
        var dir = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var project = new ProjectItem { Name = "DemoDetail", FilePath = dir };
                project.BuildOutputLines.Add(new OutputLine("Build started.", OutputLineType.Heading));

                var vm = new ProjectDetailViewModel(project);
                var window = new ProjectDetailWindow { DataContext = vm };
                try
                {
                    window.ShowActivated = false;
                    window.Show();
                    window.UpdateLayout();

                    StringAssert.Contains(window.Title, "DemoDetail",
                        "Title 应通过 {Binding Name} 带上项目名，说明 DataContext 在加载时已生效。");
                    StringAssert.Contains(window.Title, "RepoForge Detail",
                        "Title 的 StringFormat 应保留 'RepoForge Detail' 后缀。");

                    // BuildOutputList 绑定到 Project.BuildOutputLines；项数一致说明 ItemsSource 生效。
                    Assert.AreEqual(1, window.BuildOutputList.Items.Count,
                        "Build 输出 ListBox 应渲染出 1 行输出（ItemsSource 绑定生效）。");
                    Assert.AreSame(project.BuildOutputLines[0], window.BuildOutputList.Items[0],
                        "输出列表项应是 ProjectItem 里的同一个 OutputLine 实例。");
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                }
            });
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// OperationConfirmWindow：构造函数接收 <see cref="OperationConfirmArgs"/>，把标题、说明、
    /// 列头与行数据分别写进控件。默认不提供第三列时必须把第三列收起。
    /// </summary>
    [TestMethod]
    public void OperationConfirmWindow_RendersSummaryHeadersAndRows()
    {
        RunOnSta(() =>
        {
            var args = new OperationConfirmArgs(
                Title: "Confirm Build",
                Description: "The following projects will be built.",
                Col1Header: "Project",
                Col2Header: "Action",
                Rows: new[] { new OperationConfirmRow("Demo", "Build") });

            var window = new OperationConfirmWindow(args);
            try
            {
                window.ShowActivated = false;
                window.Show();
                window.UpdateLayout();

                Assert.AreEqual("Confirm Build", window.Title,
                    "窗口标题应来自 OperationConfirmArgs.Title。");
                Assert.AreEqual(args.Description, window.DescriptionText.Text,
                    "摘要文本应来自 OperationConfirmArgs.Description（非空且原样写入）。");
                Assert.AreEqual("Project", window.Col1HeaderText.Text,
                    "第一列列头应来自 OperationConfirmArgs.Col1Header。");
                Assert.AreEqual(1, window.ItemsList.Items.Count,
                    "传入 1 行数据时，ItemsControl 应渲染 1 行。");
                Assert.AreEqual(Visibility.Collapsed, window.Col3HeaderText.Visibility,
                    "未提供 Col3Header 时第三列应隐藏（代码里靠 Visibility.Collapsed 实现）。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    /// <summary>
    /// ApplyConfirmWindow：构造函数接收 items + operations，分别写入列表与操作摘要。
    /// 用最小数据（1 个仓库、2 个操作）验证文案拼接与 ItemsControl 模板可渲染。
    /// </summary>
    [TestMethod]
    public void ApplyConfirmWindow_RendersOperationsAndRepositoryRows()
    {
        RunOnSta(() =>
        {
            var items = new[] { new RepoApplyRow("RepoA", "v1.2.3") };
            var operations = new[] { "tag", "push" };

            var window = new ApplyConfirmWindow(items, operations);
            try
            {
                window.ShowActivated = false;
                window.Show();
                window.UpdateLayout();

                Assert.AreEqual("Confirm Apply", window.Title, "窗口标题应来自 XAML。");

                Assert.IsFalse(string.IsNullOrWhiteSpace(window.OpsText.Text),
                    "操作摘要文本不应为空（它由 operations 用 '  ·  ' 拼接）。");
                StringAssert.Contains(window.OpsText.Text, "tag",
                    "操作摘要里应包含 'tag'。");
                StringAssert.Contains(window.OpsText.Text, "push",
                    "操作摘要里应包含 'push'。");

                StringAssert.Contains(window.HintText.Text, "1 repository",
                    "1 个仓库时提示文案应使用单数 '1 repository'。");
                Assert.AreEqual(1, window.ItemsList.Items.Count,
                    "传入 1 个 RepoApplyRow 时，ItemsControl 应渲染 1 行（RepoName/TagName 模板可用）。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }
}
