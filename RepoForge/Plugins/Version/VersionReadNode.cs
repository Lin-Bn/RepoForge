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

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        events?.StepRunning("read");
        context.OnOutput($"📖  Reading version from {_p.FilePath}");

        try
        {
            // 流水线在 UI 线程上启动，同步读盘会把界面卡住（慢盘/网络盘更明显）
            var content = await Task.Run(
                () => System.IO.File.ReadAllText(_p.FilePath),
                context.CancellationToken).ConfigureAwait(false);
            if (!VersionService.TryParseVersion(content, out var version))
            {
                // 以前这里会把「解析不到」当成 0.0.0 继续往下走，后续 Bump 再把 0.0.0 当成「没有版本」
                var msg = $"✘  No version number found in {_p.FilePath}.";
                context.OnOutput(msg);
                events?.StepFailed("read");
                return NodeResult.Fail(msg);
            }

            context.Set(_p.OutputKey, version);
            context.OnOutput($"✔  Version: {version.Major}.{version.Minor}.{version.Patch}");
            events?.StepSucceeded("read");
            return NodeResult.Ok();
        }
        catch (OperationCanceledException) when (context.IsCancelled)
        {
            // 取消不是失败：与 PipelineExecutor / SummaryEntry 的语义保持一致
            context.OnOutput("⏹  Cancelled.");
            events?.StepCancelled("read");
            return NodeResult.Cancelled();
        }
        catch (Exception ex)
        {
            context.OnOutput($"✘  Failed: {ex.Message}");
            events?.StepFailed("read");
            return NodeResult.Fail(ex.Message);
        }
    }
}
