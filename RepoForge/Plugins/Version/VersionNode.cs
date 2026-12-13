using RepoForge.Models;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Version;

/// <summary>
/// VersionNode 的构造参数。由 <see cref="VersionSaveNodeType"/> 组装，不再作为对外注册单元。
/// </summary>
internal sealed class VersionNodeParams
{
    /// <summary>要写入版本的仓库版本信息列表。</summary>
    public required IReadOnlyList<RepoVersionInfo> Repos { get; init; }

    /// <summary>
    /// 可选的上下文 key：非空时从流水线上下文取版本号。
    /// 没指定时沿用各 <see cref="RepoVersionInfo"/> 上已由节点类型写入的版本号。
    /// </summary>
    public string? InputKey { get; init; }
}

/// <summary>
/// 内置 Version 节点：将版本号写入一个或多个仓库的版本模板文件。
/// </summary>
internal sealed class VersionNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly VersionNodeParams _params;

    public string Name => _params.Repos.Count == 1
        ? $"Version: {_params.Repos[0].RepoName}"
        : $"Version: {_params.Repos.Count} repos";

    public string OperationType => "Version";

    /// <summary>本节点实际要写入的仓库版本信息（测试/诊断用）。</summary>
    internal IReadOnlyList<RepoVersionInfo> Repos => _params.Repos;

    public IEnumerable<string> StepNames =>
        _params.Repos.Select(r => $"Save {r.RepoName}");

    public VersionNode(VersionNodeParams parameters)
    {
        _params = parameters;
    }

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        bool allOk = true;

        // 打通 Read → Bump → Save：从上下文取运行时版本号（静态三件套做不到这一点）
        (int Major, int Minor, int Patch)? fromContext = null;
        if (!string.IsNullOrWhiteSpace(_params.InputKey))
        {
            fromContext = context.Get<(int Major, int Minor, int Patch)?>(_params.InputKey);
            if (fromContext is null)
            {
                var msg = $"✘  No version found in context key '{_params.InputKey}'. " +
                          "Run VersionRead / VersionBump before this node.";
                context.OnOutput(msg);
                return NodeResult.Fail(msg);
            }
        }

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
                events?.StepFailed(stepName);
                allOk = false;
                continue;
            }

            // 上下文值优先；没有则沿用节点创建时写入 repo 的三件套
            if (fromContext is { } contextVersion)
            {
                repo.Major = contextVersion.Major;
                repo.Minor = contextVersion.Minor;
                repo.Patch = contextVersion.Patch;
            }

            try
            {
                // IO 操作在后台线程执行，不阻塞 UI
                await Task.Run(() => VersionService.SaveVersion(repo), context.CancellationToken);

                var dest = repo.VersionFilePath ?? repo.TemplatePath;
                var msg = $"✔  {repo.RepoName} — saved {repo.TagName} → {dest}";
                context.OnOutput(msg);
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
                events?.StepFailed(stepName);
                allOk = false;
            }
        }

        return allOk ? NodeResult.Ok() : NodeResult.Fail();
    }
}
