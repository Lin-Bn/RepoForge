using RepoForge.Models;

namespace RepoForge.Pipeline;

public interface IPipelineSummaryCallback
{
    RunSummary OnRunBegin(string runLabel);
    PhaseSummary OnPhaseBegin(RunSummary run, string phaseName);
    TaskSummary OnNodeBegin(PhaseSummary phase, string nodeName, string operationType, IEnumerable<string> stepNames);
    void OnStepStatus(TaskSummary task, string stepName, OperationStatus status);
    void OnNodeComplete(TaskSummary task, bool success);
    void OnNodeCancel(TaskSummary task);
    void OnNodeSkip(TaskSummary task, string? reason = null);
    void OnPhaseComplete(PhaseSummary phase);
    void OnRunComplete(RunSummary run);
}
