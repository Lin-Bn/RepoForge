using RepoForge.Models;

namespace RepoForge.Pipeline;

public interface IPipelineSummaryCallback
{
    RunSummary OnRunBegin(string runLabel);
    PhaseSummary OnPhaseBegin(RunSummary run, string phaseName);

    /// <summary>
    /// 一个节点开始执行。
    /// <para>
    /// <paramref name="node"/> 是**身份**：画布上两个节点完全可能同名（同一工程、同一脚本等），
    /// 宿主必须按对象回写状态，不能按名字匹配；<c>TaskSummary.TaskLabel</c> 只用于展示。
    /// </para>
    /// </summary>
    TaskSummary OnNodeBegin(PhaseSummary phase, IPipelineNode node, string operationType, IEnumerable<string> stepNames);
    void OnStepStatus(TaskSummary task, string stepName, OperationStatus status);
    void OnNodeComplete(TaskSummary task, bool success);
    void OnNodeCancel(TaskSummary task);
    void OnNodeSkip(TaskSummary task, string? reason = null);
    void OnPhaseComplete(PhaseSummary phase);
    void OnRunComplete(RunSummary run);
}
