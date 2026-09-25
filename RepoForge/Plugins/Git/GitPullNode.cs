using RepoForge.Models;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Git;

/// <summary>
/// 单仓库 GitPullNode 的构造参数。
/// </summary>
public sealed class GitPullNodeParams
{
    /// <summary>git 仓库根目录。</summary>
    public required string RepoRoot { get; init; }

    /// <summary>属于该仓库的项目列表（用于状态回调）。</summary>
    public required IReadOnlyList<ProjectItem> Projects { get; init; }

    /// <summary>每个项目的 git 输出路由回调（可选）。</summary>
    public Action<string, ProjectItem>? OnProjectGitOutput { get; init; }

    /// <summary>项目状态变化回调（可选）。</summary>
    public Action<ProjectItem, OperationStatus>? OnProjectStatus { get; init; }
}

/// <summary>
/// 单仓库 Git Pull 节点：对一个 git 仓库执行 pull，对应 Summary 树中的一个 TaskSummary。
/// </summary>
public sealed class GitPullNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly GitPullNodeParams _params;

    public string Name => _params.Projects.Count == 1
        ? _params.Projects[0].Name
        : $"{_params.Projects[0].Name} (+{_params.Projects.Count - 1})";

    public string OperationType => "GitPull";

    public IEnumerable<string> StepNames { get; } = ["git pull"];

    public GitPullNode(GitPullNodeParams parameters)
    {
        _params = parameters;
    }

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {

        if (context.IsCancelled)
        {
            foreach (var p in _params.Projects)
            {
                p.GitStatus = GitStatus.Idle;
                _params.OnProjectStatus?.Invoke(p, OperationStatus.Cancelled);
            }
            return NodeResult.Cancelled();
        }

        void combinedOutput(string line)
        {
            context.OnOutput(line);
            foreach (var p in _params.Projects)
                _params.OnProjectGitOutput?.Invoke(line, p);
        }

        foreach (var p in _params.Projects)
        {
            p.GitStatus = GitStatus.Pulling;
            _params.OnProjectStatus?.Invoke(p, OperationStatus.Running);
        }
        events?.StepRunning("git pull");

        combinedOutput($"⬇  {_params.RepoRoot}");
        combinedOutput($"   Projects: {string.Join(", ", _params.Projects.Select(p => p.Name))}");

        bool success = await GitService.RunGitAsync(_params.RepoRoot, "pull", combinedOutput, context.CancellationToken);

        if (context.IsCancelled)
        {
            events?.StepCancelled("git pull");
            foreach (var p in _params.Projects)
            {
                p.GitStatus = GitStatus.Idle;
                _params.OnProjectStatus?.Invoke(p, OperationStatus.Cancelled);
            }
            return NodeResult.Cancelled();
        }

        var gitStatus = success ? GitStatus.Success : GitStatus.Failed;
        var opStatus  = success ? OperationStatus.Succeeded : OperationStatus.Failed;
        foreach (var p in _params.Projects)
        {
            p.GitStatus = gitStatus;
            _params.OnProjectStatus?.Invoke(p, opStatus);
        }

        if (success) events?.StepSucceeded("git pull");
        else         events?.StepFailed("git pull");

        combinedOutput(success ? "✔  Pull succeeded." : "✘  Pull FAILED.");
        combinedOutput(string.Empty);

        return success ? NodeResult.Ok() : NodeResult.Fail();
    }
}
