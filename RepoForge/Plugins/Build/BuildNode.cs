using System.IO;
using RepoForge.Models;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Build;

/// <summary>MSBuild 编译节点的构造参数——纯编译，不含脚本。由 <see cref="MSBuildNodeType"/> 内部组装。</summary>
internal sealed class SingleProjectBuildNodeParams
{
    public required ProjectItem Project { get; init; }

    /// <summary>完整的 MSBuild 执行参数（目标 / 配置 / 额外开关 / 输出目录 / 超时）。</summary>
    public required MSBuildRequest Request { get; init; }

    public Action<string, ProjectItem>? OnBuildOutput { get; init; }
    public Action<string, ProjectItem>? OnScriptOutput { get; init; }
}

/// <summary>MSBuild 编译节点。仅编译单个项目，脚本通过 ScriptNode 连线执行。</summary>
internal sealed class MSBuildNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly BuildService _buildService;
    private readonly SingleProjectBuildNodeParams _params;

    public string Name => _params.Project.Name;
    public string OperationType => "MSBuild";

    /// <summary>已解析的执行参数（供测试与诊断）。</summary>
    internal MSBuildRequest Request => _params.Request;

    private bool IsRebuild =>
        string.Equals(_params.Request.Target, "Rebuild", StringComparison.OrdinalIgnoreCase);

    /// <summary>目标为 Build 时显示 Compile；其余目标（Rebuild / Clean / Publish…）直接显示目标名。</summary>
    private string StepName =>
        string.Equals(_params.Request.Target, "Build", StringComparison.OrdinalIgnoreCase)
            ? "Compile"
            : _params.Request.Target;

    public IEnumerable<string> StepNames
    {
        get { yield return StepName; }
    }

    internal MSBuildNode(BuildService buildService, SingleProjectBuildNodeParams parameters)
    {
        _buildService = buildService;
        _params = parameters;
    }

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        var project = _params.Project;
        var step = StepName;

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
        output($"▶  {(IsRebuild ? "Rebuilding" : "Building")}: {project.Name}");
        events?.StepRunning(step);

        // 把实际命令行打印出来，便于验证面板上的参数是否真的生效
        output($"[CMD] msbuild {_params.Request.ToArguments()}");

        bool ok = await BuildService.BuildProjectAsync(_params.Request, output, context.CancellationToken);

        project.BuildStatus = ok ? BuildStatus.Success : BuildStatus.Failed;
        output(ok ? $"✔  {project.Name} — succeeded." : $"✘  {project.Name} — FAILED.");

        if (context.IsCancelled) { events?.StepCancelled(step); return NodeResult.Cancelled(); }
        if (ok) events?.StepSucceeded(step); else events?.StepFailed(step);
        output(string.Empty);
        return ok ? NodeResult.Ok() : NodeResult.Fail();
    }
}
