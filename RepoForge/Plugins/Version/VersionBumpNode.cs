using RepoForge.Pipeline;

namespace RepoForge.Plugins.Version;

public sealed class VersionBumpNodeParams
{
    public string InputKey { get; init; } = "CurrentVersion";
    public string Strategy { get; init; } = "patch"; // major | minor | patch
    public string OutputKey { get; init; } = "BumpedVersion";
    public Action<string>? OnOutput { get; init; }
}

/// <summary>递增版本号并存入 PipelineContext。</summary>
public sealed class VersionBumpNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly VersionBumpNodeParams _p;

    public string Name => $"Bump:{_p.Strategy}";
    public string OperationType => "VersionBump";
    public IEnumerable<string> StepNames { get; } = ["bump"];

    public VersionBumpNode(VersionBumpNodeParams parameters) => _p = parameters;

    public Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        events?.StepRunning("bump");

        var input = context.Get<(int Major, int Minor, int Patch)>(_p.InputKey);
        if (Equals(input, default((int, int, int))))
        {
            _p.OnOutput?.Invoke($"✘  No version found in context key '{_p.InputKey}'. Run VersionRead first.");
            events?.StepFailed("bump");
            return Task.FromResult(NodeResult.Fail("No input version."));
        }

        (int Major, int Minor, int Patch) bumped = _p.Strategy switch
        {
            "major" => (input.Major + 1, 0, 0),
            "minor" => (input.Major, input.Minor + 1, 0),
            _ => (input.Major, input.Minor, input.Patch + 1)
        };

        context.Set(_p.OutputKey, bumped);
        _p.OnOutput?.Invoke($"🔢  {input.Major}.{input.Minor}.{input.Patch} → {bumped.Major}.{bumped.Minor}.{bumped.Patch} ({_p.Strategy})");
        events?.StepSucceeded("bump");
        return Task.FromResult(NodeResult.Ok());
    }
}
