using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.Plugins;
using RepoForge.ViewModels.Pipeline;
using RepoForge.Views.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 生产空画布 + 空态引导：真实 STA 窗口级测试。
/// <para>
/// 背景：<c>PipelineWindowViewModel</c> 的 <c>addDemoNodes</c> 默认值原本为 true，
/// 测试脚手架（三个只是可视化样例、未配置不可执行的节点）被泄漏成了产品行为——
/// 真实用户打开编辑器就「看起来已经有一份模板」。现在生产路径必须是空画布，
/// 由空态覆盖层告诉用户怎么加第一个节点；示例节点只能在测试显式要求时注入。
/// </para>
/// <para>
/// 空态覆盖层必须 <c>IsHitTestVisible=False</c>：它盖在画布上，一旦参与命中测试，
/// 右键菜单与工具箱拖放就永远落在覆盖层上，用户加不上第一个节点——空态自己把自己锁死。
/// </para>
/// </summary>
[TestClass]
public class PipelineEmptyCanvasTests
{
    private const int DefaultTimeoutSeconds = 30;

    // ── STA 线程 ────────────────────────────────────────────────────────────

    /// <summary>WPF 窗口必须跑在 STA 线程；异常先捕获再回抛，避免被 STA 线程吞掉。</summary>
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
            $"窗口测试未在 {timeoutSeconds}s 内完成——疑似 BAML 加载死循环或 UI 线程被阻塞。");
        Assert.IsNull(error, error?.ToString());
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    private static PipelineWindow OpenEditor()
    {
        var window = new PipelineWindow { ShowActivated = false };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static FrameworkElement EmptyHintOf(Window window)
    {
        var hint = window.FindName("EmptyCanvasHint") as FrameworkElement;
        Assert.IsNotNull(hint, "中央画布区应有空态覆盖层 EmptyCanvasHint。");
        return hint;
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

    private static List<string> TextsOf(DependencyObject root)
        => Descendants(root).OfType<TextBlock>().Select(t => t.Text).ToList();

    /// <summary>元素是否就是 <paramref name="ancestor"/> 或位于其可视化子树内。</summary>
    private static bool IsInVisualSubtree(object? element, DependencyObject ancestor)
    {
        var current = element as DependencyObject;
        while (current != null)
        {
            if (ReferenceEquals(current, ancestor)) return true;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : null;
        }
        return false;
    }

    // ── 1. 生产构造 = 空画布 + 空态可见 ─────────────────────────────────────

    [TestMethod]
    public void ProductionEditor_OpensWithEmptyCanvas_AndShowsEmptyHint()
    {
        RunOnSta(() =>
        {
            var window = OpenEditor();
            try
            {
                var vm = (PipelineWindowViewModel)window.DataContext;

                Assert.AreEqual(0, vm.Canvas.Nodes.Count,
                    "生产构造（不传 addDemoNodes）必须是空画布：示例节点只是测试脚手架，不能出现在真实用户面前。");
                Assert.AreEqual(0, vm.Canvas.Edges.Count, "空画布不应有连线。");

                var hint = EmptyHintOf(window);
                Assert.AreEqual(Visibility.Visible, hint.Visibility,
                    "画布为空时应显示空态引导，否则用户只看到一块空白区域、不知道如何开始。");

                var texts = TextsOf(hint);
                CollectionAssert.Contains(texts, "画布为空", "空态应有一段明确的标题。");
                CollectionAssert.Contains(texts, "从左侧工具箱拖入节点，或右键画布添加",
                    "空态应告诉用户如何添加第一个节点（工具箱拖入 / 右键添加）。");

                var icon = Descendants(hint).OfType<TextBlock>()
                    .FirstOrDefault(t => t.Text == "\uE7C3");
                Assert.IsNotNull(icon, "空态应渲染 Segoe MDL2 图标 E7C3。");
                Assert.AreEqual(
                    ((FontFamily)window.FindResource("IconFontFamily")).Source,
                    icon!.FontFamily.Source,
                    "空态图标应使用公共 IconFontFamily，而不是硬编码字体。");

                // 用户加上第一个节点后，引导必须立刻让位（DataTrigger 跟随 Nodes.Count 变化）。
                vm.Canvas.AddNode(RepoForge.Models.Pipeline.PipelineNodeKind.Build, 100, 80);
                window.UpdateLayout();
                Assert.AreEqual(Visibility.Collapsed, hint.Visibility,
                    "画布有节点后空态应隐藏，不能一直盖在画布上。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    // ── 2. 显式 opt-in 示例节点：空态隐藏 ───────────────────────────────────

    [TestMethod]
    public void DemoNodesOptIn_StillInjectsThreeExampleNodes_AndHidesEmptyHint()
    {
        RunOnSta(() =>
        {
            var window = new PipelineWindow { ShowActivated = false };
            try
            {
                // 测试脚手架：显式要求示例节点（生产 API 不提供该开关，避免再次泄漏）。
                var vm = new PipelineWindowViewModel(null, new PluginLoader(), addDemoNodes: true);
                window.DataContext = vm;
                window.Show();
                window.UpdateLayout();

                Assert.AreEqual(3, vm.Canvas.Nodes.Count,
                    "addDemoNodes=true 时三个示例节点应仍被注入（测试需要这份可视化样例）。");
                Assert.AreEqual(2, vm.Canvas.Edges.Count, "示例节点之间应仍有两条连线。");
                CollectionAssert.AreEquivalent(
                    new[] { "Build Project", "Run Script", "Git Pull" },
                    vm.Canvas.Nodes.Select(n => n.DisplayName).ToList(),
                    "示例节点名称应与既有约定一致。");

                var hint = EmptyHintOf(window);
                Assert.AreEqual(Visibility.Collapsed, hint.Visibility,
                    "画布已有示例节点时空态必须是 Collapsed（不能和示例节点叠在一起）。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }

    // ── 3. 空态不挡右键 / 拖拽 ──────────────────────────────────────────────

    [TestMethod]
    public void EmptyHint_DoesNotInterceptHitTesting_SoRightClickAndDropReachCanvas()
    {
        RunOnSta(() =>
        {
            var window = OpenEditor();
            try
            {
                var vm = (PipelineWindowViewModel)window.DataContext;
                Assert.AreEqual(0, vm.Canvas.Nodes.Count, "前置条件：空画布，空态正在显示。");

                var hint = EmptyHintOf(window);
                Assert.AreEqual(Visibility.Visible, hint.Visibility, "前置条件：空态可见。");
                Assert.IsFalse(hint.IsHitTestVisible,
                    "空态覆盖层必须 IsHitTestVisible=False，否则会吃掉画布的右键菜单与工具箱拖放。");

                // 真实命中测试：空态正中央那一点必须命中画布视图，而不是空态或其子元素。
                var hintCenter = hint.TranslatePoint(
                    new Point(hint.ActualWidth / 2, hint.ActualHeight / 2), window);
                var hit = window.InputHitTest(hintCenter);
                Assert.IsNotNull(hit, "Show 之后应能对窗口做命中测试（需要可用的 PresentationSource）。");
                Assert.IsFalse(IsInVisualSubtree(hit, hint),
                    "空态区域内的命中结果不能落在空态（或它的子元素）上——那会挡掉画布交互。");
                Assert.IsTrue(IsInVisualSubtree(hit, window.CanvasView),
                    "空态区域内的命中结果应落到 PipelineCanvasView 上，右键/拖放才能生效。");
            }
            finally
            {
                if (window.IsLoaded) window.Close();
            }
        });
    }
}
