using System.IO;
using RepoForge.Models;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Build;

/// <summary>MSBuild 编译节点的构造参数——纯编译，不含脚本。</summary>
public sealed class SingleProjectBuildNodeParams
{
    public required ProjectItem Project { get; init; }
    public Action<string, ProjectItem>? OnBuildOutput { get; init; }
    public Action<string, ProjectItem>? OnScriptOutput { get; init; }
}

/// <summary>MSBuild 编译节点。仅编译单个项目，脚本通过 ScriptNode 连线执行。</summary>
public sealed class MSBuildNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly BuildService _buildService;
    private readonly SingleProjectBuildNodeParams _params;

    public string Name => _params.Project.Name;
    public string OperationType => "MSBuild";

    public IEnumerable<string> StepNames
    {
        get
        {
            yield return _params.Project.DoRebuild ? "Rebuild" : "Compile";
        }
    }

    public MSBuildNode(BuildService buildService, SingleProjectBuildNodeParams parameters)
    {
        _buildService = buildService;
        _params = parameters;
    }

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        var project = _params.Project;
        bool isRebuild = project.DoRebuild;
        var step = isRebuild ? "Rebuild" : "Compile";

        void output(string line)
        {
            context.OnOutput(line);
            _params.OnBuildOutput?.Invoke(line, project);
        }

        if (context.IsCancelled)
        {
            project.BuildStatus = BuildStatus.Skipped;
            output($"⏭  {project.Name} — skipped.");
            return NodeResult.Cancelled();
        }

        project.BuildStatus = BuildStatus.Building;
        output($"▶  {(isRebuild ? "Rebuilding" : "Building")}: {project.Name}");
        events?.StepRunning(step);

        bool ok = await BuildService.BuildProjectAsync(
            project.FilePath, project.SelectedConfiguration, output, context.CancellationToken, isRebuild);

        project.BuildStatus = ok ? BuildStatus.Success : BuildStatus.Failed;
        output(ok ? $"✔  {project.Name} — succeeded." : $"✘  {project.Name} — FAILED.");

        if (context.IsCancelled) { events?.StepCancelled(step); return NodeResult.Cancelled(); }
        if (ok) events?.StepSucceeded(step); else events?.StepFailed(step);
        output(string.Empty);
        return ok ? NodeResult.Ok() : NodeResult.Fail();
    }
}
