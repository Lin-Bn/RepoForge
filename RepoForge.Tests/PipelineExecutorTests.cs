using RepoForge.Models;
using RepoForge.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// <see cref="PipelineExecutor"/> 的行为契约。
/// 这里是此前**完全没有测试覆盖**的环节 —— 审计发现的「取消时抛未处理异常」
/// 与「取消被上报为成功」两个缺陷都藏在这里。
/// </summary>
[TestClass]
public class PipelineExecutorTests
{
    // ── 测试替身 ────────────────────────────────────────────────────────────

    private sealed class FakeNode(string name, Func<PipelineContext, Task<NodeResult>> run) : IPipelineNode
    {
        private int _executions;

        public string Name { get; } = name;
        public int Executions => Volatile.Read(ref _executions);

        public Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
        {
            Interlocked.Increment(ref _executions);
            return run(context);
        }
    }

    /// <summary>记录每次回调，便于断言「节点到底有没有被启动 / 被如何上报」。</summary>
    private sealed class RecordingSummary : IPipelineSummaryCallback
    {
        public readonly List<string> Log = [];

        /// <summary>执行器内部创建并回填汇总的 RunSummary / PhaseSummary。</summary>
        public RunSummary? LastRun { get; private set; }
        public PhaseSummary? LastPhase { get; private set; }

        public RunSummary OnRunBegin(string runLabel)
        {
            var run = new RunSummary(1, runLabel);
            run.Start();
            LastRun = run;
            return run;
        }

        public PhaseSummary OnPhaseBegin(RunSummary run, string phaseName)
        {
            var phase = new PhaseSummary(phaseName);
            run.Phases.Add(phase);
            phase.Start();
            LastPhase = phase;
            return phase;
        }

        public TaskSummary OnNodeBegin(PhaseSummary phase, IPipelineNode node, string operationType, IEnumerable<string> stepNames)
        {
            var task = new TaskSummary(node.Name, operationType);
            foreach (var s in stepNames) task.Steps.Add(new StepSummary(s));
            phase.Tasks.Add(task);
            return task;
        }

        public void OnStepStatus(TaskSummary task, string stepName, OperationStatus status) { }

        public void OnNodeComplete(TaskSummary task, bool success)
        {
            task.Complete(success);
            Log.Add($"{task.TaskLabel}:{(success ? "ok" : "fail")}");
        }

        public void OnNodeCancel(TaskSummary task)
        {
            task.Cancel();
            Log.Add($"{task.TaskLabel}:cancelled");
        }

        public void OnNodeSkip(TaskSummary task, string? reason = null)
        {
            task.Skip(reason);
            Log.Add($"{task.TaskLabel}:skipped({reason ?? ""})");
        }

        /// <summary>阶段结束时的钩子（用来模拟“阶段之间”发生的取消）。</summary>
        public Action<PhaseSummary>? PhaseCompleteCallback { get; set; }

        public void OnPhaseComplete(PhaseSummary phase)
        {
            phase.CompleteFromTasks();
            PhaseCompleteCallback?.Invoke(phase);
        }

        public void OnRunComplete(RunSummary run) => run.CompleteFromPhases();
    }

    // ── 取消安全 ────────────────────────────────────────────────────────────

    [TestMethod]
    public void Cancel_WhileNodesWaitOnSemaphore_DoesNotThrowAndLeavesNoNodePending()
    {
        // 有界并行 + 取消：排在信号量上的节点会让 WaitAsync 抛 OperationCanceledException，
        // 必须就地拦下，否则会沿 Task.WhenAll 逃逸成「未处理异常」对话框
        var release = new TaskCompletionSource();
        var nodes = new List<IPipelineNode>
        {
            new FakeNode("n0", async _ => { await release.Task; return NodeResult.Ok(); }),
            new FakeNode("n1", _ => Task.FromResult(NodeResult.Ok())),
            new FakeNode("n2", _ => Task.FromResult(NodeResult.Ok())),
            new FakeNode("n3", _ => Task.FromResult(NodeResult.Ok()))
        };
        var stage = new PipelineStage("s", nodes)
        {
            ExecutionMode = StageExecutionMode.ParallelBounded,
            MaxParallelism = 1
        };

        var summary = new RecordingSummary();
        using var cts = new CancellationTokenSource();
        var runTask = new PipelineExecutor(summary).RunAsync(
            new PipelineDefinition("p", [stage]), _ => { }, cts.Token);

        // 等 n0 真正开始（占据唯一的信号量槽）
        SpinWait.SpinUntil(() => ((FakeNode)nodes[0]).Executions == 1, TimeSpan.FromSeconds(5));

        cts.Cancel();
        release.SetResult();

        Assert.IsTrue(runTask.Wait(TimeSpan.FromSeconds(5)), "取消后 RunAsync 必须正常完成而不是抛异常。");
        Assert.IsFalse(runTask.Result, "被取消的运行不能返回成功。");

        var tasks = summary.Log;
        Assert.AreEqual(1, tasks.Count(l => l.StartsWith("n0:")), "n0 应被上报一次。");
        Assert.AreEqual(1, tasks.Count(l => l.StartsWith("n1:")), "排在信号量上的 n1 也必须被上报（此前会永远 Pending）。");
        Assert.AreEqual(1, tasks.Count(l => l.StartsWith("n2:")));
        Assert.AreEqual(1, tasks.Count(l => l.StartsWith("n3:")));
    }

    [TestMethod]
    public void Cancel_MidRun_ReportsCancelledInsteadOfSucceeded()
    {
        var release = new TaskCompletionSource();
        var node = new FakeNode("n0", async _ => { await release.Task; return NodeResult.Ok(); });
        var summary = new RecordingSummary();

        using var cts = new CancellationTokenSource();
        var runTask = new PipelineExecutor(summary).RunAsync(
            new PipelineDefinition("p", [new PipelineStage("s", [node])]), _ => { }, cts.Token);

        SpinWait.SpinUntil(() => node.Executions == 1, TimeSpan.FromSeconds(5));
        cts.Cancel();
        release.SetResult();

        Assert.IsTrue(runTask.Wait(TimeSpan.FromSeconds(5)));
        Assert.IsFalse(runTask.Result, "取消的运行不能返回成功。");

        Assert.AreEqual("n0:cancelled", summary.Log.Single());
        Assert.AreEqual(OperationStatus.Cancelled, summary.LastPhase!.Status,
            "节点被取消时阶段不应显示为 ✘ 失败。");
        Assert.AreEqual(OperationStatus.Cancelled, summary.LastRun!.Status,
            "被取消的运行必须显示为 ⏹ 而不是 ✔。");
    }

    [TestMethod]
    public void CancelledBeforeStart_SkipsEverythingAndDoesNotReportSuccess()
    {
        var node = new FakeNode("n0", _ => Task.FromResult(NodeResult.Ok()));
        var summary = new RecordingSummary();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = new PipelineExecutor(summary)
            .RunAsync(new PipelineDefinition("p", [new PipelineStage("s", [node])]), _ => { }, cts.Token)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result, "未执行任何节点不能算成功。");
        Assert.AreEqual(0, node.Executions, "已取消时不应执行任何节点。");
        StringAssert.StartsWith(summary.Log.Single(), "n0:skipped");
    }

    [TestMethod]
    public void Cancel_DoesNotFailTheStage_SequenceCancelledMidWay()
    {
        var release = new TaskCompletionSource();
        var nodes = new List<IPipelineNode>
        {
            new FakeNode("n0", async _ => { await release.Task; return NodeResult.Ok(); }),
            new FakeNode("n1", _ => Task.FromResult(NodeResult.Ok())),
        };
        var summary = new RecordingSummary();
        using var cts = new CancellationTokenSource();

        var runTask = new PipelineExecutor(summary).RunAsync(
            new PipelineDefinition("p", [new PipelineStage("s", nodes)]), _ => { }, cts.Token);

        SpinWait.SpinUntil(() => ((FakeNode)nodes[0]).Executions == 1, TimeSpan.FromSeconds(5));
        cts.Cancel();
        release.SetResult();

        Assert.IsTrue(runTask.Wait(TimeSpan.FromSeconds(5)));
        Assert.IsFalse(runTask.Result);
        Assert.AreEqual(0, ((FakeNode)nodes[1]).Executions, "取消后不应再启动后续节点。");
        StringAssert.StartsWith(summary.Log.Last(), "n1:skipped");
    }

    [TestMethod]
    public void Cancel_BetweenStages_WithOnlySkippedNodesLeft_StillReportsTheRunAsCancelled()
    {
        // 回归：取消发生在「阶段 1 已成功、阶段 2 还没开始」之间时，
        // 没有任何节点被标记为 Cancelled（只有 Skipped），阶段聚合只看到 Succeeded，
        // 于是整个被取消的运行会被渲染成 ✔（与 RunAsync 返回的 false、运行历史矛盾）。
        using var cts = new CancellationTokenSource();
        var first = new PipelineStage("s1", [new FakeNode("n0", _ => Task.FromResult(NodeResult.Ok()))]);
        var second = new PipelineStage("s2", [new FakeNode("n1", _ => Task.FromResult(NodeResult.Ok()))]);
        var summary = new RecordingSummary();
        var phasesSeen = 0;
        summary.PhaseCompleteCallback = _ => { if (++phasesSeen == 1) cts.Cancel(); };

        var result = new PipelineExecutor(summary).RunAsync(
                new PipelineDefinition("p", [first, second]), _ => { }, cts.Token)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result);
        var phases = summary.LastRun!.Phases;
        Assert.AreEqual(OperationStatus.Succeeded, phases[0].Status);
        Assert.AreEqual(OperationStatus.Skipped, phases[1].Status,
            "未启动的阶段内部一个节点都没跑，阶段自己是 ⏭。");
        Assert.AreEqual(OperationStatus.Cancelled, summary.LastRun.Status,
            "取消必须压过聚合结果：运行不能显示为 ✔。");
    }

    // ── ContinueOnFailure ──────────────────────────────────────────────────

    private static PipelineStage FailingParallelStage(bool continueOnFailure, out List<IPipelineNode> nodes)
    {
        nodes =
        [
            new FakeNode("n0", _ => Task.FromResult(NodeResult.Fail("boom"))),
            new FakeNode("n1", _ => Task.FromResult(NodeResult.Ok())),
            new FakeNode("n2", _ => Task.FromResult(NodeResult.Ok()))
        ];
        return new PipelineStage("s", nodes)
        {
            ExecutionMode = StageExecutionMode.ParallelBounded,
            MaxParallelism = 1,
            ContinueOnFailure = continueOnFailure
        };
    }

    [TestMethod]
    public void Parallel_ContinueOnFailureFalse_DoesNotStartNodesAfterAFailure()
    {
        var stage = FailingParallelStage(continueOnFailure: false, out var nodes);
        var summary = new RecordingSummary();

        var result = new PipelineExecutor(summary)
            .RunAsync(new PipelineDefinition("p", [stage]), _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result);
        Assert.AreEqual(1, ((FakeNode)nodes[0]).Executions);
        Assert.AreEqual(0, ((FakeNode)nodes[1]).Executions, "默认（不继续）时后续节点不应启动。");
        Assert.AreEqual(0, ((FakeNode)nodes[2]).Executions);
        Assert.AreEqual(2, summary.Log.Count(l => l.Contains("Previous node failed")),
            "未启动的节点应被标记为跳过并给出原因。");
    }

    [TestMethod]
    public void Parallel_ContinueOnFailureTrue_StillRunsEveryNode()
    {
        var stage = FailingParallelStage(continueOnFailure: true, out var nodes);
        var summary = new RecordingSummary();

        var result = new PipelineExecutor(summary)
            .RunAsync(new PipelineDefinition("p", [stage]), _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result, "有节点失败，阶段仍应返回失败。");
        Assert.AreEqual(1, ((FakeNode)nodes[0]).Executions);
        Assert.AreEqual(1, ((FakeNode)nodes[1]).Executions, "ContinueOnFailure=true 时其余节点必须照常执行。");
        Assert.AreEqual(1, ((FakeNode)nodes[2]).Executions);
    }

    [TestMethod]
    public void Sequential_ContinueOnFailureTrue_KeepsGoingAfterAFailure()
    {
        var nodes = new List<IPipelineNode>
        {
            new FakeNode("n0", _ => Task.FromResult(NodeResult.Fail("boom"))),
            new FakeNode("n1", _ => Task.FromResult(NodeResult.Ok()))
        };
        var stage = new PipelineStage("s", nodes) { ContinueOnFailure = true };

        var result = new PipelineExecutor(new RecordingSummary())
            .RunAsync(new PipelineDefinition("p", [stage]), _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result);
        Assert.AreEqual(1, ((FakeNode)nodes[1]).Executions);
    }

    // ── 节点自身取消 ≠ 流水线取消 ───────────────────────────────────────────

    [TestMethod]
    public void NodeThrowingItsOwnCancellation_IsReportedAsFailure()
    {
        var node = new FakeNode("n0", _ =>
            Task.FromException<NodeResult>(new OperationCanceledException("inner timeout")));
        var summary = new RecordingSummary();

        var result = new PipelineExecutor(summary)
            .RunAsync(new PipelineDefinition("p", [new PipelineStage("s", [node])]), _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result);
        Assert.AreEqual("n0:fail", summary.Log.Single(),
            "流水线未被取消时，节点抛出的 OCE 应算失败而不是「已取消」。");
    }

    [TestMethod]
    public void NodeThrowing_IsReportedAsFailureAndKeepsTheRunGoingForOtherNodes()
    {
        var outputs = new List<string>();
        var nodes = new List<IPipelineNode>
        {
            new FakeNode("bad", _ => throw new InvalidOperationException("kaboom")),
            new FakeNode("good", _ => Task.FromResult(NodeResult.Ok()))
        };
        var stage = new PipelineStage("s", nodes) { ContinueOnFailure = true };
        var summary = new RecordingSummary();

        var result = new PipelineExecutor(summary)
            .RunAsync(new PipelineDefinition("p", [stage]), outputs.Add, CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result);
        Assert.AreEqual(1, ((FakeNode)nodes[1]).Executions);
        Assert.IsTrue(outputs.Any(l => l.Contains("threw an exception")), "异常应输出到日志。");
        CollectionAssert.Contains(summary.Log, "bad:fail");
    }

    // ── 阶段/运行汇总 ──────────────────────────────────────────────────────

    [TestMethod]
    public void CancelledBeforeStart_NothingExecuted_RunIsNotReportedAsSucceeded()
    {
        // 取消后什么都没跑：运行汇总不得显示 ✔（否则运行历史会记成一次成功）
        var node = new FakeNode("n0", _ => Task.FromResult(NodeResult.Ok()));
        var summary = new RecordingSummary();

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = new PipelineExecutor(summary).RunAsync(
                new PipelineDefinition("p", [new PipelineStage("s", [node])]), _ => { }, cts.Token)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result);
        Assert.AreEqual(OperationStatus.Skipped, summary.LastPhase!.Status);
        // 阶段内部「一个都没执行」→ ⏭；但整个运行是被取消的 → 运行级显示 ⏹（取消优先）
        Assert.AreEqual(OperationStatus.Cancelled, summary.LastRun!.Status,
            "被取消的运行必须显示为 ⏹，而不是 ✔。");
    }

    [TestMethod]
    public void FailingStage_SkipsSubsequentStagesAndFailsTheRun()
    {
        var failing = new FakeNode("bad", _ => Task.FromResult(NodeResult.Fail("boom")));
        var later = new FakeNode("later", _ => Task.FromResult(NodeResult.Ok()));
        var summary = new RecordingSummary();

        var result = new PipelineExecutor(summary).RunAsync(
                new PipelineDefinition("p",
                [
                    new PipelineStage("s1", [failing]),
                    new PipelineStage("s2", [later])
                ]), _ => { }, CancellationToken.None)
            .GetAwaiter().GetResult();

        Assert.IsFalse(result);
        Assert.AreEqual(0, later.Executions, "前一阶段失败后不应再执行后续阶段。");
        StringAssert.StartsWith(summary.Log.Last(), "later:skipped");
        Assert.AreEqual(OperationStatus.Failed, summary.LastRun!.Status);
    }
}
