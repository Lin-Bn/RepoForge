using System.IO;
using RepoForge.Models;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Git;

/// <summary>合并 GitPull + GitFetch 的参数化节点。</summary>
public sealed class GitNodeParams
{
    public required string RepoRoot { get; init; }
    public string Operation { get; init; } = "pull"; // "pull" | "fetch"
    public string? Branch { get; init; }
    public bool Prune { get; init; } = true;
    public bool FetchTags { get; init; }
    public IReadOnlyList<ProjectItem> Projects { get; init; } = [];
    public Action<string, ProjectItem>? OnProjectGitOutput { get; init; }
    public Action<ProjectItem, OperationStatus>? OnProjectStatus { get; init; }
}

public sealed class GitNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly GitNodeParams _p;

    public string Name => _p.Projects.Count == 1
        ? _p.Projects[0].Name
        : $"{_p.Projects[0].Name} (+{_p.Projects.Count - 1})";

    public string OperationType => _p.Operation == "fetch" ? "GitFetch" : "GitPull";

    public IEnumerable<string> StepNames { get; } = ["git"];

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

        var args = _p.Operation == "fetch" ? "fetch --prune" : "pull";
        if (_p.Operation == "fetch" && _p.FetchTags) args += " --tags";
        if (_p.Branch != null) args += $" {_p.Branch}";

        var stepName = $"git {_p.Operation}";
        events?.StepRunning(stepName);
        output($"🔄  {_p.RepoRoot}  ({_p.Operation})");

        bool ok = await GitService.RunGitAsync(_p.RepoRoot, args, output, context.CancellationToken);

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
}
