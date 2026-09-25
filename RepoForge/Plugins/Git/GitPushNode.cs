using RepoForge.Pipeline;
using RepoForge.Services;

using System.IO;

namespace RepoForge.Plugins.Git;

internal sealed class GitPushNodeParams
{
    public required string RepoRoot { get; init; }
    public string? TagName { get; init; }
    public bool PushTags { get; init; } = true;
    public Action<string>? OnOutput { get; init; }
}

internal sealed class GitPushNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly GitService _git = new();
    private readonly GitPushNodeParams _p;

    public string Name => System.IO.Path.GetFileName(_p.RepoRoot.TrimEnd('/', '\\'));
    public string OperationType => "GitPush";
    public IEnumerable<string> StepNames { get; } = ["push"];

    public GitPushNode(GitPushNodeParams parameters) => _p = parameters;

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        void output(string line) { context.OnOutput(line); _p.OnOutput?.Invoke(line); }
        events?.StepRunning("push");

        bool ok = await _git.PushCommitsAsync(_p.RepoRoot, output, context.CancellationToken);
        output(ok ? $"✔  Commits pushed." : $"✘  Push commits failed.");

        if (_p.PushTags && !string.IsNullOrWhiteSpace(_p.TagName))
        {
            bool tagOk = await _git.PushTagAsync(_p.RepoRoot, _p.TagName, output, context.CancellationToken);
            output(tagOk ? $"✔  Tag {_p.TagName} pushed." : $"✘  Push tag failed.");
            if (!tagOk) ok = false;
        }

        if (context.IsCancelled) return NodeResult.Cancelled();
        if (ok) events?.StepSucceeded("push"); else events?.StepFailed("push");
        return ok ? NodeResult.Ok() : NodeResult.Fail();
    }
}
