using RepoForge.Models;

namespace RepoForge.Pipeline;

/// <summary>
/// Pipeline 执行引擎。
/// 按顺序执行各 <see cref="PipelineStage"/>，每个阶段根据配置串行或并行调度内部节点。
/// 通过 <see cref="IPipelineSummaryCallback"/> 驱动 UI Summary 树更新。
/// </summary>
public sealed class PipelineExecutor
{
    private readonly IPipelineSummaryCallback _summary;

    public PipelineExecutor(IPipelineSummaryCallback summary)
    {
        _summary = summary;
    }

    /// <summary>
    /// 执行一个完整的 <see cref="PipelineDefinition"/>。
    /// </summary>
    public async Task<bool> RunAsync(
        PipelineDefinition definition,
        Action<string> onOutput,
        CancellationToken cancellationToken)
    {
        var context = new PipelineContext(onOutput, cancellationToken);
        var run = _summary.OnRunBegin(definition.Name);

        // 预填充 Summary 树（节点按阶段注册但状态为 Pending）
        var stageMetas = new List<(PipelineStage Stage, PhaseSummary Phase, List<(IPipelineNode Node, TaskSummary Task)> NodeMetas)>();
        foreach (var stage in definition.Stages)
        {
            var phase = _summary.OnPhaseBegin(run, stage.Name);
            var nodeMetas = new List<(IPipelineNode, TaskSummary)>();
            foreach (var node in stage.Nodes)
            {
                var stepNames = node is IStepNamesProvider snp ? snp.StepNames : [node.Name];
                var task = _summary.OnNodeBegin(phase, node.Name, ResolveOperationType(node), stepNames);
                nodeMetas.Add((node, task));
            }
            stageMetas.Add((stage, phase, nodeMetas));
        }

        bool pipelineSuccess = true;

        try
        {
            foreach (var (stage, phase, nodeMetas) in stageMetas)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    foreach (var (_, task) in nodeMetas)
                        _summary.OnNodeSkip(task);
                    phase.Skip();
                    // 被取消的运行不能算成功（否则 Summary / 运行历史会显示 ✔）
                    pipelineSuccess = false;
                    continue;
                }

                phase.Start();
                bool stageSuccess = await ExecuteStageAsync(stage, nodeMetas, context);
                _summary.OnPhaseComplete(phase);

                if (!stageSuccess)
                {
                    pipelineSuccess = false;
                    // 跳过后续阶段的所有节点
                    foreach (var remaining in stageMetas.SkipWhile(s => s.Stage != stage).Skip(1))
                    {
                        foreach (var (_, t) in remaining.NodeMetas)
                            _summary.OnNodeSkip(t);
                        remaining.Phase.Skip();
                    }
                    break;
                }
            }
        }
        finally
        {
            // 宿主（如 MainViewModel）会在 OnRunComplete 里按阶段重新聚合状态。
            // 取消发生在阶段内部时，未启动的节点被标成 Skipped（而不是 Cancelled），
            // 于是「一个成功 + 一个跳过」会被聚合渲染成 ✔ —— 聚合之后再让取消压过它。
            _summary.OnRunComplete(run);

            if (cancellationToken.IsCancellationRequested)
                run.Cancel();
        }

        // 取消发生在阶段内部时也可能走到这里：仍然不能报成成功
        if (cancellationToken.IsCancellationRequested)
            pipelineSuccess = false;

        return pipelineSuccess;
    }

    private async Task<bool> ExecuteStageAsync(
        PipelineStage stage,
        List<(IPipelineNode Node, TaskSummary Task)> nodeMetas,
        PipelineContext context)
    {
        return stage.ExecutionMode switch
        {
            StageExecutionMode.Sequential    => await ExecuteSequentialAsync(nodeMetas, context, stage.ContinueOnFailure),
            StageExecutionMode.Parallel      => await ExecuteParallelAsync(nodeMetas, context, int.MaxValue, stage.ContinueOnFailure),
            StageExecutionMode.ParallelBounded => await ExecuteParallelAsync(nodeMetas, context, stage.MaxParallelism, stage.ContinueOnFailure),
            _ => await ExecuteSequentialAsync(nodeMetas, context, stage.ContinueOnFailure)
        };
    }

    private async Task<bool> ExecuteSequentialAsync(
        List<(IPipelineNode Node, TaskSummary Task)> nodeMetas,
        PipelineContext context,
        bool continueOnFailure)
    {
        bool allSuccess = true;
        bool previousFailed = false;

        foreach (var (node, task) in nodeMetas)
        {
            if (context.IsCancelled)
            {
                _summary.OnNodeSkip(task);
                allSuccess = false;   // 取消不算成功
                continue;
            }

            if (previousFailed && !continueOnFailure)
            {
                _summary.OnNodeSkip(task, "Previous node failed");
                continue;
            }

            var result = await ExecuteNodeAsync(node, task, context);
            if (!result.Success)
            {
                allSuccess = false;
                previousFailed = true;
            }
        }

        return allSuccess;
    }

    private async Task<bool> ExecuteParallelAsync(
        List<(IPipelineNode Node, TaskSummary Task)> nodeMetas,
        PipelineContext context,
        int maxParallelism,
        bool continueOnFailure)
    {
        using var semaphore = new SemaphoreSlim(maxParallelism);
        var results = new bool[nodeMetas.Count];
        bool failureSeen = false;   // 闭包字段：跨并发任务共享

        var tasks = nodeMetas.Select(async (meta, index) =>
        {
            if (context.IsCancelled)
            {
                _summary.OnNodeSkip(meta.Task);
                results[index] = false;
                return;
            }

            try
            {
                // 取消/重入时 WaitAsync 会抛 OperationCanceledException；
                // 必须就地拦下，否则会沿 Task.WhenAll → RunAsync 一路逃逸成未处理异常
                await semaphore.WaitAsync(context.CancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _summary.OnNodeSkip(meta.Task);
                results[index] = false;
                return;
            }

            try
            {
                // ContinueOnFailure=false 时，已经出现失败就不再启动后续节点
                if (!continueOnFailure && Volatile.Read(ref failureSeen))
                {
                    _summary.OnNodeSkip(meta.Task, "Previous node failed");
                    results[index] = false;
                    return;
                }

                var result = await ExecuteNodeAsync(meta.Node, meta.Task, context);
                results[index] = result.Success;
                if (!result.Success) Volatile.Write(ref failureSeen, true);
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);
        return results.All(r => r);
    }

    private async Task<NodeResult> ExecuteNodeAsync(
        IPipelineNode node,
        TaskSummary task,
        PipelineContext context)
    {
        task.Start();
        var events = new NodeExecutionEvents(task, _summary);

        try
        {
            if (context.IsCancelled)
            {
                _summary.OnNodeCancel(task);
                return NodeResult.Cancelled();
            }

            var result = await node.ExecuteAsync(context, events);

            if (context.IsCancelled)
                _summary.OnNodeCancel(task);
            else if (result.Success)
                _summary.OnNodeComplete(task, true);
            else
                _summary.OnNodeComplete(task, false);

            return result;
        }
        catch (OperationCanceledException) when (context.IsCancelled)
        {
            _summary.OnNodeCancel(task);
            return NodeResult.Cancelled();
        }
        catch (OperationCanceledException ex)
        {
            // 节点自身的取消/超时（整条流水线并未被取消）→ 按失败上报，避免误导为「已取消」
            context.OnOutput($"[ERROR] Node '{node.Name}' cancelled itself: {ex.Message}");
            _summary.OnNodeComplete(task, false);
            return NodeResult.Fail(ex.Message);
        }
        catch (Exception ex)
        {
            context.OnOutput($"[ERROR] Node '{node.Name}' threw an exception: {ex.Message}");
            _summary.OnNodeComplete(task, false);
            return NodeResult.Fail(ex.Message);
        }
    }

    private static string ResolveOperationType(IPipelineNode node)
        => node is IOperationTypeProvider otp ? otp.OperationType : "Script";
}
