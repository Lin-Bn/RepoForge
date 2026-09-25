using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Version;

/// <summary>VersionReadNode 的构造参数。由 <see cref="VersionReadNodeType"/> 组装。</summary>
internal sealed class VersionReadNodeParams
{
    public required string FilePath { get; init; }
    public string OutputKey { get; init; } = "CurrentVersion";
}

/// <summary>从版本文件读取当前版本号并存入 PipelineContext。</summary>
internal sealed class VersionReadNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly VersionReadNodeParams _p;

    public string Name => System.IO.Path.GetFileName(_p.FilePath);
    public string OperationType => "VersionRead";
    public IEnumerable<string> StepNames { get; } = ["read"];

    public VersionReadNode(VersionReadNodeParams parameters) => _p = parameters;

    public Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        events?.StepRunning("read");
        context.OnOutput($"📖  Reading version from {_p.FilePath}");

        try
        {
            var content = System.IO.File.ReadAllText(_p.FilePath);
            var (major, minor, patch) = VersionService.ParseVersion(content);
            context.Set(_p.OutputKey, (major, minor, patch));
            context.OnOutput($"✔  Version: {major}.{minor}.{patch}");
            events?.StepSucceeded("read");
            return Task.FromResult(NodeResult.Ok());
        }
        catch (Exception ex)
        {
            context.OnOutput($"✘  Failed: {ex.Message}");
            events?.StepFailed("read");
            return Task.FromResult(NodeResult.Fail(ex.Message));
        }
    }
}
