using RepoForge.Models;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Version;

/// <summary>
/// VersionNode 的构造参数。
/// </summary>
public sealed class VersionNodeParams
{
    /// <summary>要写入版本的仓库版本信息列表。</summary>
    public required IReadOnlyList<RepoVersionInfo> Repos { get; init; }

    /// <summary>目标版本号（major.minor.patch）。若为 null 则使用各 RepoVersionInfo 中的当前值。</summary>
    public (int Major, int Minor, int Patch)? TargetVersion { get; init; }

    /// <summary>输出回调（可选）。</summary>
    public Action<string>? OnOutput { get; init; }
}

/// <summary>
/// 内置 Version 节点：将版本号写入一个或多个仓库的版本模板文件。
/// </summary>
public sealed class VersionNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly VersionNodeParams _params;

    public string Name => _params.Repos.Count == 1
        ? $"Version: {_params.Repos[0].RepoName}"
        : $"Version: {_params.Repos.Count} repos";

    public string OperationType => "Version";

    public IEnumerable<string> StepNames =>
        _params.Repos.Select(r => $"Save {r.RepoName}");

    public VersionNode(VersionNodeParams parameters)
    {
        _params = parameters;
    }

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        bool allOk = true;

        foreach (var repo in _params.Repos)
        {
            var stepName = $"Save {repo.RepoName}";

            if (context.IsCancelled)
            {
                events?.StepCancelled(stepName);
                return NodeResult.Cancelled();
            }

            events?.StepRunning(stepName);

            if (!repo.HasVersionFile)
            {
                var msg = $"⚠  {repo.RepoName} — no version template file found, skipped.";
                context.OnOutput(msg);
                _params.OnOutput?.Invoke(msg);
                events?.StepFailed(stepName);
                allOk = false;
                continue;
            }

            // 如果指定了统一目标版本则覆写
            if (_params.TargetVersion.HasValue)
            {
                var (maj, min, pat) = _params.TargetVersion.Value;
                repo.Major = maj;
                repo.Minor = min;
                repo.Patch = pat;
            }

            try
            {
                // IO 操作在后台线程执行，不阻塞 UI
                await Task.Run(() => VersionService.SaveVersion(repo), context.CancellationToken);

                var dest = repo.VersionFilePath ?? repo.TemplatePath;
                var msg = $"✔  {repo.RepoName} — saved {repo.TagName} → {dest}";
                context.OnOutput(msg);
                _params.OnOutput?.Invoke(msg);
                events?.StepSucceeded(stepName);
            }
            catch (OperationCanceledException)
            {
                events?.StepCancelled(stepName);
                return NodeResult.Cancelled();
            }
            catch (Exception ex)
            {
                var msg = $"✘  {repo.RepoName} — failed to save version: {ex.Message}";
                context.OnOutput(msg);
                _params.OnOutput?.Invoke(msg);
                events?.StepFailed(stepName);
                allOk = false;
            }
        }

        return allOk ? NodeResult.Ok() : NodeResult.Fail();
    }
}
