using RepoForge.Models;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Script;

/// <summary>
/// ScriptNode 的构造参数。由 <see cref="ScriptNodeType"/> 组装，不再作为对外注册单元。
/// </summary>
internal sealed class ScriptNodeParams
{
    /// <summary>要执行的项目及其脚本列表。</summary>
    public required IReadOnlyList<(ProjectItem Project, IReadOnlyList<ScriptEntry> Scripts)> ProjectScripts { get; init; }

    /// <summary>脚本输出路由回调（可选）。</summary>
    public Action<string, ProjectItem>? OnProjectScriptOutput { get; init; }

    /// <summary>项目状态变化回调（可选）。</summary>
    public Action<ProjectItem, OperationStatus>? OnProjectStatus { get; init; }
}

/// <summary>
/// 内置 Script 节点：为多个项目各自顺序执行其脚本列表。
/// </summary>
internal sealed class ScriptNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly ScriptNodeParams _params;

    public string Name => "Scripts";
    public string OperationType => "Script";

    public IEnumerable<string> StepNames
    {
        get
        {
            foreach (var (_, scripts) in _params.ProjectScripts)
                foreach (var s in scripts)
                    yield return $"Script: {s.Name}";
        }
    }

    public ScriptNode(ScriptNodeParams parameters)
    {
        _params = parameters;
    }

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        bool allOk = true;

        foreach (var (project, scripts) in _params.ProjectScripts)
        {
            if (context.IsCancelled)
            {
                _params.OnProjectStatus?.Invoke(project, OperationStatus.Cancelled);
                break;
            }

            var workDir = project.GitOnly
                ? project.FilePath
                : System.IO.Path.GetDirectoryName(project.FilePath) ?? string.Empty;

            _params.OnProjectStatus?.Invoke(project, OperationStatus.Running);
            bool projectOk = true;

            foreach (var script in scripts)
            {
                if (context.IsCancelled) { projectOk = false; break; }

                var stepName = $"Script: {script.Name}";
                context.OnOutput($"📜  Running '{script.Name}' for {project.Name}...");
                events?.StepRunning(stepName);

                bool ok = await ScriptService.RunScriptAsync(
                    script,
                    project.SelectedConfiguration,
                    workDir,
                    context.OnOutput,
                    context.CancellationToken,
                    onDetailOutput: line => _params.OnProjectScriptOutput?.Invoke(line, project));

                if (context.IsCancelled)
                {
                    events?.StepCancelled(stepName);
                    projectOk = false;
                    break;
                }

                if (ok)
                {
                    context.OnOutput($"✔  Script '{script.Name}' — succeeded.");
                    events?.StepSucceeded(stepName);
                }
                else
                {
                    context.OnOutput($"✘  Script '{script.Name}' — FAILED.");
                    events?.StepFailed(stepName);
                    projectOk = false;
                    allOk = false;
                    break;
                }
            }

            var projStatus = context.IsCancelled
                ? OperationStatus.Cancelled
                : (projectOk ? OperationStatus.Succeeded : OperationStatus.Failed);
            _params.OnProjectStatus?.Invoke(project, projStatus);

            if (!projectOk && !context.IsCancelled) break;
        }

        if (context.IsCancelled) return NodeResult.Cancelled();
        return allOk ? NodeResult.Ok() : NodeResult.Fail();
    }
}
