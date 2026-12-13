using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Plugins;
using RepoForge.Plugins.Build;
using RepoForge.Plugins.Script;
using RepoForge.Services;
using RepoForge.ViewModels.Pipeline;

namespace RepoForge.Tests;

/// <summary>
/// 覆盖补充：执行内核、画布拓扑、节点配置迁移、插件目录中此前缺少断言的行为。
/// <para>
/// 约束：只用假节点 / 内存对象，不启动 msbuild / git / 子进程；
/// <see cref="NodeConfigRegistry"/> 等全局注册表只登记 <c>Test.Coverage.</c> 前缀的判别符，
/// 并在 finally 里注销，保证用例之间互不污染。
/// </para>
/// </summary>
[TestClass]
public class CoveragePipelineTests
{
    // ══════════════════════════════════════════════════════════════════════
    // 测试替身
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>可控执行时机的节点：并发计数、阻塞与日志都在测试里决定。</summary>
    private sealed class ProbeNode : IPipelineNode
    {
        private readonly Func<PipelineContext, NodeExecutionEvents?, Task<NodeResult>> _run;
        private readonly Action<string>? _trace;
        private int _executions;

        public ProbeNode(
            string name,
            Func<PipelineContext, NodeExecutionEvents?, Task<NodeResult>> run,
            Action<string>? trace = null)
        {
            Name = name;
            _run = run;
            _trace = trace;
        }

        public string Name { get; }

        public int Executions => Volatile.Read(ref _executions);

        public Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
        {
            Interlocked.Increment(ref _executions);
            _trace?.Invoke($"exec:{Name}");
            return _run(context, events);
        }
    }

    /// <summary>线程安全的 Summary 记录器：并行阶段会在多个线程上回调。</summary>
    private sealed class RecordingSummary : IPipelineSummaryCallback
    {
        private readonly object _gate = new();
        private readonly List<string> _events = [];
        private readonly List<(string Task, string Step, OperationStatus Status)> _steps = [];

        public IReadOnlyList<string> Events
        {
            get { lock (_gate) return [.. _events]; }
        }

        public IReadOnlyList<(string Task, string Step, OperationStatus Status)> Steps
        {
            get { lock (_gate) return [.. _steps]; }
        }

        public RunSummary? LastRun { get; private set; }
        public string? LastOperationType { get; private set; }
        public List<string> LastStepNames { get; private set; } = [];

        public void Record(string entry)
        {
            lock (_gate) _events.Add(entry);
        }

        public RunSummary OnRunBegin(string runLabel)
        {
            var run = new RunSummary(1, runLabel);
            run.Start();
            LastRun = run;
            Record("run-begin");
            return run;
        }

        public PhaseSummary OnPhaseBegin(RunSummary run, string phaseName)
        {
            var phase = new PhaseSummary(phaseName);
            run.Phases.Add(phase);
            Record($"phase-begin:{phaseName}");
            return phase;
        }

        public TaskSummary OnNodeBegin(PhaseSummary phase, IPipelineNode node, string operationType,
            IEnumerable<string> stepNames)
        {
            var task = new TaskSummary(node.Name, operationType);
            var names = stepNames.ToList();
            foreach (var name in names)
                task.Steps.Add(new StepSummary(name));
            phase.Tasks.Add(task);

            LastOperationType = operationType;
            LastStepNames = names;
            Record($"node-begin:{node.Name}");
            return task;
        }

        public void OnStepStatus(TaskSummary task, string stepName, OperationStatus status)
        {
            lock (_gate)
            {
                _steps.Add((task.TaskLabel, stepName, status));
                _events.Add($"step:{task.TaskLabel}:{stepName}:{status}");
            }
        }

        public void OnNodeComplete(TaskSummary task, bool success)
        {
            task.Complete(success);
            Record($"node-complete:{task.TaskLabel}:{(success ? "ok" : "fail")}");
        }

        public void OnNodeCancel(TaskSummary task)
        {
            task.Cancel();
            Record($"node-cancel:{task.TaskLabel}");
        }

        public void OnNodeSkip(TaskSummary task, string? reason = null)
        {
            task.Skip(reason);
            Record($"node-skip:{task.TaskLabel}");
        }

        public void OnPhaseComplete(PhaseSummary phase)
        {
            phase.CompleteFromTasks();
            Record($"phase-complete:{phase.PhaseName}");
        }

        public void OnRunComplete(RunSummary run)
        {
            run.CompleteFromPhases();
            Record("run-complete");
        }
    }

    /// <summary>同时声明操作类型与步骤名的节点，用于验证执行器是否把它们传给 Summary。</summary>
    private sealed class AnnotatedNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
    {
        private int _executions;

        public string Name => "annotated";
        public string OperationType => "Coverage.Operation";
        public IEnumerable<string> StepNames => ["step-one", "step-two"];
        public int Executions => Volatile.Read(ref _executions);

        public Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
        {
            Interlocked.Increment(ref _executions);
            return Task.FromResult(NodeResult.Ok());
        }
    }

    /// <summary>等待完成，超过 5 秒即失败（避免调度缺陷把测试挂死）。</summary>
    private static async Task<T> AwaitWithin<T>(Task<T> task, string because)
    {
        var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.AreSame(task, finished, because);
        return await task;
    }

    // ══════════════════════════════════════════════════════════════════════
    // 1. 执行内核
    // ══════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task ParallelBounded_NeverRunsMoreThanMaxParallelism()
    {
        const int total = 5;
        const int limit = 2;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        var maxActive = 0;

        var nodes = Enumerable.Range(0, total).Select(i => new ProbeNode($"n{i}", async (_, _) =>
        {
            var now = Interlocked.Increment(ref active);
            int seen;
            while ((seen = Volatile.Read(ref maxActive)) < now &&
                   Interlocked.CompareExchange(ref maxActive, now, seen) != seen)
            {
            }

            await gate.Task;
            Interlocked.Decrement(ref active);
            return NodeResult.Ok();
        })).ToList();

        var stage = new PipelineStage("s", nodes)
        {
            ExecutionMode = StageExecutionMode.ParallelBounded,
            MaxParallelism = limit
        };

        var run = new PipelineExecutor(new RecordingSummary())
            .RunAsync(new PipelineDefinition("p", [stage]), _ => { }, CancellationToken.None);

        Assert.IsTrue(
            SpinWait.SpinUntil(() => Volatile.Read(ref active) >= limit, TimeSpan.FromSeconds(5)),
            "有界并行应在 5 秒内启动到上限个节点。");

        // 给调度器一个机会去（错误地）启动第 3 个节点。
        await Task.Delay(100);
        Assert.AreEqual(limit, Volatile.Read(ref maxActive),
            $"MaxParallelism={limit} 时同时运行的节点数不得超过 {limit}，否则有界并发形同虚设。");

        gate.SetResult();
        Assert.IsTrue(await AwaitWithin(run, "有界并行应在所有节点完成后返回。"),
            "所有节点都成功时运行应返回成功。");

        Assert.AreEqual(total, nodes.Sum(n => n.Executions),
            "被信号量排队的节点最终也必须执行一次。");
        Assert.IsTrue(Volatile.Read(ref maxActive) <= limit,
            "整个运行过程中观测到的并发峰值都不得突破上限。");
    }

    [TestMethod]
    public async Task Stages_RunStrictlyInSequence()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();

        var first = new ProbeNode("first",
            async (_, _) => { await release.Task; return NodeResult.Ok(); }, order.Add);
        var second = new ProbeNode("second",
            (_, _) => Task.FromResult(NodeResult.Ok()), order.Add);

        var run = new PipelineExecutor(new RecordingSummary()).RunAsync(
            new PipelineDefinition("p",
            [
                new PipelineStage("s1", [first]),
                new PipelineStage("s2", [second])
            ]),
            _ => { }, CancellationToken.None);

        Assert.IsTrue(SpinWait.SpinUntil(() => first.Executions == 1, TimeSpan.FromSeconds(5)),
            "第一阶段节点应在 5 秒内启动。");

        await Task.Delay(100);
        Assert.AreEqual(0, second.Executions,
            "前一阶段的节点尚未完成时，后一阶段的节点不得启动（阶段间严格串行）。");

        release.SetResult();
        Assert.IsTrue(await AwaitWithin(run, "阶段串行执行应在 5 秒内结束。"));

        CollectionAssert.AreEqual(new[] { "exec:first", "exec:second" }, order,
            "第二阶段的节点必须在前一阶段结束之后才开始（顺序错误会让有依赖的模板读到旧数据）。");
    }

    [TestMethod]
    public async Task SummaryCallbacks_RegisterEverythingBeforeExecutingThenCompleteInOrder()
    {
        var summary = new RecordingSummary();
        var a = new ProbeNode("a", (_, _) => Task.FromResult(NodeResult.Ok()), summary.Record);
        var b = new ProbeNode("b", (_, _) => Task.FromResult(NodeResult.Ok()), summary.Record);
        var c = new ProbeNode("c", (_, _) => Task.FromResult(NodeResult.Ok()), summary.Record);

        var ok = await AwaitWithin(new PipelineExecutor(summary).RunAsync(
            new PipelineDefinition("p",
            [
                new PipelineStage("s1", [a, b]),
                new PipelineStage("s2", [c])
            ]),
            _ => { }, CancellationToken.None), "简单流水线应在 5 秒内完成。");

        Assert.IsTrue(ok);
        CollectionAssert.AreEqual(new[]
        {
            "run-begin",
            "phase-begin:s1",
            "node-begin:a",
            "node-begin:b",
            "phase-begin:s2",
            "node-begin:c",
            "exec:a",
            "node-complete:a:ok",
            "exec:b",
            "node-complete:b:ok",
            "phase-complete:s1",
            "exec:c",
            "node-complete:c:ok",
            "phase-complete:s2",
            "run-complete"
        }, summary.Events.ToArray(),
        "Summary 必须先把所有阶段/节点预注册为 Pending，再按阶段顺序执行并逐层完成；"
        + "顺序错乱会让树上出现“边跑边长节点”或“节点已完成但阶段未完成”。");

        Assert.AreEqual(OperationStatus.Succeeded, summary.LastRun!.Status,
            "全部节点成功后运行汇总应为 ✔。");
    }

    [TestMethod]
    public async Task Executor_ForwardsOperationTypeAndStepNamesToSummary()
    {
        var annotatedSummary = new RecordingSummary();
        var annotated = new AnnotatedNode();

        await AwaitWithin(new PipelineExecutor(annotatedSummary).RunAsync(
            new PipelineDefinition("p", [new PipelineStage("s", [annotated])]),
            _ => { }, CancellationToken.None), "带注解的节点应在 5 秒内完成。");

        Assert.AreEqual("Coverage.Operation", annotatedSummary.LastOperationType,
            "IOperationTypeProvider.OperationType 必须传给 Summary，否则分类会退化成默认的 Script。");
        CollectionAssert.AreEqual(new[] { "step-one", "step-two" }, annotatedSummary.LastStepNames,
            "IStepNamesProvider.StepNames 必须用于预填步骤行。");

        var plainSummary = new RecordingSummary();
        var plain = new ProbeNode("plain", (_, _) => Task.FromResult(NodeResult.Ok()));

        await AwaitWithin(new PipelineExecutor(plainSummary).RunAsync(
            new PipelineDefinition("p", [new PipelineStage("s", [plain])]),
            _ => { }, CancellationToken.None), "普通节点应在 5 秒内完成。");

        Assert.AreEqual("Script", plainSummary.LastOperationType,
            "未实现 IOperationTypeProvider 的节点应回退为 Script。");
        CollectionAssert.AreEqual(new[] { "plain" }, plainSummary.LastStepNames,
            "未实现 IStepNamesProvider 的节点应只有一行（节点名）。");
    }

    [TestMethod]
    public async Task NodeStepEvents_AreForwardedToSummaryInOrder()
    {
        var summary = new RecordingSummary();
        var node = new ProbeNode("stepper", (_, events) =>
        {
            events!.StepRunning("compile");
            events.StepSucceeded("compile");
            return Task.FromResult(NodeResult.Ok());
        });

        var ok = await AwaitWithin(new PipelineExecutor(summary).RunAsync(
            new PipelineDefinition("p", [new PipelineStage("s", [node])]),
            _ => { }, CancellationToken.None), "节点步骤回调应在 5 秒内完成。");

        Assert.IsTrue(ok);
        CollectionAssert.AreEqual(new[]
        {
            ("stepper", "compile", OperationStatus.Running),
            ("stepper", "compile", OperationStatus.Succeeded)
        }, summary.Steps.ToArray(),
        "NodeExecutionEvents 的步骤状态必须按调用顺序转发给 Summary，否则步骤行不会变色。");
    }

    [TestMethod]
    public async Task ParallelMode_StartsEveryNodeConcurrently()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nodes = Enumerable.Range(0, 4)
            .Select(i => new ProbeNode($"n{i}",
                async (_, _) => { await gate.Task; return NodeResult.Ok(); }))
            .ToList();

        var run = new PipelineExecutor(new RecordingSummary()).RunAsync(
            new PipelineDefinition("p",
            [
                new PipelineStage("s", nodes) { ExecutionMode = StageExecutionMode.Parallel }
            ]),
            _ => { }, CancellationToken.None);

        Assert.IsTrue(SpinWait.SpinUntil(() => nodes.All(n => n.Executions == 1), TimeSpan.FromSeconds(5)),
            "Parallel（无界）模式应同时启动所有节点，而不是像有界模式那样排队。");

        gate.SetResult();
        Assert.IsTrue(await AwaitWithin(run, "无界并行应在 5 秒内完成。"));
        Assert.AreEqual(4, nodes.Sum(n => n.Executions));
    }

    // ══════════════════════════════════════════════════════════════════════
    // 2. 画布拓扑与序列化
    // ══════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void TopologicalStages_MultipleRootsAndAnIsolatedNode_ShareTheFirstWave()
    {
        var vm = new PipelineCanvasViewModel();
        var rootA = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        var rootB = vm.AddNode(PipelineNodeKind.MSBuild, 180, 0);
        var isolated = vm.AddNode(PipelineNodeKind.Script, 0, 160);
        var dependent = vm.AddNode(PipelineNodeKind.Script, 180, 160);

        Assert.IsNotNull(vm.Connect(rootA.Id, dependent.Id), "前置条件：A → D 连线应建立。");

        var stages = vm.TopologicalStages(out var unordered);

        Assert.AreEqual(0, unordered.Count, "这个图没有环，不应有节点被判为无法排序。");
        Assert.AreEqual(2, stages.Count,
            "两个无依赖的根和一个孤立节点应同在第 0 层，只有 D 需要进入第 1 层。");
        CollectionAssert.AreEquivalent(
            new[] { rootA.Id, rootB.Id, isolated.Id },
            stages[0].Select(n => n.Id).ToArray(),
            "第 0 层应包含所有入度为 0 的节点（含完全没有连线的孤立节点）。");
        CollectionAssert.AreEquivalent(
            new[] { dependent.Id },
            stages[1].Select(n => n.Id).ToArray(),
            "D 只依赖 A，应排在第 1 层。");
    }

    [TestMethod]
    public void TopologicalStages_WithoutEdges_KeepsEveryNodeInASingleWave()
    {
        var vm = new PipelineCanvasViewModel();
        vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        vm.AddNode(PipelineNodeKind.Script, 180, 0);
        vm.AddNode(PipelineNodeKind.VersionRead, 360, 0);

        var stages = vm.TopologicalStages(out var unordered);

        Assert.AreEqual(1, stages.Count, "没有任何连线时所有节点应同属一个阶段。");
        Assert.AreEqual(3, stages[0].Count);
        Assert.AreEqual(0, unordered.Count);

        var emptyStages = new PipelineCanvasViewModel().TopologicalStages(out var noUnordered);

        Assert.AreEqual(0, emptyStages.Count, "空画布不应产生空阶段。");
        Assert.AreEqual(0, noUnordered.Count);
    }

    [TestMethod]
    public void Connect_RejectsSelfLoopsAndDuplicateEdges()
    {
        var vm = new PipelineCanvasViewModel();
        var a = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        var b = vm.AddNode(PipelineNodeKind.MSBuild, 200, 0);

        Assert.IsNull(vm.Connect(a.Id, a.Id), "自连会让节点成为自己的前置，必须拒绝。");
        Assert.IsNull(vm.Connect(b.Id, b.Id), "任何节点都不允许自连。");

        var edge = vm.Connect(a.Id, b.Id);

        Assert.IsNotNull(edge, "合法的 A → B 连线应建立。");
        Assert.IsNull(vm.Connect(a.Id, b.Id),
            "同一对节点的重复边应被拒绝——重复边会让入度被计两次，进而被误判成环。");
        Assert.AreEqual(1, vm.Edges.Count, "被拒绝的连线不得留在 Edges 里。");
        Assert.AreEqual(a.Id, edge!.SourceNodeId);
        Assert.AreEqual(b.Id, edge.TargetNodeId);
    }

    [TestMethod]
    public void DeleteSelected_RemovesOnlyItsIncidentEdges()
    {
        var vm = new PipelineCanvasViewModel();
        var a = vm.AddNode(PipelineNodeKind.MSBuild, 0, 0);
        var b = vm.AddNode(PipelineNodeKind.Script, 200, 0);
        var c = vm.AddNode(PipelineNodeKind.Script, 400, 0);
        var d = vm.AddNode(PipelineNodeKind.Script, 600, 0);
        vm.Connect(a.Id, b.Id);
        vm.Connect(c.Id, d.Id);
        vm.SelectedNode = b;

        vm.DeleteSelected();

        CollectionAssert.AreEquivalent(
            new[] { a.Id, c.Id, d.Id },
            vm.Nodes.Select(n => n.Id).ToArray(),
            "只应删除选中的节点 b。");
        Assert.AreEqual(1, vm.Edges.Count, "只有与 b 相连的边才应被删除。");
        Assert.AreEqual(c.Id, vm.Edges[0].SourceNodeId);
        Assert.AreEqual(d.Id, vm.Edges[0].TargetNodeId);
        Assert.IsNull(vm.SelectedNode, "删除后选中项应清空。");
    }

    [TestMethod]
    public void FromModel_ClonesNodesAndEdges_SoCanvasEditsDoNotMutateTheModel()
    {
        var model = new PipelineCanvasModel
        {
            TemplateName = "Coverage",
            Nodes =
            [
                new PipelineNodeModel
                {
                    Id = "n1",
                    Kind = PipelineNodeKind.Script,
                    DisplayName = "Original",
                    X = 10,
                    Y = 20,
                    Config = new ScriptNodeConfig
                    {
                        NodeTypeId = "Script",
                        ScriptPath = @"C:\repo\a.ps1",
                        Arguments = "--fast",
                        ProjectPaths = [@"C:\repo\a.csproj"]
                    }
                },
                new PipelineNodeModel
                {
                    Id = "n2",
                    Kind = PipelineNodeKind.Script,
                    DisplayName = "Second",
                    X = 200,
                    Y = 20,
                    Config = new ScriptNodeConfig { NodeTypeId = "Script", ScriptPath = @"C:\repo\b.ps1" }
                }
            ],
            Edges = [new PipelineEdgeModel { Id = "e1", SourceNodeId = "n1", TargetNodeId = "n2" }]
        };

        var vm = new PipelineCanvasViewModel();
        vm.SetNodeTypes(new NodeTypeCatalog([new ScriptNodeType()]));
        vm.FromModel(model);

        Assert.AreEqual(2, vm.Nodes.Count);
        Assert.AreNotSame(model.Nodes[0], vm.Nodes[0],
            "FromModel 必须克隆节点，否则画布上的拖拽会直接改写调用方持有的模型。");
        Assert.AreNotSame(model.Nodes[0].Config, vm.Nodes[0].Config,
            "配置对象同样必须克隆。");
        Assert.AreEqual("e1", vm.Edges[0].Id, "连线 Id 应保留。");
        Assert.AreNotSame(model.Edges[0], vm.Edges[0], "连线也应复制而非共享引用。");

        // 修改画布侧的一切可变状态
        var canvasConfig = (ScriptNodeConfig)vm.Nodes[0].Config!;
        canvasConfig.ScriptPath = @"C:\repo\changed.ps1";
        canvasConfig.ProjectPaths.Add(@"C:\repo\other.csproj");
        vm.Nodes[0].DisplayName = "Changed";
        vm.Nodes[0].X = 999;
        vm.Edges.Add(new PipelineEdgeModel { SourceNodeId = "n1", TargetNodeId = "n2" });

        var modelConfig = (ScriptNodeConfig)model.Nodes[0].Config!;
        Assert.AreEqual(@"C:\repo\a.ps1", modelConfig.ScriptPath,
            "修改画布克隆不得污染原模型的配置。");
        Assert.AreEqual(1, modelConfig.ProjectPaths.Count,
            "集合也必须深拷贝，否则两边共享同一个 List。");
        Assert.AreEqual("Original", model.Nodes[0].DisplayName);
        Assert.AreEqual(10.0, model.Nodes[0].X);
        Assert.AreEqual(1, model.Edges.Count, "画布新增的连线不得回写到模型。");
        Assert.AreEqual(2, vm.Edges.Count);
    }

    [TestMethod]
    public void SerializeToJson_RoundTripsNodesEdgesViewportAndRunSettings()
    {
        var catalog = new NodeTypeCatalog([new ScriptNodeType()]);
        var vm = new PipelineCanvasViewModel();
        vm.SetNodeTypes(catalog);

        var a = vm.AddNode(PipelineNodeKind.Script, 12.5, 34.5);
        var b = vm.AddNode(PipelineNodeKind.Script, 210, 90);
        ((ScriptNodeConfig)a.Config!).ScriptPath = @"C:\repo\a.ps1";
        ((ScriptNodeConfig)b.Config!).Arguments = "--full";
        var edge = vm.Connect(a.Id, b.Id);
        Assert.IsNotNull(edge, "前置条件：两点之间应能连线。");

        vm.TemplateName = "Coverage Template";
        vm.ViewportX = -120.5;
        vm.ViewportY = 240.25;
        vm.Zoom = 1.5;
        vm.ExecutionMode = StageExecutionMode.ParallelBounded;
        vm.MaxParallelism = 3;
        vm.ContinueOnFailure = true;

        var json = vm.SerializeToJson();

        var reloaded = new PipelineCanvasViewModel();
        reloaded.SetNodeTypes(catalog);
        reloaded.DeserializeFromJson(json);

        Assert.AreEqual(2, reloaded.Nodes.Count);
        CollectionAssert.AreEqual(
            new[] { a.Id, b.Id },
            reloaded.Nodes.Select(n => n.Id).ToArray(),
            "节点 Id 与顺序必须保留（连线按 Id 引用节点）。");
        Assert.AreEqual(1, reloaded.Edges.Count);
        Assert.AreEqual(edge!.Id, reloaded.Edges[0].Id, "连线 Id 应往返保留。");
        Assert.AreEqual(a.Id, reloaded.Edges[0].SourceNodeId);
        Assert.AreEqual(b.Id, reloaded.Edges[0].TargetNodeId);

        Assert.AreEqual(-120.5, reloaded.ViewportX, 1e-9, "视口 X 应随模板保存/载入。");
        Assert.AreEqual(240.25, reloaded.ViewportY, 1e-9, "视口 Y 应随模板保存/载入。");
        Assert.AreEqual(1.5, reloaded.Zoom, 1e-9, "缩放应随模板保存/载入。");
        Assert.AreEqual("Coverage Template", reloaded.TemplateName);

        Assert.AreEqual(StageExecutionMode.ParallelBounded, reloaded.ExecutionMode);
        Assert.AreEqual(3, reloaded.MaxParallelism);
        Assert.IsTrue(reloaded.ContinueOnFailure);

        Assert.AreEqual(@"C:\repo\a.ps1", ((ScriptNodeConfig)reloaded.Nodes[0].Config!).ScriptPath,
            "节点配置（脚本路径）必须原样还原。");
        Assert.AreEqual("--full", ((ScriptNodeConfig)reloaded.Nodes[1].Config!).Arguments,
            "节点配置（参数）必须原样还原。");
    }

    [TestMethod]
    public void MaxParallelism_NonPositiveValue_FallsBackToOne()
    {
        var vm = new PipelineCanvasViewModel();

        vm.MaxParallelism = 0;
        Assert.AreEqual(1, vm.MaxParallelism,
            "0 会让有界并行的信号量永远不放行任何节点，必须钳到 1。");
        vm.MaxParallelism = -3;
        Assert.AreEqual(1, vm.MaxParallelism, "负数同样应钳到 1。");
        vm.MaxParallelism = 9;
        Assert.AreEqual(9, vm.MaxParallelism, "正数应原样保留。");
    }

    // ══════════════════════════════════════════════════════════════════════
    // 3. 旧模板升级
    // ══════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void TryUpgrade_Twice_IsIdempotentAndKeepsTheFirstConfig()
    {
        var catalog = new NodeTypeCatalog([new ScriptNodeType()]);
        var node = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.Script,
            DisplayName = "Run",
            ScriptPath = @"C:\repo\tools\build.ps1",
            ScriptArgs = "--fast"
        };

        Assert.IsTrue(LegacyNodeUpgrader.TryUpgrade(node, catalog),
            "首次升级应把扁平字段搬进 Config。");
        var first = node.Config;
        Assert.IsNotNull(first);

        Assert.IsFalse(LegacyNodeUpgrader.TryUpgrade(node, catalog),
            "已升级的节点再次升级必须返回 false（否则宿主会重复统计升级数量）。");
        Assert.AreSame(first, node.Config,
            "第二次升级不得替换配置实例（否则属性面板里的编辑会丢失）。");
        Assert.IsNull(node.ScriptPath, "扁平字段只应在首次升级时被清空。");

        var cfg = (ScriptNodeConfig)first!;
        Assert.AreEqual(@"C:\repo\tools\build.ps1", cfg.ScriptPath);
        Assert.AreEqual("--fast", cfg.Arguments, "旧 ScriptArgs 迁移后必须仍然生效。");
        Assert.AreEqual(0, LegacyNodeUpgrader.UpgradeAll([node], catalog),
            "批量升级对已升级节点应计 0。");
    }

    // ══════════════════════════════════════════════════════════════════════
    // 4. 节点配置注册表（全局状态：finally 里注销）
    // ══════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void Register_TrimsDiscriminator_ButMatchingStaysCaseSensitive()
    {
        const string typed = "  Test.Coverage.Trim  ";
        var type = typeof(TrimCoverageConfig);

        try
        {
            NodeConfigRegistry.Register(typed, type);

            Assert.IsTrue(NodeConfigRegistry.TryResolve("Test.Coverage.Trim", out var resolved),
                "登记与解析都应忽略判别符首尾空白（模板里可能带缩进或复制粘贴的空格）。");
            Assert.AreEqual(type, resolved);
            Assert.IsTrue(NodeConfigRegistry.TryResolve("  Test.Coverage.Trim  ", out _));

            Assert.IsFalse(NodeConfigRegistry.TryResolve("test.coverage.trim", out _),
                "判别符按 Ordinal 比较（区分大小写）——$type 是模板自己写出的规范字符串，不能靠大小写猜测。");
            Assert.IsFalse(NodeConfigRegistry.TryResolve("   ", out _), "纯空白判别符不应解析成功。");
            Assert.IsFalse(NodeConfigRegistry.TryResolve(null, out _), "null 判别符不应解析成功。");
        }
        finally
        {
            NodeConfigRegistry.Unregister(typed, type);
        }
    }

    [TestMethod]
    public void GetDiscriminator_ReturnsTheRegisteredDiscriminator()
    {
        var type = typeof(RoundTripCoverageConfig);
        Assert.IsNull(NodeConfigRegistry.GetDiscriminator(type),
            "未登记的类型没有判别符（序列化会回退成类型名）。");

        try
        {
            NodeConfigRegistry.Register("Test.Coverage.RoundTrip", type);

            Assert.AreEqual("Test.Coverage.RoundTrip", NodeConfigRegistry.GetDiscriminator(type),
                "序列化必须写回登记时的判别符，否则重新载入模板时找不到配置类型。");
        }
        finally
        {
            NodeConfigRegistry.Unregister("Test.Coverage.RoundTrip", type);
        }

        Assert.IsNull(NodeConfigRegistry.GetDiscriminator(type), "注销后反向映射也应清除。");
    }

    [TestMethod]
    public void MultipleDiscriminatorsForOneType_KeepTheFirstAndSurvivePartialUnregister()
    {
        var type = typeof(MultiCoverageConfig);

        try
        {
            NodeConfigRegistry.Register("Test.Coverage.Multi", type);
            NodeConfigRegistry.Register("Test.Coverage.Multi.Alias", type);

            Assert.IsTrue(NodeConfigRegistry.TryResolve("Test.Coverage.Multi", out _));
            Assert.IsTrue(NodeConfigRegistry.TryResolve("Test.Coverage.Multi.Alias", out _),
                "同一配置类型允许多个判别符（插件复用内置配置时会出现）。");
            Assert.AreEqual("Test.Coverage.Multi", NodeConfigRegistry.GetDiscriminator(type),
                "序列化时使用先登记的判别符。");

            NodeConfigRegistry.Unregister("Test.Coverage.Multi.Alias", type);

            Assert.IsTrue(NodeConfigRegistry.TryResolve("Test.Coverage.Multi", out var resolved),
                "注销别名不得影响仍指向同一类型的另一个判别符。");
            Assert.AreEqual(type, resolved);

            NodeConfigRegistry.Unregister("Test.Coverage.Multi", type);

            Assert.IsFalse(NodeConfigRegistry.TryResolve("Test.Coverage.Multi", out _));
            Assert.IsNull(NodeConfigRegistry.GetDiscriminator(type),
                "已无任何判别符引用该类型时，反向映射必须清除。");
        }
        finally
        {
            NodeConfigRegistry.Unregister("Test.Coverage.Multi", type);
            NodeConfigRegistry.Unregister("Test.Coverage.Multi.Alias", type);
        }
    }

    [TestMethod]
    public void Unregister_PrimaryDiscriminator_RepointsSerializationToRemainingAlias()
    {
        var type = typeof(MultiCoverageConfig);
        try
        {
            NodeConfigRegistry.Register("Test.Coverage.Multi2", type);
            NodeConfigRegistry.Register("Test.Coverage.Multi2.Alias", type);

            NodeConfigRegistry.Unregister("Test.Coverage.Multi2", type);

            Assert.IsFalse(NodeConfigRegistry.TryResolve("Test.Coverage.Multi2", out _),
                "被注销的主判别符不应再能解析。");
            Assert.IsTrue(NodeConfigRegistry.TryResolve("Test.Coverage.Multi2.Alias", out _),
                "别名应保持可解析。");
            Assert.AreEqual("Test.Coverage.Multi2.Alias", NodeConfigRegistry.GetDiscriminator(type),
                "主判别符注销后，序列化必须改用仍存活的别名，不能写出读不回来的 $type。");
        }
        finally
        {
            NodeConfigRegistry.Unregister("Test.Coverage.Multi2", type);
            NodeConfigRegistry.Unregister("Test.Coverage.Multi2.Alias", type);
        }
    }

    // ══════════════════════════════════════════════════════════════════════
    // 5. 节点类型目录
    // ══════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void Catalog_DuplicateNodeTypeId_DropsTheSecondTypesKind()
    {
        var first = new StubNodeType("Test.Coverage.Dup", PipelineNodeKind.MSBuild);
        var second = new StubNodeType("Test.Coverage.Dup", PipelineNodeKind.Script);

        var catalog = new NodeTypeCatalog([first, second]);

        Assert.AreEqual(1, catalog.All.Count);
        Assert.AreSame(first, catalog.Get("Test.Coverage.Dup"), "重复 NodeTypeId 应保留第一个。");
        Assert.IsNull(catalog.GetByKind(PipelineNodeKind.Script),
            "被丢弃的重复类型不应对 GetByKind 可见，否则工具箱/旧模板升级会用到第二份实现。");
    }

    [TestMethod]
    public void Catalog_GetByKind_PrefersAnEarlierAliasOverALaterExactKind()
    {
        var aliasOwner = new StubNodeType("Test.Coverage.Alias", PipelineNodeKind.Git,
            PipelineNodeKind.GitPull);
        var exact = new StubNodeType("Test.Coverage.Exact", PipelineNodeKind.GitPull);

        var catalog = new NodeTypeCatalog([aliasOwner, exact]);

        Assert.AreSame(aliasOwner, catalog.GetByKind(PipelineNodeKind.GitPull),
            "GetByKind 先按注册顺序匹配 Kind/别名：先注册的别名会覆盖后注册的同 Kind 类型。");
        Assert.IsNull(catalog.GetByKind(PipelineNodeKind.GitCommit),
            "没有类型声明的 Kind 应返回 null。");
    }

    // ══════════════════════════════════════════════════════════════════════
    // 6. 插件目录
    // ══════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void Unload_ExternalPlugin_KeepsBuiltInTypesAndTheirDiscriminators()
    {
        var loader = new PluginLoader();
        loader.Register(new BuildPlugin(new BuildService()));

        var external = new CoveragePlugin();
        loader.Register(external);

        try
        {
            Assert.IsNotNull(loader.GetNodeType("MSBuild"), "前置条件：内置插件应已注册 MSBuild。");
            Assert.IsNotNull(loader.GetNodeType(CoverageNodeType.Id),
                "前置条件：外部插件应已注册自己的节点类型。");
            Assert.IsTrue(NodeConfigRegistry.TryResolve(CoverageNodeType.Id, out _),
                "前置条件：外部插件的配置判别符应已登记。");
        }
        finally
        {
            loader.Unload(external.Id);
        }

        Assert.IsNotNull(loader.GetNodeType("MSBuild"),
            "卸载外部插件不得连带注销内置（由其它插件注册的）节点类型。");
        Assert.IsNull(loader.GetNodeType(CoverageNodeType.Id), "该插件自己的节点类型应被注销。");
        Assert.AreEqual(1, loader.Plugins.Count);

        Assert.AreEqual("MSBuild", NodeConfigRegistry.GetDiscriminator(typeof(MSBuildNodeConfig)),
            "内置配置类型的判别符不得被外部插件的卸载影响。");
        Assert.IsFalse(NodeConfigRegistry.TryResolve(CoverageNodeType.Id, out _),
            "插件卸载后应释放它的 $type 判别符，重载同名插件才能重新登记。");
    }

    // ══════════════════════════════════════════════════════════════════════
    // 7. 节点模型克隆
    // ══════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void Clone_DeepCopiesConfigCollections_SoMutatingTheCloneLeavesTheOriginalIntact()
    {
        var msbuild = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.MSBuild,
            DisplayName = "App",
            X = 10,
            Y = 20,
            Config = new MSBuildNodeConfig
            {
                NodeTypeId = "MSBuild",
                ProjectPath = @"C:\repo\App.csproj",
                Switches = ["/m"]
            }
        };
        var script = new PipelineNodeModel
        {
            Kind = PipelineNodeKind.Script,
            DisplayName = "Run",
            Config = new ScriptNodeConfig
            {
                NodeTypeId = "Script",
                ScriptPath = @"C:\repo\run.ps1",
                ProjectPaths = [@"C:\repo\App.csproj"]
            }
        };

        var msbuildClone = msbuild.Clone();
        var scriptClone = script.Clone();

        Assert.AreNotSame(msbuild.Config, msbuildClone.Config, "配置对象必须克隆。");
        Assert.AreNotSame(script.Config, scriptClone.Config, "配置对象必须克隆。");

        var msbuildConfig = (MSBuildNodeConfig)msbuildClone.Config!;
        msbuildConfig.Switches.Add("/bl");
        msbuildConfig.ProjectPath = @"C:\changed\App.csproj";
        ((ScriptNodeConfig)scriptClone.Config!).ProjectPaths.Add(@"C:\repo\Other.csproj");
        msbuildClone.DisplayName = "Changed";
        msbuildClone.X = 999;

        var originalMsbuild = (MSBuildNodeConfig)msbuild.Config!;
        var originalScript = (ScriptNodeConfig)script.Config!;

        Assert.AreEqual(1, originalMsbuild.Switches.Count,
            "Switches 集合必须深拷贝，否则克隆上的编辑会改到原节点。");
        Assert.AreEqual(@"C:\repo\App.csproj", originalMsbuild.ProjectPath);
        Assert.AreEqual(1, originalScript.ProjectPaths.Count,
            "ProjectPaths 集合必须深拷贝。");
        Assert.AreEqual("App", msbuild.DisplayName, "DisplayName 等标量字段同样相互独立。");
        Assert.AreEqual(10.0, msbuild.X);
    }

    // ══════════════════════════════════════════════════════════════════════
    // 8. 运行时上下文的路由匹配
    // ══════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void ResolveProject_MatchesCaseInsensitivelyButDoesNotNormalizePaths()
    {
        var project = new ProjectItem { Name = "App", FilePath = @"C:\repo\App.csproj" };
        var context = new NodeCreationContext { OnOutput = _ => { }, Projects = [project] };

        Assert.AreSame(project, context.ResolveProject(@"C:\REPO\APP.CSPROJ"),
            "大小写不敏感匹配是约定（Windows 路径）。");

        Assert.IsNull(context.ResolveProject("App.csproj"),
            "只比较完整字符串，不做相对路径解析：模板必须保存绝对路径。");
        Assert.IsNull(context.ResolveProject(@"C:\repo\.\App.csproj"),
            "不做 . / .. 规范化，等价路径的不同写法匹配不上。");
        Assert.IsNull(context.ResolveProject("C:/repo/App.csproj"),
            "不统一目录分隔符：调用方必须原样传回模板里保存的路径。");
        Assert.IsNull(context.ResolveProject(@"C:\repo\App.csproj "),
            "不 trim 首尾空白。");
    }

    [TestMethod]
    public void ResolveRepo_RequiresTheStoredRootWithoutTrailingSeparator()
    {
        var repo = new RepoVersionInfo { RepoRoot = @"C:\repo\Alpha", IsGitRepo = true };
        var context = new NodeCreationContext { OnOutput = _ => { }, Repos = [repo] };

        Assert.AreSame(repo, context.ResolveRepo(@"c:\REPO\alpha"),
            "仓库根按大小写不敏感比较。");
        Assert.IsNull(context.ResolveRepo(@"C:\repo\Alpha\"),
            "尾部反斜杠不会被视为同一路径（不做路径规范化），配置里必须保存规范化后的根。");
        Assert.IsNull(context.ResolveRepo("Alpha"), "相对路径不参与匹配。");
        Assert.IsNull(context.ResolveRepo("   "), "空白输入没有可匹配的仓库。");
    }

    // ══════════════════════════════════════════════════════════════════════
    // 局部夹具（不污染其它测试文件）
    // ══════════════════════════════════════════════════════════════════════

    private sealed class TrimCoverageConfig : NodeConfig
    {
        public override ValidationResult Validate() => ValidationResult.Ok();
        public override NodeConfig Clone() => new TrimCoverageConfig { NodeTypeId = NodeTypeId };
    }

    private sealed class RoundTripCoverageConfig : NodeConfig
    {
        public override ValidationResult Validate() => ValidationResult.Ok();
        public override NodeConfig Clone() => new RoundTripCoverageConfig { NodeTypeId = NodeTypeId };
    }

    private sealed class MultiCoverageConfig : NodeConfig
    {
        public override ValidationResult Validate() => ValidationResult.Ok();
        public override NodeConfig Clone() => new MultiCoverageConfig { NodeTypeId = NodeTypeId };
    }

    private sealed class StubNodeType : INodeType
    {
        private readonly string _id;
        private readonly PipelineNodeKind _kind;
        private readonly PipelineNodeKind[] _aliasKinds;

        public StubNodeType(string id, PipelineNodeKind kind, params PipelineNodeKind[] aliasKinds)
        {
            _id = id;
            _kind = kind;
            _aliasKinds = aliasKinds;
        }

        public string NodeTypeId => _id;
        public string DisplayName => _id;
        public string Category => "Coverage";
        public string Color => "#123456";
        public PipelineNodeKind Kind => _kind;
        public IReadOnlyList<PipelineNodeKind> AliasKinds => _aliasKinds;
        public IReadOnlyList<ParameterGroup> ParameterGroups => [];

        public NodeConfig CreateDefaultConfig() => new ScriptNodeConfig { NodeTypeId = _id };
        public ValidationResult Validate(NodeConfig config) => ValidationResult.Ok();

        public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
            => throw new NotSupportedException("覆盖测试不需要真正建节点。");
    }

    private sealed class CoveragePluginConfig : NodeConfig
    {
        public string Payload { get; set; } = string.Empty;

        public override ValidationResult Validate() => ValidationResult.Ok();

        public override NodeConfig Clone() => new CoveragePluginConfig
        {
            NodeTypeId = NodeTypeId,
            Payload = Payload
        };
    }

    private sealed class CoverageNodeType : INodeType
    {
        public const string Id = "Test.Coverage.PluginType";

        public string NodeTypeId => Id;
        public string DisplayName => "Coverage";
        public string Category => "Coverage";
        public string Color => "#654321";
        public PipelineNodeKind Kind => PipelineNodeKind.Script;
        public IReadOnlyList<ParameterGroup> ParameterGroups => [];
        public Type? ConfigType => typeof(CoveragePluginConfig);

        public NodeConfig CreateDefaultConfig() => new CoveragePluginConfig { NodeTypeId = Id };
        public ValidationResult Validate(NodeConfig config) => ValidationResult.Ok();

        public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
            => throw new NotSupportedException("覆盖测试不需要真正建节点。");
    }

    private sealed class CoveragePlugin : IPlugin
    {
        public string Id => "Test.Coverage.Plugin";
        public string DisplayName => "Coverage Plugin";

        public void Activate(IPluginRegistry registry) => registry.RegisterNodeType(new CoverageNodeType());
    }
}
