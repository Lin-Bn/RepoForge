using RepoForge.Pipeline;
using RepoForge.Services;

using System.IO;

namespace RepoForge.Plugins.Git;

internal sealed class GitCommitNodeParams
{
    public required string RepoRoot { get; init; }
    public required string FilePath { get; init; }
    public string Message { get; init; } = string.Empty;
    public Action<string>? OnOutput { get; init; }
}

internal sealed class GitCommitNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly GitService _git = new();
    private readonly GitCommitNodeParams _p;

    public string Name => Path.GetFileName(_p.RepoRoot.TrimEnd('/', '\\'));
    public string OperationType => "GitCommit";
    public IEnumerable<string> StepNames { get; } = ["commit"];

    public GitCommitNode(GitCommitNodeParams parameters) => _p = parameters;

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        void output(string line) { context.OnOutput(line); _p.OnOutput?.Invoke(line); }
        events?.StepRunning("commit");

        var msg = string.IsNullOrWhiteSpace(_p.Message) ? "Bump version" : _p.Message;
        output($"📝  Commit: {_p.FilePath} — {msg}");
        var result = await _git.CommitAsync(_p.RepoRoot, _p.FilePath, msg, output, context.CancellationToken);

        if (context.IsCancelled) return NodeResult.Cancelled();
        output(result switch
        {
            GitCommitResult.Committed => "✔  Committed.",
            GitCommitResult.NothingToCommit => "ℹ  Nothing to commit (already up to date).",
            _ => "✘  Commit failed."
        });
        var ok = result != GitCommitResult.Failed;
        if (ok) events?.StepSucceeded("commit"); else events?.StepFailed("commit");
        return ok ? NodeResult.Ok() : NodeResult.Fail();
    }
}
