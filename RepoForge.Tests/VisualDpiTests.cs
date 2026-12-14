using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RepoForge.Controls;
using RepoForge.Models;
using RepoForge.Plugins;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.ViewModels.Pipeline;
using RepoForge.Views;

namespace RepoForge.Tests;

/// <summary>
/// DPI / 视觉回归：在独立 STA 线程上真实构造、Show 并布局 5 个关键窗口，
/// 然后用 <see cref="RenderTargetBitmap"/> 在 96 / 120 / 144 DPI 下各渲染一次（只留在内存里，
/// 不写任何仓库文件），断言：
/// <list type="bullet">
/// <item>渲染过程不抛异常（BAML / 模板 / 字体 / 图标在每种 DPI 下都能真实解析）；</item>
/// <item>位图像素宽高 = ceil(ActualWidth × dpi/96) / ceil(ActualHeight × dpi/96)，
///       且 ceil 后的像素范围确实覆盖整个窗口（floor 会裁掉边缘亚像素）；</item>
/// <item>关键控件（统一标题栏、主按钮、ComboBox / CheckBox / 项目列表）ActualWidth/Height &gt; 0，
///       换算到窗口坐标 / 位图像素后不越界（允许 1px 舍入容差）；</item>
/// <item>高 DPI 下控件不塌缩成 0 尺寸，渲染结果不是全透明（窗口真的画出来了）。</item>
/// </list>
/// <para>
/// 说明：WPF 的布局单位是 DIP，运行时无法把已创建的 HwndSource 强制切到另一种 DPI，
/// 因此这里按「同一份布局在 3 种 DPI 下光栅化」验证 DPI 契约：像素尺寸按比例增长、
/// 控件坐标乘 dpi/96 后仍落在位图内、高 DPI 下没有控件变成 0 尺寸。
/// </para>
/// <para>
/// 所有落盘依赖都指向 <c>%TEMP%\repoforge-tests\&lt;guid&gt;</c> 独立目录，
/// 不读写真实 <c>%LocalAppData%\RepoForge</c>；结束后尽力清理临时目录。
/// </para>
/// </summary>
[TestClass]
public class VisualDpiTests
{
    private static readonly int[] Dpis = [96, 120, 144];

    /// <summary>控件边界换算到设备像素后的容差：覆盖 LayoutRounding / ceil 的 1px 舍入。</summary>
    private const double PixelTolerance = 1.0;

    private const int DefaultTimeoutSeconds = 60;

    // ── 假依赖 ──────────────────────────────────────────────────────────────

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

    // ── STA 线程 / 临时目录 ─────────────────────────────────────────────────

    /// <summary>在独立 STA 线程上执行窗口操作，并把断言异常带回测试线程重新抛出。</summary>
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
            $"DPI 渲染未在 {timeoutSeconds}s 内完成——疑似布局死循环或 UI 线程被阻塞。");
        Assert.IsNull(error, error?.ToString());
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
        catch { /* 清理尽力而为：临时目录残留不应遮住测试结论，系统会回收。 */ }
    }

    // ── 可视化树 ────────────────────────────────────────────────────────────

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

    /// <summary>把 `Show()` 后仍在队列里的 Loaded / 模板应用工作跑完，保证渲染前布局稳定。</summary>
    private static void PumpLoaded(Window window)
        => window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

    // ── DPI 渲染与断言 ─────────────────────────────────────────────────────

    private sealed record KeyControl(string Role, FrameworkElement Element);

    private readonly record struct RenderSnapshot(
        int Dpi, double Scale, int PixelWidth, int PixelHeight,
        int ContentMinX, int ContentMinY, int ContentMaxX, int ContentMaxY, long OpaquePixels)
    {
        public int ContentWidth => ContentMaxX - ContentMinX + 1;
        public int ContentHeight => ContentMaxY - ContentMinY + 1;
    }

    /// <summary>
    /// 按 <paramref name="dpi"/> 把窗口光栅化到内存，并断言 DPI 契约成立。
    /// 渲染异常不吞掉，直接让测试红；像素尺寸用 ceil(ActualWidth/Height × dpi/96) 复核。
    /// </summary>
    private static RenderSnapshot RenderAtDpi(Window window, string label, int dpi)
    {
        window.UpdateLayout();
        PumpLoaded(window);
        window.UpdateLayout();

        var scale = dpi / 96.0;
        var expectedWidth = (int)Math.Ceiling(window.ActualWidth * scale);
        var expectedHeight = (int)Math.Ceiling(window.ActualHeight * scale);

        Assert.IsTrue(expectedWidth > 0 && expectedHeight > 0,
            $"{label} @{dpi}DPI：ActualWidth×ActualHeight = {window.ActualWidth:0.##}×{window.ActualHeight:0.##}，" +
            "无法生成有效位图（窗口可能未真正布局）。");

        var bitmap = new RenderTargetBitmap(expectedWidth, expectedHeight, dpi, dpi, PixelFormats.Pbgra32);

        // 渲染异常（BAML/字体/模板/DPI 相关绘制失败）直接冒泡成测试失败。
        bitmap.Render(window);

        Assert.AreEqual(expectedWidth, bitmap.PixelWidth,
            $"{label} @{dpi}DPI：位图像素宽应 = ceil({window.ActualWidth:0.##} × {dpi}/96)。");
        Assert.AreEqual(expectedHeight, bitmap.PixelHeight,
            $"{label} @{dpi}DPI：位图像素高应 = ceil({window.ActualHeight:0.##} × {dpi}/96)。");
        Assert.AreEqual((double)dpi, bitmap.DpiX, 0.01,
            $"{label}：位图水平 DPI 应与请求一致。");
        Assert.AreEqual((double)dpi, bitmap.DpiY, 0.01,
            $"{label}：位图垂直 DPI 应与请求一致。");

        // ceil 的方向性：位图覆盖的 DIP 范围必须 ≥ 窗口实际尺寸，用 floor 会裁掉边缘亚像素。
        Assert.IsTrue(bitmap.PixelWidth * 96.0 / dpi >= window.ActualWidth - 1e-6,
            $"{label} @{dpi}DPI：位图宽度没有覆盖整个窗口（{bitmap.PixelWidth}px = " +
            $"{bitmap.PixelWidth * 96.0 / dpi:0.##} DIP < {window.ActualWidth:0.##} DIP）。");
        Assert.IsTrue(bitmap.PixelHeight * 96.0 / dpi >= window.ActualHeight - 1e-6,
            $"{label} @{dpi}DPI：位图高度没有覆盖整个窗口（{bitmap.PixelHeight}px = " +
            $"{bitmap.PixelHeight * 96.0 / dpi:0.##} DIP < {window.ActualHeight:0.##} DIP）。");

        // ── 像素分析：确认真的画出了内容，且内容没有在高 DPI 下整体塌缩 ──
        var stride = expectedWidth * 4;
        var pixels = new byte[(long)stride * expectedHeight];
        bitmap.CopyPixels(pixels, stride, 0);

        long opaque = 0;
        var minX = expectedWidth;
        var minY = expectedHeight;
        var maxX = -1;
        var maxY = -1;

        for (var y = 0; y < expectedHeight; y++)
        {
            var row = y * stride;
            for (var x = 0; x < expectedWidth; x++)
            {
                // Pbgra32：第 4 字节是 alpha。
                if (pixels[row + x * 4 + 3] == 0) continue;
                opaque++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        Assert.IsTrue(opaque > 0,
            $"{label} @{dpi}DPI：渲染结果全透明——窗口模板/背景可能没有真正绘制。");

        var snapshot = new RenderSnapshot(dpi, scale, expectedWidth, expectedHeight,
            minX, minY, maxX, maxY, opaque);

        Assert.IsTrue(snapshot.ContentWidth >= expectedWidth * 0.5,
            $"{label} @{dpi}DPI：可见内容只覆盖了 {snapshot.ContentWidth}/{expectedWidth}px 宽，布局可能塌缩。");
        Assert.IsTrue(snapshot.ContentHeight >= expectedHeight * 0.5,
            $"{label} @{dpi}DPI：可见内容只覆盖了 {snapshot.ContentHeight}/{expectedHeight}px 高，布局可能塌缩。");
        Assert.IsTrue(opaque >= expectedWidth * (long)expectedHeight / 10,
            $"{label} @{dpi}DPI：不透明像素仅 {opaque}/{expectedWidth * (long)expectedHeight}，画面可能大部分是空白。");

        return snapshot;
    }

    /// <summary>
    /// 断言关键控件在指定 DPI 下：尺寸 &gt; 0、设备像素尺寸 &gt; 0、且换算到窗口坐标后仍在位图范围内。
    /// </summary>
    private static void AssertKeyControls(Window window, string label, RenderSnapshot snapshot,
        IReadOnlyList<KeyControl> controls)
    {
        foreach (var (role, element) in controls)
        {
            Assert.IsTrue(element.IsVisible,
                $"{label} @{snapshot.Dpi}DPI：关键控件「{role}」应可见（当前 Visibility={element.Visibility}）。");
            Assert.IsTrue(element.ActualWidth > 0,
                $"{label} @{snapshot.Dpi}DPI：关键控件「{role}」ActualWidth 为 0，高 DPI 下不应塌缩。");
            Assert.IsTrue(element.ActualHeight > 0,
                $"{label} @{snapshot.Dpi}DPI：关键控件「{role}」ActualHeight 为 0，高 DPI 下不应塌缩。");
            Assert.IsTrue(element.ActualWidth * snapshot.Scale >= 1,
                $"{label} @{snapshot.Dpi}DPI：关键控件「{role}」换算成设备像素后宽度不足 1px。");
            Assert.IsTrue(element.ActualHeight * snapshot.Scale >= 1,
                $"{label} @{snapshot.Dpi}DPI：关键控件「{role}」换算成设备像素后高度不足 1px。");

            var bounds = element.TransformToAncestor(window)
                .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

            Assert.IsTrue(bounds.Width > 0 && bounds.Height > 0,
                $"{label} @{snapshot.Dpi}DPI：关键控件「{role}」在窗口坐标系里退化成 0 面积。");

            // DIP → 位图像素，与 RenderTargetBitmap 的 dpi/96 缩放保持一致。
            var left = bounds.X * snapshot.Scale;
            var top = bounds.Y * snapshot.Scale;
            var right = bounds.Right * snapshot.Scale;
            var bottom = bounds.Bottom * snapshot.Scale;

            Assert.IsTrue(left >= -PixelTolerance,
                $"{label} @{snapshot.Dpi}DPI：关键控件「{role}」左边界越界（{left:0.##}px < 0）。");
            Assert.IsTrue(top >= -PixelTolerance,
                $"{label} @{snapshot.Dpi}DPI：关键控件「{role}」上边界越界（{top:0.##}px < 0）。");
            Assert.IsTrue(right <= snapshot.PixelWidth + PixelTolerance,
                $"{label} @{snapshot.Dpi}DPI：关键控件「{role}」右边界越界" +
                $"（{right:0.##}px > 位图宽 {snapshot.PixelWidth}px）。");
            Assert.IsTrue(bottom <= snapshot.PixelHeight + PixelTolerance,
                $"{label} @{snapshot.Dpi}DPI：关键控件「{role}」下边界越界" +
                $"（{bottom:0.##}px > 位图高 {snapshot.PixelHeight}px）。");
        }
    }

    /// <summary>三个 DPI 各渲染一次，逐个断言像素尺寸与关键控件边界。</summary>
    private static void AssertAllDpis(Window window, string label, IReadOnlyList<KeyControl> controls)
    {
        var snapshots = new List<RenderSnapshot>();
        foreach (var dpi in Dpis)
        {
            var snapshot = RenderAtDpi(window, label, dpi);
            AssertKeyControls(window, label, snapshot, controls);
            snapshots.Add(snapshot);
        }

        // 更高 DPI 必须真的得到更多像素：144 ≈ 1.5 × 96，120 ≈ 1.25 × 96。
        var baseline = snapshots[0];
        foreach (var snapshot in snapshots.Skip(1))
        {
            var expectedRatio = snapshot.Dpi / (double)baseline.Dpi;
            Assert.AreEqual(expectedRatio, snapshot.PixelWidth / (double)baseline.PixelWidth, 0.02,
                $"{label}：{snapshot.Dpi}DPI 位图宽相对 96DPI 的缩放比例应约为 {expectedRatio:0.##}。");
            Assert.AreEqual(expectedRatio, snapshot.PixelHeight / (double)baseline.PixelHeight, 0.02,
                $"{label}：{snapshot.Dpi}DPI 位图高相对 96DPI 的缩放比例应约为 {expectedRatio:0.##}。");
        }
    }

    private static WindowTitleBar RequireTitleBar(Window window, string label)
    {
        var titleBar = Descendants(window).OfType<WindowTitleBar>().FirstOrDefault();
        Assert.IsNotNull(titleBar,
            $"{label}：找不到统一窗口壳 WindowTitleBar——窗口可能没有套用 AppWindowStyle。");
        return titleBar!;
    }

    // ── 用例 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 主窗口：真实临时工作区 + 1 个工程，覆盖工具栏 ComboBox、主「运行」按钮、
    /// 左侧项目 ListView 与行内选择 CheckBox 在 96/120/144 DPI 下的布局与光栅化。
    /// </summary>
    [TestMethod]
    public void MainWindow_RendersAt96_120_144Dpi_WithControlsInsideBitmap()
    {
        var root = NewTempDir();
        var legacy = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacy);
        try
        {
            RunOnSta(() =>
            {
                var projectFile = Path.Combine(root, "Demo.csproj");
                File.WriteAllText(projectFile, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

                // 临时工作区：ProjectConfigService 只写 temp 下的 workspace 目录。
                var workspace = new WorkspaceService(root, legacy).ResolveStartupWorkspace();
                new ProjectConfigService(workspace.Directory).Save(new ProjectConfig
                {
                    Projects = [new ProjectEntry { Name = "Demo", FilePath = projectFile }]
                });

                var vm = new MainViewModel(new WorkspaceService(root, legacy));
                var window = new MainWindow(vm) { ShowActivated = false };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    Assert.AreEqual(1, vm.Projects.Count,
                        "临时工作区里应有 1 个工程，才能覆盖项目列表与行内勾选。");
                    Assert.AreEqual(1, vm.Workspaces.Count, "临时数据根下应只有默认工作区。");

                    var titleBar = RequireTitleBar(window, "MainWindow");

                    var primaryButton = Descendants(window).OfType<Button>()
                        .FirstOrDefault(b => ReferenceEquals(b.Command, vm.BuildCommand));
                    Assert.IsNotNull(primaryButton, "命令栏应能找到绑定 BuildCommand 的主「运行」按钮。");

                    var workspaceCombo = Descendants(window).OfType<ComboBox>()
                        .FirstOrDefault(c => ReferenceEquals(c.ItemsSource, vm.Workspaces));
                    Assert.IsNotNull(workspaceCombo, "工具栏应能找到绑定 Workspaces 的工作区 ComboBox。");

                    var projectList = Descendants(window).OfType<ListView>()
                        .FirstOrDefault(l => ReferenceEquals(l.ItemsSource, vm.ProjectsView));
                    Assert.IsNotNull(projectList, "左侧应能找到绑定 ProjectsView 的项目 ListView。");

                    projectList!.UpdateLayout();
                    var row = projectList.ItemContainerGenerator.ContainerFromIndex(0) as ListViewItem;
                    Assert.IsNotNull(row, "项目列表应生成第 1 行容器（虚拟化不应把唯一一行藏起来）。");

                    var rowCheckBox = Descendants(row!).OfType<CheckBox>()
                        .FirstOrDefault(cb => cb.IsVisible &&
                            BindingOperations.GetBinding(cb, ToggleButton.IsCheckedProperty)?.Path?.Path
                                == nameof(ProjectItem.IsSelected));
                    Assert.IsNotNull(rowCheckBox, "项目行里应有可见的「选择工程」CheckBox。");

                    AssertAllDpis(window, "MainWindow",
                    [
                        new KeyControl("统一标题栏", titleBar),
                        new KeyControl("主按钮（运行）", primaryButton!),
                        new KeyControl("工作区 ComboBox", workspaceCombo!),
                        new KeyControl("项目列表", projectList),
                        new KeyControl("项目行 CheckBox", rowCheckBox!)
                    ]);
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                    vm.Dispose();
                }
            });
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>
    /// 发布向导：用假 IGitService + 临时版本文件构造预览步骤，覆盖统一标题栏、
    /// 「开始发布」主按钮与仓库列表 ItemsControl 在三种 DPI 下的渲染。
    /// </summary>
    [TestMethod]
    public void ReleaseWizardWindow_RendersAt96_120_144Dpi_WithControlsInsideBitmap()
    {
        var root = NewTempDir();
        try
        {
            RunOnSta(() =>
            {
                var repoDir = Path.Combine(root, "repo");
                Directory.CreateDirectory(repoDir);
                var versionFile = Path.Combine(repoDir, "version.h");
                File.WriteAllText(versionFile, "inline QString version() { return \"1.0.0\"; }");

                var info = new RepoVersionInfo
                {
                    RepoRoot = repoDir,
                    IsGitRepo = true,
                    TemplatePath = versionFile,
                    VersionFilePath = versionFile,
                    Major = 1, Minor = 2, Patch = 3
                };
                var vm = new ReleaseWizardViewModel(
                    [info], new ReleaseOptions(true, true, true, true), new FakeGit());
                var window = new ReleaseWizardWindow(vm) { ShowActivated = false };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    Assert.AreEqual("发布预览", vm.StepTitle, "首屏应是预览步骤，主按钮才是「开始发布」。");

                    var titleBar = RequireTitleBar(window, "ReleaseWizardWindow");

                    var primaryButton = Descendants(window).OfType<Button>()
                        .FirstOrDefault(b => b.Content as string == "开始发布");
                    Assert.IsNotNull(primaryButton, "预览步骤应能找到「开始发布」主按钮。");

                    var repoList = Descendants(window).OfType<ItemsControl>()
                        .FirstOrDefault(ic => ic.IsVisible && ReferenceEquals(ic.ItemsSource, vm.Items));
                    Assert.IsNotNull(repoList, "预览步骤应能找到绑定 Items 的仓库列表 ItemsControl。");
                    Assert.AreEqual(1, repoList!.Items.Count,
                        "传入 1 个仓库时，预览列表应渲染 1 行。");

                    AssertAllDpis(window, "ReleaseWizardWindow",
                    [
                        new KeyControl("统一标题栏", titleBar),
                        new KeyControl("主按钮（开始发布）", primaryButton!),
                        new KeyControl("仓库列表", repoList)
                    ]);
                }
                finally
                {
                    if (window.IsLoaded) window.Close();
                }
            });
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    /// <summary>
    /// 流水线编辑器：<c>PipelineWindow(null, new PluginLoader())</c>，覆盖统一标题栏、
    /// 「运行流水线」主按钮、执行模式 ComboBox、「失败后继续」CheckBox 与输出 ListView。
    /// </summary>
    [TestMethod]
    public void PipelineWindow_RendersAt96_120_144Dpi_WithControlsInsideBitmap()
    {
        RunOnSta(() =>
        {
            var window = new RepoForge.Views.Pipeline.PipelineWindow(null, new PluginLoader())
            {
                ShowActivated = false
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                var vm = (PipelineWindowViewModel)window.DataContext;
                var titleBar = RequireTitleBar(window, "PipelineWindow");

                var primaryButton = Descendants(window).OfType<Button>()
                    .FirstOrDefault(b => ReferenceEquals(b.Command, vm.ExecuteCommand));
                Assert.IsNotNull(primaryButton, "工具栏应能找到绑定 ExecuteCommand 的主「运行流水线」按钮。");

                var modeCombo = Descendants(window).OfType<ComboBox>()
                    .FirstOrDefault(c => ReferenceEquals(c.ItemsSource, vm.Canvas.AvailableExecutionModes));
                Assert.IsNotNull(modeCombo, "工具栏应能找到绑定 AvailableExecutionModes 的执行模式 ComboBox。");

                var continueCheckBox = Descendants(window).OfType<CheckBox>()
                    .FirstOrDefault(cb => cb.IsVisible && cb.Content as string == "失败后继续");
                Assert.IsNotNull(continueCheckBox, "工具栏应能找到「失败后继续」CheckBox。");

                var outputList = Descendants(window).OfType<ListView>()
                    .FirstOrDefault(l => ReferenceEquals(l.ItemsSource, vm.OutputLines));
                Assert.IsNotNull(outputList, "底部「输出」页签应能找到绑定 OutputLines 的 ListView。");

                AssertAllDpis(window, "PipelineWindow",
                [
                    new KeyControl("统一标题栏", titleBar),
                    new KeyControl("主按钮（运行流水线）", primaryButton!),
                    new KeyControl("执行模式 ComboBox", modeCombo!),
                    new KeyControl("失败后继续 CheckBox", continueCheckBox!),
                    new KeyControl("输出列表", outputList!)
                ]);
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    /// <summary>
    /// 发布确认对话框：构造参数参考 WindowRenderSmokeTests，
    /// 覆盖统一标题栏、「应用」主按钮与仓库行列表在三种 DPI 下的渲染。
    /// </summary>
    [TestMethod]
    public void ApplyConfirmWindow_RendersAt96_120_144Dpi_WithControlsInsideBitmap()
    {
        RunOnSta(() =>
        {
            var items = new[]
            {
                new RepoApplyRow("RepoA", "v1.2.3"),
                new RepoApplyRow("RepoB", "v1.2.4")
            };
            var operations = new[] { "tag", "push" };

            var window = new ApplyConfirmWindow(items, operations) { ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();

                var titleBar = RequireTitleBar(window, "ApplyConfirmWindow");

                var applyButton = Descendants(window).OfType<Button>()
                    .FirstOrDefault(b => b.Content as string == "应用");
                Assert.IsNotNull(applyButton, "对话框底部应能找到「应用」主按钮。");

                Assert.AreEqual(2, window.ItemsList.Items.Count,
                    "传入 2 个仓库时，仓库列表应渲染 2 行。");

                AssertAllDpis(window, "ApplyConfirmWindow",
                [
                    new KeyControl("统一标题栏", titleBar),
                    new KeyControl("主按钮（应用）", applyButton!),
                    new KeyControl("仓库列表", window.ItemsList)
                ]);
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    /// <summary>
    /// 操作确认对话框：构造参数参考 WindowRenderSmokeTests，
    /// 覆盖统一标题栏、「确认」主按钮与操作行列表在三种 DPI 下的渲染。
    /// </summary>
    [TestMethod]
    public void OperationConfirmWindow_RendersAt96_120_144Dpi_WithControlsInsideBitmap()
    {
        RunOnSta(() =>
        {
            var args = new OperationConfirmArgs(
                Title: "Confirm Build",
                Description: "The following projects will be built.",
                Col1Header: "Project",
                Col2Header: "Action",
                Rows: new[]
                {
                    new OperationConfirmRow("Demo", "Build"),
                    new OperationConfirmRow("Lib", "Rebuild")
                });

            var window = new OperationConfirmWindow(args) { ShowActivated = false };
            try
            {
                window.Show();
                window.UpdateLayout();

                var titleBar = RequireTitleBar(window, "OperationConfirmWindow");

                var confirmButton = Descendants(window).OfType<Button>()
                    .FirstOrDefault(b => b.Content as string == "确认");
                Assert.IsNotNull(confirmButton, "对话框底部应能找到「确认」主按钮。");

                Assert.AreEqual(2, window.ItemsList.Items.Count,
                    "传入 2 行数据时，操作列表应渲染 2 行。");

                AssertAllDpis(window, "OperationConfirmWindow",
                [
                    new KeyControl("统一标题栏", titleBar),
                    new KeyControl("主按钮（确认）", confirmButton!),
                    new KeyControl("操作行列表", window.ItemsList)
                ]);
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }
}
