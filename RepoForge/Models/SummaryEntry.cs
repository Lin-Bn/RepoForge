using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RepoForge.Models;

/// <summary>
/// Base class for all summary tree nodes.
/// Tracks status, elapsed time, and provides a running stopwatch.
/// </summary>
public abstract class SummaryNode : INotifyPropertyChanged
{
    private OperationStatus _status = OperationStatus.Pending;
    private TimeSpan _elapsed;
    private readonly Stopwatch _stopwatch = new();

    public DateTime StartTime { get; } = DateTime.Now;

    public OperationStatus Status
    {
        get => _status;
        set { _status = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusIcon)); }
    }

    public TimeSpan Elapsed
    {
        get => _elapsed;
        set { _elapsed = value; OnPropertyChanged(); OnPropertyChanged(nameof(ElapsedText)); }
    }

    public string ElapsedText => _status == OperationStatus.Pending
        ? "—"
        : (_elapsed.TotalHours >= 1 ? _elapsed.ToString(@"h\:mm\:ss") : _elapsed.ToString(@"mm\:ss"));

    public string StatusIcon => _status switch
    {
        OperationStatus.Pending   => "○",
        OperationStatus.Running   => "⏳",
        OperationStatus.Succeeded => "✔",
        OperationStatus.Failed    => "✘",
        OperationStatus.Cancelled => "⏹",
        OperationStatus.Skipped   => "⏭",
        _                         => ""
    };

    /// <summary>Starts this node, transitioning it from Pending to Running.</summary>
    public void Start()
    {
        _stopwatch.Restart();
        Status = OperationStatus.Running;
    }

    /// <summary>Marks this node finished and stops the timer.</summary>
    public void Complete(bool success)
    {
        _stopwatch.Stop();
        Elapsed = _stopwatch.Elapsed;
        Status = success ? OperationStatus.Succeeded : OperationStatus.Failed;
    }

    /// <summary>Marks this node cancelled and stops the timer.</summary>
    public void Cancel()
    {
        _stopwatch.Stop();
        Elapsed = _stopwatch.Elapsed;
        Status = OperationStatus.Cancelled;
    }

    /// <summary>Marks this node skipped and stops the timer.</summary>
    public void Skip(string? reason = null)
    {
        _stopwatch.Stop();
        Elapsed = _stopwatch.Elapsed;
        Status = OperationStatus.Skipped;
        if (reason != null) OnSkipped(reason);
    }

    protected virtual void OnSkipped(string reason) { }

    /// <summary>Refreshes <see cref="Elapsed"/> from the running stopwatch.</summary>
    public void UpdateElapsed()
    {
        if (_stopwatch.IsRunning)
            Elapsed = _stopwatch.Elapsed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// A single atomic step within a task (e.g., "Compile", "Script: deploy.ps1", "git pull").
/// Leaf node in the summary tree.
/// </summary>
public class StepSummary : SummaryNode
{
    private string _message = string.Empty;

    public string StepName { get; }

    public string Message
    {
        get => _message;
        set { _message = value; OnPropertyChanged(); }
    }

    protected override void OnSkipped(string reason) => Message = reason;

    public StepSummary(string stepName) => StepName = stepName;
}

/// <summary>
/// One project's work unit within a phase (contains steps like Compile, Script, etc.).
/// Future parallelization: multiple tasks within the same phase can be Running simultaneously.
/// </summary>
public class TaskSummary : SummaryNode
{
    private bool _isExpanded = true;

    public string TaskLabel { get; }
    public string OperationType { get; }
    public ObservableCollection<StepSummary> Steps { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set { _isExpanded = value; OnPropertyChanged(); }
    }

    /// <summary>Completes this task by deriving success from its child steps.</summary>
    public void CompleteFromSteps()
    {
        bool success = Steps.All(s => s.Status is OperationStatus.Succeeded or OperationStatus.Skipped);
        Complete(success);
    }

    public TaskSummary(string taskLabel, string operationType)
    {
        TaskLabel = taskLabel;
        OperationType = operationType;
    }
}

/// <summary>
/// A logical phase of a run (e.g., "Build", "Scripts", "Git Pull").
/// Future parallelization: multiple phases within a run could execute concurrently.
/// </summary>
public class PhaseSummary : SummaryNode
{
    private bool _isExpanded = true;

    public string PhaseName { get; }
    public ObservableCollection<TaskSummary> Tasks { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set { _isExpanded = value; OnPropertyChanged(); }
    }

    /// <summary>Completes this phase by deriving status from its child tasks.</summary>
    public void CompleteFromTasks()
    {
        bool anyFailed    = Tasks.Any(t => t.Status is OperationStatus.Failed);
        bool anyCancelled = Tasks.Any(t => t.Status is OperationStatus.Cancelled);
        bool anyExecuted  = Tasks.Any(t => t.Status is OperationStatus.Succeeded
                                                     or OperationStatus.Failed
                                                     or OperationStatus.Cancelled);

        // 取消不应被渲染成 ✘（各项任务显示 ⏹，阶段也应一致）；
        // 全部被跳过也不应记成 ✔ —— 那是「什么都没跑」
        if (anyFailed) Complete(false);
        else if (anyCancelled) Cancel();
        else if (!anyExecuted) Skip("No node was executed");
        else Complete(true);
    }

    public PhaseSummary(string phaseName) => PhaseName = phaseName;
}

/// <summary>
/// Represents one complete invocation (e.g., "Build", "Rebuild", "Git Pull").
/// Contains phases, each of which contains tasks, each containing steps.
/// </summary>
public class RunSummary : SummaryNode
{
    private bool _isExpanded = true;

    public int RunIndex { get; }
    public string RunLabel { get; }
    public ObservableCollection<PhaseSummary> Phases { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set { _isExpanded = value; OnPropertyChanged(); }
    }

    /// <summary>Completes this run by deriving status from its child phases.</summary>
    public void CompleteFromPhases()
    {
        bool anyFailed    = Phases.Any(p => p.Status is OperationStatus.Failed);
        bool anyCancelled = Phases.Any(p => p.Status is OperationStatus.Cancelled);
        bool anyExecuted  = Phases.Any(p => p.Status is OperationStatus.Succeeded
                                                      or OperationStatus.Failed
                                                      or OperationStatus.Cancelled);

        if (anyFailed) Complete(false);
        else if (anyCancelled) Cancel();
        else if (!anyExecuted) Skip("Nothing was executed");
        else Complete(true);
    }

    public RunSummary(int runIndex, string runLabel)
    {
        RunIndex  = runIndex;
        RunLabel  = $"#{runIndex}  {runLabel}";
    }
}
