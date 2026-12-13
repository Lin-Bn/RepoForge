using RepoForge.Pipeline;

namespace RepoForge.Plugins.Version;

/// <summary>VersionBumpNode 的构造参数。由 <see cref="VersionBumpNodeType"/> 组装。</summary>
internal sealed class VersionBumpNodeParams
{
    public string InputKey { get; init; } = "CurrentVersion";
    public string Strategy { get; init; } = "patch"; // major | minor | patch
    public string OutputKey { get; init; } = "BumpedVersion";
}

/// <summary>递增版本号并存入 PipelineContext。</summary>
internal sealed class VersionBumpNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly VersionBumpNodeParams _p;

    public string Name => $"Bump:{_p.Strategy}";
    public string OperationType => "VersionBump";
    public IEnumerable<string> StepNames { get; } = ["bump"];

    public VersionBumpNode(VersionBumpNodeParams parameters) => _p = parameters;

    public Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        events?.StepRunning("bump");

        // 用可空元组区分「没有这个 key」与「真的是 0.0.0」—— 后者是合法版本号
        var input = context.Get<(int Major, int Minor, int Patch)?>(_p.InputKey);
        if (input is not { } version)
        {
            context.OnOutput($"✘  No version found in context key '{_p.InputKey}'. Run VersionRead first.");
            events?.StepFailed("bump");
            return Task.FromResult(NodeResult.Fail("No input version."));
        }

        (int Major, int Minor, int Patch) bumped = _p.Strategy switch
        {
            "major" => (version.Major + 1, 0, 0),
            "minor" => (version.Major, version.Minor + 1, 0),
            _ => (version.Major, version.Minor, version.Patch + 1)
        };

        context.Set(_p.OutputKey, bumped);
        context.OnOutput($"🔢  {version.Major}.{version.Minor}.{version.Patch} → {bumped.Major}.{bumped.Minor}.{bumped.Patch} ({_p.Strategy})");
        events?.StepSucceeded("bump");
        return Task.FromResult(NodeResult.Ok());
    }
}
