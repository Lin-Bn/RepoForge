using System.IO;
using RepoForge.Models;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Git;

/// <summary>合并 GitPull + GitFetch 的参数化节点。由 <see cref="GitNodeType"/> 组装。</summary>
internal sealed class GitNodeParams
{
    public required string RepoRoot { get; init; }
    public string Operation { get; init; } = "pull"; // "pull" | "fetch"
    public string? Branch { get; init; }
    public bool Prune { get; init; } = true;
    public bool FetchTags { get; init; }
    public int TimeoutSeconds { get; init; } = 120;
    public IReadOnlyList<ProjectItem> Projects { get; init; } = [];
    public Action<string, ProjectItem>? OnProjectGitOutput { get; init; }
    public Action<ProjectItem, OperationStatus>? OnProjectStatus { get; init; }
}

internal sealed class GitNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly GitNodeParams _p;

    public string Name => _p.Projects.Count == 1
        ? _p.Projects[0].Name
        : $"{_p.Projects[0].Name} (+{_p.Projects.Count - 1})";

    public string OperationType => _p.Operation == "fetch" ? "GitFetch" : "GitPull";

    public IEnumerable<string> StepNames => [$"git {_p.Operation}"];

    public GitNode(GitNodeParams parameters) => _p = parameters;

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        void output(string line)
        {
            context.OnOutput(line);
            foreach (var p in _p.Projects)
                _p.OnProjectGitOutput?.Invoke(line, p);
        }

        if (context.IsCancelled)
        {
            foreach (var p in _p.Projects)
            {
                p.GitStatus = GitStatus.Idle;
                _p.OnProjectStatus?.Invoke(p, OperationStatus.Cancelled);
            }
            return NodeResult.Cancelled();
        }

        foreach (var p in _p.Projects)
        {
            p.GitStatus = GitStatus.Pulling;
            _p.OnProjectStatus?.Invoke(p, OperationStatus.Running);
        }

        var args = BuildArguments();

        var stepName = $"git {_p.Operation}";
        events?.StepRunning(stepName);
        output($"🔄  {_p.RepoRoot}  ({_p.Operation})");

        // 超时（与 MSBuild 同构）：超时后 GitService 会结束 git 子进程
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        if (_p.TimeoutSeconds > 0)
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_p.TimeoutSeconds));

        bool ok = await GitService.RunGitAsync(_p.RepoRoot, args, output, timeoutCts.Token);

        if (ok == false && timeoutCts.IsCancellationRequested && !context.IsCancelled)
            output($"[ERR] git {_p.Operation} timed out after {_p.TimeoutSeconds}s — process killed.");

        if (context.IsCancelled)
        {
            events?.StepCancelled(stepName);
            foreach (var p in _p.Projects)
            {
                p.GitStatus = GitStatus.Idle;
                _p.OnProjectStatus?.Invoke(p, OperationStatus.Cancelled);
            }
            return NodeResult.Cancelled();
        }

        var gitStatus = ok ? GitStatus.Success : GitStatus.Failed;
        var opStatus = ok ? OperationStatus.Succeeded : OperationStatus.Failed;
        foreach (var p in _p.Projects)
        {
            p.GitStatus = gitStatus;
            _p.OnProjectStatus?.Invoke(p, opStatus);
        }

        if (ok) events?.StepSucceeded(stepName); else events?.StepFailed(stepName);
        output(ok ? $"✔  Success." : $"✘  FAILED.");
        output(string.Empty);
        return ok ? NodeResult.Ok() : NodeResult.Fail();
    }

    /// <summary>把 Operation / Branch / Prune / FetchTags 拼成 git 命令行参数。</summary>
    internal string BuildArguments()
    {
        var args = _p.Operation == "fetch"
            ? $"fetch{(_p.Prune ? " --prune" : string.Empty)}"
            : "pull";

        if (_p.Operation == "fetch" && _p.FetchTags) args += " --tags";
        if (!string.IsNullOrWhiteSpace(_p.Branch)) args += $" {_p.Branch.Trim()}";

        return args;
    }
}
