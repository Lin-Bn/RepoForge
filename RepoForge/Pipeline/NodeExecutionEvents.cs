using RepoForge.Models;

namespace RepoForge.Pipeline;

/// <summary>
/// 节点执行事件，允许节点在执行过程中通知步骤状态变更。
/// </summary>
public sealed class NodeExecutionEvents
{
    private readonly TaskSummary _task;
    private readonly IPipelineSummaryCallback _callback;

    public NodeExecutionEvents(TaskSummary task, IPipelineSummaryCallback callback)
    {
        _task = task;
        _callback = callback;
    }

    public void StepRunning(string stepName)
        => _callback.OnStepStatus(_task, stepName, OperationStatus.Running);

    public void StepSucceeded(string stepName)
        => _callback.OnStepStatus(_task, stepName, OperationStatus.Succeeded);

    public void StepFailed(string stepName)
        => _callback.OnStepStatus(_task, stepName, OperationStatus.Failed);

    public void StepCancelled(string stepName)
        => _callback.OnStepStatus(_task, stepName, OperationStatus.Cancelled);

    public void StepSkipped(string stepName)
        => _callback.OnStepStatus(_task, stepName, OperationStatus.Skipped);
}
