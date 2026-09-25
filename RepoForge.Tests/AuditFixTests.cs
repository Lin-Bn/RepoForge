using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins.Build;
using RepoForge.Plugins.Git;
using RepoForge.Views.Pipeline;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 全仓审计发现并修复的缺陷的回归测试。
/// 每个用例对应一个真实缺陷 —— 名字即缺陷，避免以后被"顺手改回去"。
/// </summary>
[TestClass]
public class AuditFixTests
{
    // ══ 缺陷 1：IsText 未随 IsOptions 一起通知 → 文本框与下拉框同时可见 ═══════

    private static ParameterDef BranchDef() => new GitNodeType().ParameterGroups
        .SelectMany(g => g.Parameters).Single(p => p.Key == nameof(GitNodeConfig.Branch));

    [TestMethod]
    public void ParameterItem_WhenOptionsBecomeAvailable_NotifiesIsText()
    {
        var cfg = new GitNodeConfig { NodeTypeId = "Git" };
        IReadOnlyList<SelectOption>? options = null;   // 起初仓库未选 → 无动态选项

        var item = new ParameterItemViewModel(BranchDef(), cfg, _ => options);
        Assert.IsFalse(item.IsOptions);
        Assert.IsTrue(item.IsText, "无选项时应显示为文本框。");

        var notified = new List<string?>();
        ((INotifyPropertyChanged)item).PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        options = [new SelectOption { Value = "", Display = "（当前分支）" }];
        item.RefreshOptions();

        Assert.IsTrue(item.IsOptions);
        Assert.IsFalse(item.IsText, "出现选项后 IsText 必须变为 false。");
        CollectionAssert.Contains(notified, nameof(ParameterItemViewModel.IsText),
            "IsText 是由 IsOptions 派生的，不发通知旧文本框不会隐藏（会出现两个编辑器）。");
    }

    // ══ 缺陷 2：循环依赖的节点被静默前置到第 0 阶段 ═════════════════════════

    [TestMethod]
    public void TopologicalStages_InCycle_DoesNotReorderNodesSilently()
    {
        var vm = new PipelineCanvasViewModel();
        var a = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        var b = vm.AddNode(PipelineNodeKind.MSBuild, 100, 0);
        var c = vm.AddNode(PipelineNodeKind.MSBuild, 200, 0);

        // 手工构造一个环（Connect 会拒绝成环，但手工编辑/外部模板可能带进来）
        vm.Edges.Add(new PipelineEdgeModel { SourceNodeId = a.Id, TargetNodeId = b.Id });
        vm.Edges.Add(new PipelineEdgeModel { SourceNodeId = b.Id, TargetNodeId = c.Id });
        vm.Edges.Add(new PipelineEdgeModel { SourceNodeId = c.Id, TargetNodeId = a.Id });

        var stages = vm.TopologicalStages(out var unordered);

        Assert.AreEqual(0, stages.Count, "成环时不应给出任何可执行阶段。");
        Assert.AreEqual(3, unordered.Count, "环上的 3 个节点都应被判定为无法排序。");
    }

    [TestMethod]
    public void Connect_StillRefusesToCreateACycle()
    {
        var vm = new PipelineCanvasViewModel();
        var a = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        var b = vm.AddNode(PipelineNodeKind.MSBuild, 100, 0);

        Assert.IsNotNull(vm.Connect(a.Id, b.Id));
        Assert.IsNull(vm.Connect(b.Id, a.Id), "不应允许画出环。");
    }

    // ══ 缺陷 3：载入非模板 JSON 会静默清空画布（且异常冒泡成未处理异常） ═══

    [TestMethod]
    public void DeserializeFromJson_ForeignJson_ThrowsAndKeepsTheCanvas()
    {
        var vm = new PipelineCanvasViewModel();
        var existing = vm.AddNode(PipelineNodeKind.MSBuild, 10, 20);

        // projects.json / settings.json 这类合法 JSON，但不是流水线模板
        var ex = Assert.ThrowsException<InvalidDataException>(
            () => vm.DeserializeFromJson("""{"Projects":[],"Theme":"Dark"}"""));

        StringAssert.Contains(ex.Message, "Nodes");
        Assert.AreEqual(1, vm.Nodes.Count, "载入失败时现有画布必须原样保留。");
        Assert.AreEqual(existing.Id, vm.Nodes[0].Id);
    }

    [TestMethod]
    public void DeserializeFromJson_MalformedJson_ThrowsAndKeepsTheCanvas()
    {
        var vm = new PipelineCanvasViewModel();
        vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);

        try
        {
            vm.DeserializeFromJson("this is not json");
            Assert.Fail("畸形 JSON 应当抛出异常。");
        }
        catch (JsonException)
        {
            // 期望路径（JsonReaderException 派生自 JsonException）
        }

        Assert.AreEqual(1, vm.Nodes.Count, "载入失败时画布必须原样保留。");
    }

    [TestMethod]
    public void DeserializeFromJson_ValidTemplate_StillLoads()
    {
        var vm = new PipelineCanvasViewModel();
        vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        var json = vm.SerializeToJson();

        var target = new PipelineCanvasViewModel();
        target.DeserializeFromJson(json);

        Assert.AreEqual(1, target.Nodes.Count);
    }

    // ══ 缺陷：两个同名节点只刷新第一个（运行状态按显示名匹配） ═══════════════

    [TestMethod]
    public void Canvas_DuplicateTitles_EachNodeGetsItsOwnRunState()
    {
        var vm = new PipelineWindowViewModel();
        vm.Canvas.Nodes.Clear();

        var a = vm.Canvas.AddNode(PipelineNodeKind.Script, 0, 0);
        var b = vm.Canvas.AddNode(PipelineNodeKind.Script, 200, 0);
        var c = vm.Canvas.AddNode(PipelineNodeKind.Script, 400, 0);
        Assert.AreEqual(a.DisplayName, b.DisplayName, "前置条件：两个节点必须同名。");
        Assert.AreEqual(a.DisplayName, c.DisplayName);

        // 真正创建可执行节点（与 ExecuteAsync 同一条路径），宿主由此建立「节点对象 → 画布模型」映射
        var nodeA = vm.CreateNode(a);
        var nodeB = vm.CreateNode(b);
        var nodeC = vm.CreateNode(c);
        Assert.IsNotNull(nodeA);
        Assert.IsNotNull(nodeB);
        Assert.IsNotNull(nodeC);

        var cb = (IPipelineSummaryCallback)vm;
        var run = cb.OnRunBegin("t");
        var phase = cb.OnPhaseBegin(run, "stage");

        var taskA = cb.OnNodeBegin(phase, nodeA!, "Script", ["go"]);
        var taskB = cb.OnNodeBegin(phase, nodeB!, "Script", ["go"]);
        var taskC = cb.OnNodeBegin(phase, nodeC!, "Script", ["go"]);
        Assert.IsTrue(a.IsRunning && b.IsRunning && c.IsRunning, "三个同名节点都应为运行中。");

        cb.OnNodeComplete(taskA, true);
        cb.OnNodeComplete(taskB, false);
        cb.OnNodeSkip(taskC, "Previous node failed");

        Assert.IsTrue(a.RunSuccess, "第一个节点应记成功。");
        Assert.IsFalse(b.RunSuccess, "第二个节点应记失败 —— 不能被同名匹配吃掉。");
        Assert.IsNull(c.RunSuccess, "被跳过的节点保持中性（既不是成功也不是失败）。");
        Assert.IsFalse(a.IsRunning || b.IsRunning || c.IsRunning);
    }

    // ══ 缺陷 4：跳过的节点被画成失败并计入失败数 ═══════════════════════════

    private static (PipelineWindowViewModel Vm, PipelineNodeModel Node, IPipelineSummaryCallback Cb) EditorWithOneNode()
    {
        var vm = new PipelineWindowViewModel();
        vm.Canvas.Nodes.Clear();

        var node = vm.Canvas.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        return (vm, node, (IPipelineSummaryCallback)vm);
    }

    private static TaskSummary BeginTask(IPipelineSummaryCallback cb, PipelineNodeModel node)
    {
        var run = cb.OnRunBegin("t");
        var phase = cb.OnPhaseBegin(run, "stage");
        // 直接驱动回调（不经过执行器）→ 宿主拿不到节点对象，走按名字兼容的分支
        return cb.OnNodeBegin(phase, new NamedNode(node.DisplayName), "MSBuild", ["step"]);
    }

    private sealed class NamedNode(string name) : IPipelineNode
    {
        public string Name => name;
        public Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
            => Task.FromResult(NodeResult.Ok());
    }

    [TestMethod]
    public void Canvas_SkippedNode_IsNotPaintedAsFailed()
    {
        var (_, node, cb) = EditorWithOneNode();

        var task = BeginTask(cb, node);
        Assert.IsTrue(node.IsRunning, "开始时节点应为运行中。");

        cb.OnNodeSkip(task, "Previous node failed");

        Assert.IsFalse(node.IsRunning);
        Assert.IsNull(node.RunSuccess,
            "被跳过的节点根本没执行 —— 若标记为 false，它会变红并被算作失败。");
    }

    [TestMethod]
    public void Canvas_CancelledNode_IsNotPaintedAsFailed()
    {
        var (_, node, cb) = EditorWithOneNode();

        var task = BeginTask(cb, node);
        cb.OnNodeCancel(task);

        Assert.IsFalse(node.IsRunning, "取消后不能停留在「运行中」。");
        Assert.IsNull(node.RunSuccess, "取消不是失败。");
    }

    [TestMethod]
    public void Canvas_FailedNode_IsStillPaintedAsFailed()
    {
        var (_, node, cb) = EditorWithOneNode();

        var task = BeginTask(cb, node);
        cb.OnNodeComplete(task, success: false);

        Assert.IsFalse(node.RunSuccess, "真正失败的节点仍应标记为失败。");
        Assert.IsFalse(node.IsRunning);
    }

    // ══ 缺陷 5：取消 / 全跳过的运行被上报为 ✔ 成功 ═════════════════════════

    [TestMethod]
    public void RunSummary_AllTasksSkipped_IsSkippedNotSucceeded()
    {
        var run = new RunSummary(1, "run");
        var phase = new PhaseSummary("phase");
        run.Phases.Add(phase);

        var task = new TaskSummary("t", "MSBuild");
        phase.Tasks.Add(task);
        task.Skip("Previous node failed");

        phase.CompleteFromTasks();
        run.CompleteFromPhases();

        Assert.AreEqual(OperationStatus.Skipped, phase.Status);
        Assert.AreEqual(OperationStatus.Skipped, run.Status,
            "什么都没跑的运行不能显示为 ✔。");
        Assert.AreEqual("⏭", run.StatusIcon);
    }

    [TestMethod]
    public void RunSummary_CancelledTask_MarksRunCancelledNotFailed()
    {
        var run = new RunSummary(1, "run");
        var phase = new PhaseSummary("phase");
        run.Phases.Add(phase);

        var task = new TaskSummary("t", "MSBuild");
        phase.Tasks.Add(task);
        task.Complete(true);   // 完成瞬间被取消的场景：任务被视为已完成…
        task.Cancel();         // …但执行器上报的是取消

        phase.CompleteFromTasks();
        run.CompleteFromPhases();

        Assert.AreEqual(OperationStatus.Cancelled, phase.Status, "取消不应渲染成 ✘。");
        Assert.AreEqual(OperationStatus.Cancelled, run.Status);
    }

    [TestMethod]
    public void RunSummary_MixedFailureStillWins()
    {
        var run = new RunSummary(1, "run");
        var phase = new PhaseSummary("phase");
        run.Phases.Add(phase);

        var ok = new TaskSummary("ok", "MSBuild");
        var bad = new TaskSummary("bad", "MSBuild");
        bad.Complete(false);
        var cancelled = new TaskSummary("c", "MSBuild");
        cancelled.Cancel();
        phase.Tasks.Add(ok);
        phase.Tasks.Add(bad);
        phase.Tasks.Add(cancelled);

        phase.CompleteFromTasks();
        run.CompleteFromPhases();

        Assert.AreEqual(OperationStatus.Failed, phase.Status, "有失败时优先级高于取消。");
    }

    // ══ 缺陷 6：连线层不可命中 → Ctrl+Click 删连线永远失效 ═══════════════════

    [TestMethod]
    public void EdgeLayer_IsHitTestVisible_SoCtrlClickCanDelete()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var vm = new PipelineCanvasViewModel();
                vm.SetNodeTypes(new NodeTypeCatalog([new MSBuildNodeType(new BuildService())]));
                var a = vm.AddNode(PipelineNodeKind.MSBuild, 10, 10);
                var b = vm.AddNode(PipelineNodeKind.MSBuild, 300, 10);
                vm.Connect(a.Id, b.Id);

                var view = new RepoForge.Views.Pipeline.PipelineCanvasView { DataContext = vm };
                var host = new Window { Content = view, Width = 800, Height = 600, ShowActivated = false };
                host.Show();
                host.UpdateLayout();

                var edgesCanvas = (Canvas)view.FindName("EdgesCanvas")!;
                Assert.IsTrue(edgesCanvas.IsHitTestVisible,
                    "父层不可命中时子元素永远不可命中 —— Ctrl+Click 删连线会变成死代码。");
                Assert.IsTrue(edgesCanvas.Children.Count > 0, "应已绘制连线。");

                var hitAreas = edgesCanvas.Children.OfType<System.Windows.Shapes.Path>()
                    .Where(p => p.Stroke is SolidColorBrush { Color.A: 0 }).ToList();
                Assert.AreEqual(1, hitAreas.Count,
                    "每条连线都应有 1 条透明粗线专门吃鼠标事件（2px 曲线太难点中）。");
                Assert.IsTrue(hitAreas[0].StrokeThickness >= 10);
                Assert.IsTrue(hitAreas[0].IsHitTestVisible);

                // 命中后要能反查到是哪条边：边 Id 放在 Tag 上，且决定逻辑只认「Ctrl + 边」
                Assert.AreEqual(vm.Edges[0].Id, hitAreas[0].Tag as string,
                    "边的 Path 必须带上边 Id，否则删不到正确的连线。");
                Assert.AreEqual(vm.Edges[0].Id, PipelineCanvasView.EdgeIdToDelete(true, hitAreas[0]));
                Assert.IsNull(PipelineCanvasView.EdgeIdToDelete(false, hitAreas[0]),
                    "不按 Ctrl 点边不能删。");
                Assert.IsNull(PipelineCanvasView.EdgeIdToDelete(true, new System.Windows.Controls.Grid { Tag = "x" }),
                    "只有边的 Path 才带边 Id。");

                host.Close();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(20)), "渲染超时。");
        Assert.IsNull(error, error?.ToString());
    }
}
