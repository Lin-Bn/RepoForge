using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Data;
using RepoForge.Models;
using RepoForge.Pipeline;

namespace RepoForge.ViewModels.Pipeline;

/// <summary>节点结算方式（供宿主回写画布 / 其它状态）。</summary>
public enum NodeSettlement { Succeeded, Failed, Cancelled, Skipped }

/// <summary>
/// 把 <see cref="IPipelineSummaryCallback"/> 的回调投影成一棵可绑定的 Summary 树
/// （Run → Phase → Task → Step）。
/// <para>
/// 主窗口与画布编辑器原先各有一份**逐行重复**的实现；这个投影器是两者合并后的唯一实现。
/// 差异只有两处，通过参数化表达：
/// </para>
/// <list type="bullet">
///   <item>任务显示名：默认 <see cref="IPipelineNode.Name"/>（主窗口按项目名索引）；编辑器把画布显示名通过 <see cref="TaskLabel"/> 覆盖。</item>
///   <item>画布状态回写：编辑器订阅 <see cref="NodeStarted"/> / <see cref="NodeSettled"/> 事件自己处理；主窗口不订阅。</item>
/// </list>
/// <para>
/// 线程约定：回调来自流水线工作线程（并行阶段下还是多个线程）。所有集合修改都在
/// <see cref="_lock"/> 内完成，并对每个被绑定的子集合启用集合同步；
/// 活动步骤 / 节点映射用并发字典，读-删是原子的。
/// </para>
/// </summary>
public sealed class PipelineRunProjector : IPipelineSummaryCallback
{
    private readonly object _lock = new();

    /// <summary>已建出的步骤（按任务 + 步骤名索引），供 <see cref="OnStepStatus"/> 精确更新。</summary>
    private readonly ConcurrentDictionary<(TaskSummary Task, string StepName), StepSummary> _activeSteps = new();

    /// <summary>任务 → 可执行节点对象；结算时用它触发 <see cref="NodeSettled"/>。</summary>
    private readonly ConcurrentDictionary<TaskSummary, IPipelineNode> _nodeOfTask = new();

    private int _runCounter;

    /// <summary>全部运行Summary（宿主直接绑定这个集合）。</summary>
    public ObservableCollection<RunSummary> Runs { get; } = [];

    /// <summary>默认 node.Name；编辑器需要画布显示名时覆盖。</summary>
    public Func<IPipelineNode, string> TaskLabel { get; init; } = node => node.Name;

    /// <summary>节点开始执行（任务已建好、步骤已就位）。</summary>
    public event Action<IPipelineNode, TaskSummary>? NodeStarted;

    /// <summary>节点结算（完成 / 取消 / 跳过）。</summary>
    public event Action<IPipelineNode, TaskSummary, NodeSettlement>? NodeSettled;

    public PipelineRunProjector()
    {
        // 绑定线程之外的回调会往 Runs 里加运行，必须让 WPF 知道用哪把锁保护它
        BindingOperations.EnableCollectionSynchronization(Runs, _lock);
    }

    /// <summary>
    /// 清空全部运行与本投影器的活动映射。
    /// 宿主自己的映射（如画布「任务 → 模型」）由宿主负责清理。
    /// </summary>
    public void Clear()
    {
        lock (_lock) Runs.Clear();
        _activeSteps.Clear();
        _nodeOfTask.Clear();
    }

    /// <summary>在 UI 定时器里刷新运行中节点（含步骤）的已用时间。</summary>
    public void UpdateElapsed()
    {
        lock (_lock)
            foreach (var run in Runs)
            {
                run.UpdateElapsed();
                foreach (var phase in run.Phases)
                {
                    phase.UpdateElapsed();
                    foreach (var task in phase.Tasks)
                    {
                        task.UpdateElapsed();
                        foreach (var step in task.Steps)
                            step.UpdateElapsed();
                    }
                }
            }
    }

    // ── IPipelineSummaryCallback ────────────────────────────────────────────

    public RunSummary OnRunBegin(string runLabel)
    {
        _activeSteps.Clear();
        var run = new RunSummary(++_runCounter, runLabel);
        BindingOperations.EnableCollectionSynchronization(run.Phases, _lock);
        lock (_lock)
            Runs.Add(run);
        run.Start();
        return run;
    }

    public PhaseSummary OnPhaseBegin(RunSummary run, string phaseName)
    {
        var phase = new PhaseSummary(phaseName);
        BindingOperations.EnableCollectionSynchronization(phase.Tasks, _lock);
        lock (_lock)
            run.Phases.Add(phase);
        return phase;
    }

    public TaskSummary OnNodeBegin(PhaseSummary phase, IPipelineNode node, string operationType, IEnumerable<string> stepNames)
    {
        var task = new TaskSummary(TaskLabel(node), operationType);
        BindingOperations.EnableCollectionSynchronization(task.Steps, _lock);
        foreach (var stepName in stepNames)
        {
            var step = new StepSummary(stepName);
            lock (_lock) task.Steps.Add(step);
            _activeSteps[(task, stepName)] = step;
        }
        lock (_lock)
            phase.Tasks.Add(task);

        _nodeOfTask[task] = node;
        NodeStarted?.Invoke(node, task);
        return task;
    }

    public void OnStepStatus(TaskSummary task, string stepName, OperationStatus status)
    {
        var key = (task, stepName);
        switch (status)
        {
            case OperationStatus.Running:
                if (_activeSteps.TryGetValue(key, out var running)) running.Start();
                break;
            case OperationStatus.Succeeded:
                if (_activeSteps.TryRemove(key, out var ok)) ok.Complete(true);
                break;
            case OperationStatus.Failed:
                if (_activeSteps.TryRemove(key, out var failed)) failed.Complete(false);
                break;
            case OperationStatus.Cancelled:
                if (_activeSteps.TryRemove(key, out var cancelled)) cancelled.Cancel();
                break;
            case OperationStatus.Skipped:
                if (_activeSteps.TryRemove(key, out var skipped)) skipped.Skip();
                break;
        }
    }

    public void OnNodeComplete(TaskSummary task, bool success)
    {
        SettleSteps(task, success);
        task.Complete(success);
        Settle(task, success ? NodeSettlement.Succeeded : NodeSettlement.Failed);
    }

    public void OnNodeCancel(TaskSummary task)
    {
        SettleSteps(task, success: null);
        task.Cancel();
        Settle(task, NodeSettlement.Cancelled);
    }

    public void OnNodeSkip(TaskSummary task, string? reason = null)
    {
        // 跳过的节点里可能已有「正在运行」的步骤（并行阶段 / 执行中途被跳过）——
        // 与编辑器原有行为一致：按失败收尾，不能让它永远停在 Running。
        SettleSteps(task, success: false);
        task.Skip(reason);
        Settle(task, NodeSettlement.Skipped);
    }

    public void OnPhaseComplete(PhaseSummary phase) => phase.CompleteFromTasks();

    public void OnRunComplete(RunSummary run) => run.CompleteFromPhases();

    // ── 内部实现 ────────────────────────────────────────────────────────────

    /// <summary>
    /// 收尾：节点没上报状态的步骤不能永远停在 Pending/Running。
    /// <paramref name="success"/> 为 null 表示取消（Running → Cancelled）。
    /// </summary>
    private void SettleSteps(TaskSummary task, bool? success)
    {
        foreach (var step in task.Steps.ToList())
        {
            if (step.Status == OperationStatus.Pending)
            {
                _activeSteps.TryRemove((task, step.StepName), out _);
                step.Skip();
            }
            else if (step.Status == OperationStatus.Running)
            {
                _activeSteps.TryRemove((task, step.StepName), out _);
                if (success is { } ok) step.Complete(ok); else step.Cancel();
            }
        }
    }

    /// <summary>取出任务对应的节点对象并清掉记录；事件因此只会触发一次，取不到就静默跳过。</summary>
    private void Settle(TaskSummary task, NodeSettlement settlement)
    {
        if (_nodeOfTask.TryRemove(task, out var node))
            NodeSettled?.Invoke(node, task, settlement);
    }
}
