using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace RepoForge.Tests;

/// <summary>
/// 公共状态样式回归：状态点 / 运行历史徽标只能有一份定义（Themes/Controls.xaml），
/// 三个窗口引用公共资源后仍必须按 BuildStatus / Status 显示原有颜色。
/// <para>
/// 与 <c>CoverageUiTests</c> 的分工：那边验证 MainWindow 模板触发器整体行为；
/// 这里专门守卫「去重后的公共样式」——资源键存在、窗口不再本地定义、
/// 真实渲染后颜色映射不变。
/// </para>
/// </summary>
[TestClass]
public class StatusStyleTests
{
    private const int DefaultTimeoutSeconds = 60;

    private static readonly (BuildStatus Status, string Hex, string Name)[] BuildStatusColors =
    [
        (BuildStatus.Idle, "#6B7280", "默认灰"),
        (BuildStatus.Pending, "#D97706", "警告橙"),
        (BuildStatus.Building, "#1976D2", "信息蓝"),
        (BuildStatus.Success, "#16A34A", "成功绿"),
        (BuildStatus.Failed, "#DC2626", "失败红"),
        (BuildStatus.Skipped, "#9C27B0", "跳过紫")
    ];

    // ── 基础设施 ────────────────────────────────────────────────────────────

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

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "RepoForge.slnx")))
            dir = dir.Parent;
        Assert.IsNotNull(dir, "找不到 RepoForge.slnx，无法定位仓库根目录。");
        return dir!.FullName;
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WithTempRoots(Action<string, string> body)
    {
        var root = NewTempDir();
        var legacy = NewTempDir();
        try { body(root, legacy); }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
            try { Directory.Delete(legacy, recursive: true); } catch { }
        }
    }

    private static void SeedProjects(WorkspaceInfo workspace, params ProjectEntry[] entries)
    {
        var saved = new ProjectConfigService(workspace.Directory)
            .Save(new ProjectConfig { Projects = [.. entries] });
        Assert.IsTrue(saved, "临时工作区的 projects.json 应能写入成功。");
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
            $"{because}：ItemContainerGenerator 未能为 {item} 生成 {typeof(T).Name} 容器。");
    }

    private static Color ParseColor(string hex)
        => ((SolidColorBrush)new BrushConverter().ConvertFromString(hex)!).Color;

    private static void AssertBrushColor(Brush? brush, string expectedHex, string because)
    {
        Assert.IsTrue(brush is SolidColorBrush,
            $"{because}（期望 {expectedHex}，实际画刷类型为 {brush?.GetType().Name ?? "null"}）");
        Assert.AreEqual(ParseColor(expectedHex), ((SolidColorBrush)brush!).Color, because);
    }

    // ── 公共资源键 ──────────────────────────────────────────────────────────

    /// <summary>
    /// 状态点 / 徽标样式和模板必须在公共控件层定义，且窗口级旧键已删除。
    /// </summary>
    [TestMethod]
    public void SharedStatusResources_LiveInControlsDictionary()
    {
        var controls = File.ReadAllText(
            Path.Combine(RepoRoot(), "RepoForge", "Themes", "Controls.xaml"));

        foreach (var key in new[]
                 {
                     "StatusDotStyle", "BuildStatusDotStyle",
                     "RunStatusBadgeStyle", "RunStatusTemplate"
                 })
            StringAssert.Contains(controls, $"x:Key=\"{key}\"",
                $"公共 Controls.xaml 缺少状态资源 {key}。");

        StringAssert.Contains(controls,
            "x:Key=\"BuildStatusDotStyle\" TargetType=\"Ellipse\" BasedOn=\"{StaticResource StatusDotStyle}\"",
            "BuildStatusDotStyle 应基于 StatusDotStyle，尺寸/基础色只维护一份。");
    }

    /// <summary>视图 XAML 只允许引用公共键，不允许再声明本地 StatusDot/StatusBadge/StatusTemplate。</summary>
    [TestMethod]
    public void Views_ReferenceSharedStatusResources_WithoutLocalDuplicates()
    {
        var root = RepoRoot();

        var main = File.ReadAllText(Path.Combine(root, "RepoForge", "MainWindow.xaml"));
        StringAssert.Contains(main, "Style=\"{StaticResource BuildStatusDotStyle}\"",
            "MainWindow 应引用公共 BuildStatusDotStyle。");
        Assert.IsFalse(main.Contains("x:Key=\"StatusDot\"", StringComparison.Ordinal),
            "MainWindow 不应再声明本地 StatusDot。");

        var detail = File.ReadAllText(Path.Combine(root, "RepoForge", "Views", "ProjectDetailWindow.xaml"));
        StringAssert.Contains(detail, "Style=\"{StaticResource BuildStatusDotStyle}\"",
            "ProjectDetailWindow 应引用公共 BuildStatusDotStyle。");
        Assert.IsFalse(detail.Contains("x:Key=\"StatusDot\"", StringComparison.Ordinal),
            "ProjectDetailWindow 不应再声明本地 StatusDot。");

        var history = File.ReadAllText(Path.Combine(root, "RepoForge", "Views", "RunHistoryWindow.xaml"));
        StringAssert.Contains(history, "{StaticResource RunStatusTemplate}",
            "RunHistoryWindow 应引用公共 RunStatusTemplate。");
        Assert.IsFalse(history.Contains("x:Key=\"StatusBadge\"", StringComparison.Ordinal),
            "RunHistoryWindow 不应再声明本地 StatusBadge。");
        Assert.IsFalse(history.Contains("x:Key=\"StatusTemplate\"", StringComparison.Ordinal),
            "RunHistoryWindow 不应再声明本地 StatusTemplate。");
    }

    // ── 窗口渲染 ────────────────────────────────────────────────────────────

    /// <summary>主窗口工程列表：公共状态点样式生效，六种 BuildStatus 仍映射到原颜色。</summary>
    [TestMethod]
    public void MainWindow_StatusDot_RendersSharedStyleAndBuildStatusColors()
    {
        WithTempRoots((root, legacy) => RunOnSta(() =>
        {
            var service = new WorkspaceService(root, legacy);
            var workspace = service.Create("默认工作区", WorkspaceService.DefaultWorkspaceId);

            var projectDir = Path.Combine(root, "StatusProject");
            Directory.CreateDirectory(projectDir);
            SeedProjects(workspace, new ProjectEntry { Name = "StatusProject", FilePath = projectDir });

            var vm = new MainViewModel(service);
            MainWindow? window = null;
            try
            {
                window = new MainWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                var project = vm.Projects.Single(p => p.Name == "StatusProject");
                var projectList = Descendants(window).OfType<ListView>()
                    .FirstOrDefault(lv => ReferenceEquals(lv.ItemsSource, vm.ProjectsView));
                Assert.IsNotNull(projectList, "左侧应有绑定 ProjectsView 的 ListView。");

                var container = RequireItemContainer<ListViewItem>(projectList!, project,
                    "项目行应生成列表项容器");
                var dot = Descendants(container).OfType<Ellipse>()
                    .FirstOrDefault(e => ReferenceEquals(e.DataContext, project));
                Assert.IsNotNull(dot, "工程行应渲染绑定 BuildStatus 的状态点。");

                var sharedStyle = (Style)window.FindResource("BuildStatusDotStyle");
                Assert.AreSame(sharedStyle, dot!.Style,
                    "工程行状态点必须使用公共 BuildStatusDotStyle，而不是窗口本地样式。");
                Assert.AreEqual(10d, dot.Width, "状态点宽度应来自公共样式。");
                Assert.AreEqual(10d, dot.Height, "状态点高度应来自公共样式。");
                Assert.AreEqual(new Thickness(4, 0, 2, 0), dot.Margin,
                    "状态点外边距应来自公共样式。");

                foreach (var (status, hex, name) in BuildStatusColors)
                {
                    project.BuildStatus = status;
                    window.UpdateLayout();
                    AssertBrushColor(dot.Fill, hex,
                        $"BuildStatus={status}（{name}）时状态点颜色应保持不变。");
                }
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

    /// <summary>工程详情窗口：同一公共状态点样式 + ProjectDetailViewModel.BuildStatus 颜色映射。</summary>
    [TestMethod]
    public void ProjectDetailWindow_StatusDot_RendersSharedStyleAndBuildStatusColors()
    {
        RunOnSta(() =>
        {
            var project = new ProjectItem
            {
                Name = "DetailProject",
                FilePath = Path.Combine(Path.GetTempPath(), "DetailProject.csproj")
            };
            var vm = new ProjectDetailViewModel(project);
            var window = new ProjectDetailWindow { DataContext = vm, ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();

                var dot = Descendants(window).OfType<Ellipse>()
                    .FirstOrDefault(e => ReferenceEquals(e.DataContext, vm));
                Assert.IsNotNull(dot, "详请页头部应渲染绑定 BuildStatus 的状态点。");

                var sharedStyle = (Style)window.FindResource("BuildStatusDotStyle");
                Assert.AreSame(sharedStyle, dot!.Style,
                    "详情页状态点必须使用公共 BuildStatusDotStyle。");

                foreach (var status in new[]
                         { BuildStatus.Idle, BuildStatus.Building, BuildStatus.Success,
                           BuildStatus.Failed, BuildStatus.Skipped })
                {
                    var expected = BuildStatusColors.Single(c => c.Status == status);
                    project.BuildStatus = status;
                    window.UpdateLayout();
                    AssertBrushColor(dot.Fill, expected.Hex,
                        $"详情页 BuildStatus={status} 时状态点颜色应保持不变。");
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>运行历史窗口：徽标模板/底色来自公共资源，四种 Status 仍映射到原语义色。</summary>
    [TestMethod]
    public void RunHistoryWindow_StatusBadge_RendersSharedTemplateAndStatusColors()
    {
        var dir = NewTempDir();
        try
        {
            var service = new RunHistoryService(Path.Combine(dir, "run-history.json"));
            var statuses = new (string Status, string Hex, string Name)[]
            {
                ("Success", "#DCFCE7", "成功"),
                ("Partial", "#FFF7ED", "部分成功"),
                ("Failed", "#FEE2E2", "失败"),
                ("Cancelled", "#F1F3F5", "已取消")
            };
            for (var i = 0; i < statuses.Length; i++)
            {
                service.Append(new RunHistoryEntry
                {
                    Operation = $"操作{i}",
                    StartedAt = DateTime.Now,
                    Elapsed = "1s",
                    Status = statuses[i].Status,
                    ProjectNames = ["Demo"]
                });
            }

            RunOnSta(() =>
            {
                var window = new RunHistoryWindow(service) { ShowActivated = false };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    Assert.IsNull(window.TryFindResource("StatusBadge"),
                        "运行历史窗口不应再声明本地 StatusBadge 样式。");
                    Assert.IsNull(window.TryFindResource("StatusTemplate"),
                        "运行历史窗口不应再声明本地 StatusTemplate 模板。");
                    Assert.IsNotNull(window.TryFindResource("RunStatusBadgeStyle"),
                        "运行历史窗口应能解析公共 RunStatusBadgeStyle。");
                    var sharedTemplate = window.TryFindResource("RunStatusTemplate");
                    Assert.IsNotNull(sharedTemplate,
                        "运行历史窗口应能解析公共 RunStatusTemplate。");

                    var listView = Descendants(window).OfType<ListView>().FirstOrDefault();
                    Assert.IsNotNull(listView, "运行历史应渲染历史记录 ListView。");
                    var entries = (RunHistoryViewModel)window.DataContext;
                    Assert.AreEqual(statuses.Length, entries.Entries.Count,
                        "四条历史记录应全部加载到 ViewModel。");

                    foreach (var (status, hex, name) in statuses)
                    {
                        var entry = entries.Entries.Single(e => e.Status == status);
                        var display = status switch
                        {
                            "Success" => "成功",
                            "Partial" => "部分成功",
                            "Failed" => "失败",
                            "Cancelled" => "已取消",
                            _ => status
                        };
                        var container = RequireItemContainer<ListViewItem>(listView!, entry,
                            $"状态 {status} 的历史行应生成容器");

                        var badgeText = Descendants(container).OfType<TextBlock>()
                            .FirstOrDefault(t => t.Text == display && Equals(t.DataContext, status));
                        Assert.IsNotNull(badgeText, $"状态列为 {status} 时应渲染徽标文本（{display}）。");
                        Assert.AreSame(window.TryFindResource("RunStatusBadgeStyle"), badgeText!.Style,
                            "徽标文本必须使用公共 RunStatusBadgeStyle。");
                        Assert.AreEqual(display, badgeText.Text, "徽标文本应显示中文状态。");
                        Assert.AreEqual(11d, badgeText.FontSize, "徽标字号应来自公共样式。");
                        Assert.AreEqual(new Thickness(6, 2, 6, 2), badgeText.Padding,
                            "徽标内边距应来自公共样式。");

                        var border = VisualTreeHelper.GetParent(badgeText) as Border;
                        Assert.IsNotNull(border, "徽标文本应包裹在模板 Border 中。");
                        AssertBrushColor(border!.Background, hex,
                            $"Status={status}（{name}）时徽标底色应保持不变。");
                    }
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
