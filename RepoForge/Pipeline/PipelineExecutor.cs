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
            _summary.OnRunComplete(run);
        }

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
        var tasks = nodeMetas.Select(async (meta, index) =>
        {
            if (context.IsCancelled)
            {
                _summary.OnNodeSkip(meta.Task);
                results[index] = false;
                return;
            }

            await semaphore.WaitAsync(context.CancellationToken).ConfigureAwait(false);
            try
            {
                var result = await ExecuteNodeAsync(meta.Node, meta.Task, context);
                results[index] = result.Success;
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
        catch (OperationCanceledException)
        {
            _summary.OnNodeCancel(task);
            return NodeResult.Cancelled();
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
