using System.IO;
using System.Text;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// <see cref="PipelineRunProjector"/> 的契约：主窗口与画布编辑器共用同一份投影实现，
/// 两条宿主路径（纯 Summary 树 / Summary 树 + 画布状态）的行为必须与原实现等价。
/// </summary>
[TestClass]
public class PipelineProjectorTests
{
    private readonly List<string> _tempDirs = [];

    private string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }
        _tempDirs.Clear();
    }

    // ── 测试替身 ────────────────────────────────────────────────────────────

    private sealed class NamedNode(string name) : IPipelineNode
    {
        public string Name => name;
        public Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
            => Task.FromResult(NodeResult.Ok());
    }

    /// <summary>编辑器宿主 + 一个已建立映射的画布节点（与 ExecuteAsync 同一条建节点路径）。</summary>
    private static (PipelineWindowViewModel Vm, PipelineNodeModel Model, IPipelineNode Node) EditorWithOneNode()
    {
        var vm = new PipelineWindowViewModel();
        vm.Canvas.Nodes.Clear();

        var model = vm.Canvas.AddNode(PipelineNodeKind.Script, 0, 0);
        var node = vm.CreateNode(model);
        Assert.IsNotNull(node, "前置条件：节点类型必须已注册（内置插件）。");
        return (vm, model, node!);
    }

    private static StepSummary Step(TaskSummary task, string stepName)
        => task.Steps.Single(s => s.StepName == stepName);

    // ── 1. 两条宿主路径对同一执行序列的投影结果完全一致 ─────────────────────

    /// <summary>
    /// 同一串回调分别喂给主窗口与编辑器的投影器：Run / Phase / Task / Step 状态必须逐项一致
    /// （任务显示名允许不同 —— 编辑器用画布显示名）。
    /// </summary>
    [TestMethod]
    public void Projector_MainAndEditor_ProjectSameSequenceToSameStatuses()
    {
        var root = NewTempDir();
        using var main = new MainViewModel(new WorkspaceService(root, NewTempDir()));
        var (editor, _, node) = EditorWithOneNode();

        var mainRun = Drive(main.SummaryProjector, node);
        var editorRun = Drive(editor.SummaryProjector, node);

        Assert.AreEqual(Describe(mainRun), Describe(editorRun),
            "主窗口与编辑器的 Summary 树状态必须完全一致。");
        Assert.AreEqual(OperationStatus.Failed, mainRun.Status,
            "前置条件：序列里有一个失败任务，整轮应判失败。");
    }

    /// <summary>喂一串覆盖全部结算方式的回调（完成 / 失败 / 取消 / 跳过 + 步骤状态）。</summary>
    private static RunSummary Drive(IPipelineSummaryCallback cb, IPipelineNode node)
    {
        var run = cb.OnRunBegin("compare");
        var phase = cb.OnPhaseBegin(run, "stage");

        var ok = cb.OnNodeBegin(phase, node, "Script", ["first", "second"]);
        cb.OnStepStatus(ok, "first", OperationStatus.Running);
        cb.OnStepStatus(ok, "first", OperationStatus.Succeeded);
        cb.OnNodeComplete(ok, success: true);   // second 仍 Pending → Skipped

        var failed = cb.OnNodeBegin(phase, node, "Script", ["only"]);
        cb.OnStepStatus(failed, "only", OperationStatus.Running);
        cb.OnNodeComplete(failed, success: false);   // Running → Failed

        var cancelled = cb.OnNodeBegin(phase, node, "Script", ["x"]);
        cb.OnNodeCancel(cancelled);

        var skipped = cb.OnNodeBegin(phase, node, "Script", ["y"]);
        cb.OnNodeSkip(skipped, "Previous node failed");

        cb.OnPhaseComplete(phase);
        cb.OnRunComplete(run);
        return run;
    }

    private static string Describe(RunSummary run)
    {
        var sb = new StringBuilder();
        sb.Append($"run={run.Status}|");
        for (int p = 0; p < run.Phases.Count; p++)
        {
            var phase = run.Phases[p];
            sb.Append($"P{p}:{phase.Status};");
            for (int t = 0; t < phase.Tasks.Count; t++)
            {
                var task = phase.Tasks[t];
                sb.Append($"T{t}:{task.Status}:{task.OperationType}");
                for (int s = 0; s < task.Steps.Count; s++)
                    sb.Append($",S{s}:{task.Steps[s].StepName}={task.Steps[s].Status}");
                sb.Append(';');
            }
        }
        return sb.ToString();
    }

    // ── 2. 编辑器画布映射 ───────────────────────────────────────────────────

    [TestMethod]
    public void EditorCanvas_CompleteTrueAndFalse_MapRunSuccessAndStopRunning()
    {
        var (vm, model, node) = EditorWithOneNode();
        var projector = vm.SummaryProjector;

        var run = projector.OnRunBegin("t");
        var phase = projector.OnPhaseBegin(run, "stage");

        var ok = projector.OnNodeBegin(phase, node, "Script", ["install"]);
        Assert.IsTrue(model.IsRunning, "节点开始后画布必须显示运行中。");
        projector.OnNodeComplete(ok, success: true);
        Assert.IsFalse(model.IsRunning, "完成后不能继续显示运行中。");
        Assert.IsTrue(model.RunSuccess);

        var failed = projector.OnNodeBegin(phase, node, "Script", ["install"]);
        Assert.IsTrue(model.IsRunning);
        projector.OnNodeComplete(failed, success: false);
        Assert.IsFalse(model.IsRunning);
        Assert.IsFalse(model.RunSuccess);
    }

    [TestMethod]
    public void EditorCanvas_CancelAndSkip_LeaveRunSuccessNeutral()
    {
        var (vm, model, node) = EditorWithOneNode();
        var projector = vm.SummaryProjector;

        var run = projector.OnRunBegin("t");
        var phase = projector.OnPhaseBegin(run, "stage");

        // 先跑出一个成功，确保「中性」不是「从未被设置」
        var ok = projector.OnNodeBegin(phase, node, "Script", ["s"]);
        projector.OnNodeComplete(ok, success: true);
        Assert.IsTrue(model.RunSuccess);

        var cancelled = projector.OnNodeBegin(phase, node, "Script", ["s"]);
        projector.OnNodeCancel(cancelled);
        Assert.IsFalse(model.IsRunning, "取消后不能停留在运行中。");
        Assert.IsNull(model.RunSuccess, "取消不是失败 —— 不能染红，也不计入失败数。");

        var ok2 = projector.OnNodeBegin(phase, node, "Script", ["s"]);
        projector.OnNodeComplete(ok2, success: true);
        Assert.IsTrue(model.RunSuccess);

        var skipped = projector.OnNodeBegin(phase, node, "Script", ["s"]);
        projector.OnNodeSkip(skipped, "Previous node failed");
        Assert.IsFalse(model.IsRunning);
        Assert.IsNull(model.RunSuccess,
            "被跳过的节点根本没执行 —— 画成失败会虚增失败数。");
    }

    [TestMethod]
    public void EditorProjector_UsesCanvasDisplayNameAsTaskLabel()
    {
        var (vm, model, node) = EditorWithOneNode();
        model.DisplayName = "Custom Canvas Label";

        var run = vm.SummaryProjector.OnRunBegin("t");
        var phase = vm.SummaryProjector.OnPhaseBegin(run, "stage");
        var task = vm.SummaryProjector.OnNodeBegin(phase, node, "Script", ["s"]);

        Assert.AreEqual("Custom Canvas Label", task.TaskLabel,
            "编辑器应使用画布显示名（默认实现用节点名，主窗口按项目名索引）。");

        // 默认投影器（主窗口路径）仍用节点名
        var plain = new PipelineRunProjector();
        var plainRun = plain.OnRunBegin("t");
        var plainPhase = plain.OnPhaseBegin(plainRun, "stage");
        var plainTask = plain.OnNodeBegin(plainPhase, node, "Script", ["s"]);
        Assert.AreEqual(node.Name, plainTask.TaskLabel);
    }

    // ── 3. 结算语义 ─────────────────────────────────────────────────────────

    [TestMethod]
    public void Projector_Complete_SkipsPendingAndFinishesRunningSteps()
    {
        var (projector, task) = StartTask("running", "pending");
        projector.OnStepStatus(task, "running", OperationStatus.Running);

        projector.OnNodeComplete(task, success: true);

        Assert.AreEqual(OperationStatus.Succeeded, Step(task, "running").Status,
            "运行中的步骤应随节点成功收尾。");
        Assert.AreEqual(OperationStatus.Skipped, Step(task, "pending").Status,
            "没上报状态的步骤停 Pending 会让树永远转圈。");
        Assert.AreEqual(OperationStatus.Succeeded, task.Status);

        var (projector2, task2) = StartTask("running", "pending");
        projector2.OnStepStatus(task2, "running", OperationStatus.Running);

        projector2.OnNodeComplete(task2, success: false);

        Assert.AreEqual(OperationStatus.Failed, Step(task2, "running").Status,
            "运行中的步骤应随节点失败收尾。");
        Assert.AreEqual(OperationStatus.Skipped, Step(task2, "pending").Status);
        Assert.AreEqual(OperationStatus.Failed, task2.Status);
    }

    [TestMethod]
    public void Projector_Cancel_MarksRunningCancelledAndPendingSkipped()
    {
        var (projector, task) = StartTask("running", "pending");
        projector.OnStepStatus(task, "running", OperationStatus.Running);

        projector.OnNodeCancel(task);

        Assert.AreEqual(OperationStatus.Cancelled, Step(task, "running").Status);
        Assert.AreEqual(OperationStatus.Skipped, Step(task, "pending").Status);
        Assert.AreEqual(OperationStatus.Cancelled, task.Status);
    }

    [TestMethod]
    public void Projector_Skip_SkipsPendingAndFailsRunningSteps()
    {
        var (projector, task) = StartTask("running", "pending");
        projector.OnStepStatus(task, "running", OperationStatus.Running);

        projector.OnNodeSkip(task, "Previous node failed");

        Assert.AreEqual(OperationStatus.Skipped, Step(task, "pending").Status);
        Assert.AreEqual(OperationStatus.Failed, Step(task, "running").Status,
            "已开跑的步骤被跳过时按失败收尾（与编辑器原行为一致），不能停在 Running。");
        Assert.AreEqual(OperationStatus.Skipped, task.Status);
    }

    private static (PipelineRunProjector Projector, TaskSummary Task) StartTask(params string[] steps)
    {
        var projector = new PipelineRunProjector();
        var run = projector.OnRunBegin("t");
        var phase = projector.OnPhaseBegin(run, "stage");
        var task = projector.OnNodeBegin(phase, new NamedNode("node"), "Script", steps);
        return (projector, task);
    }

    // ── 4. Clear() ──────────────────────────────────────────────────────────

    [TestMethod]
    public void Projector_Clear_EmptiesRunsAndActiveMappings()
    {
        var projector = new PipelineRunProjector();
        var run = projector.OnRunBegin("t");
        var phase = projector.OnPhaseBegin(run, "stage");
        var task = projector.OnNodeBegin(phase, new NamedNode("node"), "Script", ["s1"]);

        var settled = new List<NodeSettlement>();
        projector.NodeSettled += (_, _, settlement) => settled.Add(settlement);

        projector.Clear();

        Assert.AreEqual(0, projector.Runs.Count, "Clear 后运行列表必须为空。");

        // 活动步骤映射已清：迟到的步骤状态不再改动步骤（否则会串到下一轮）
        projector.OnStepStatus(task, "s1", OperationStatus.Running);
        Assert.AreEqual(OperationStatus.Pending, Step(task, "s1").Status,
            "Clear 后活动步骤映射必须清空，迟到的回调不能改动上一轮步骤。");

        // 节点映射已清：结算事件被静默跳过，且不抛异常
        projector.OnNodeComplete(task, success: true);
        Assert.AreEqual(0, settled.Count,
            "Clear 后节点映射必须清空，不应再为上一轮任务触发结算事件。");
        Assert.AreEqual(OperationStatus.Succeeded, task.Status,
            "任务本身的结算仍然有效（投影器只跳过事件）。");
    }

    // ── 5. 宿主绑定集合就是投影器集合 ───────────────────────────────────────

    [TestMethod]
    public void Hosts_SummaryEntries_IsTheProjectorRunsInstance()
    {
        var root = NewTempDir();
        using var main = new MainViewModel(new WorkspaceService(root, NewTempDir()));
        var editor = new PipelineWindowViewModel();

        Assert.AreSame(main.SummaryProjector.Runs, main.SummaryEntries,
            "主窗口的 SummaryEntries 必须直接是投影器集合（不再维护第二份）。");
        Assert.AreSame(editor.SummaryProjector.Runs, editor.SummaryEntries,
            "编辑器的 SummaryEntries 必须直接是投影器集合。");

        var mainRun = main.SummaryProjector.OnRunBegin("main");
        Assert.AreEqual(1, main.SummaryEntries.Count);
        Assert.AreSame(mainRun, main.SummaryEntries[0]);

        var editorRun = editor.SummaryProjector.OnRunBegin("editor");
        Assert.AreEqual(1, editor.SummaryEntries.Count);
        Assert.AreSame(editorRun, editor.SummaryEntries[0]);
    }
}
