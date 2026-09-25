using RepoForge.Pipeline;
using RepoForge.Services;

using System.IO;

namespace RepoForge.Plugins.Git;

internal sealed class GitTagNodeParams
{
    public required string RepoRoot { get; init; }
    public required string TagName { get; init; }
    public string Message { get; init; } = string.Empty;
    public Action<string>? OnOutput { get; init; }
}

internal sealed class GitTagNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly GitService _git = new();
    private readonly GitTagNodeParams _p;

    public string Name => System.IO.Path.GetFileName(_p.RepoRoot.TrimEnd('/', '\\'));
    public string OperationType => "GitTag";
    public IEnumerable<string> StepNames { get; } = ["tag"];

    public GitTagNode(GitTagNodeParams parameters) => _p = parameters;

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        void output(string line) { context.OnOutput(line); _p.OnOutput?.Invoke(line); }
        events?.StepRunning("tag");

        var msg = string.IsNullOrWhiteSpace(_p.Message) ? $"Release {_p.TagName}" : _p.Message;
        output($"🏷  Tag: {_p.TagName}");
        bool ok = await _git.CreateTagAsync(_p.RepoRoot, _p.TagName, msg, output, context.CancellationToken);

        if (context.IsCancelled) return NodeResult.Cancelled();
        output(ok ? $"✔  Tag {_p.TagName} created." : $"✘  Tag creation failed.");
        if (ok) events?.StepSucceeded("tag"); else events?.StepFailed("tag");
        return ok ? NodeResult.Ok() : NodeResult.Fail();
    }
}
