namespace RepoForge.Services;

/// <summary>提交结果：区分"真的产生了提交"和"没有可提交内容"，避免日志误导。</summary>
public enum GitCommitResult
{
    Committed,
    NothingToCommit,
    Failed
}

/// <summary>
/// <see cref="GitService"/> 中版本页批量操作会用到的写操作。
/// 抽成接口是为了让 <c>VersionManagerViewModel</c> 可以在测试里注入记录调用顺序的假实现。
/// </summary>
public interface IGitService
{
    Task<GitCommitResult> CommitAsync(string repoRoot, string filePath, string message,
        Action<string> onOutput, CancellationToken cancellationToken = default,
        int timeoutSeconds = GitService.DefaultWriteTimeoutSeconds);

    Task<bool> CreateTagAsync(string repoRoot, string tagName, string? message,
        Action<string> onOutput, CancellationToken cancellationToken = default,
        int timeoutSeconds = GitService.DefaultWriteTimeoutSeconds);

    Task<bool> PushCommitsAsync(string repoRoot, Action<string> onOutput,
        CancellationToken cancellationToken = default,
        int timeoutSeconds = GitService.DefaultWriteTimeoutSeconds);

    Task<bool> PushTagAsync(string repoRoot, string? tagName, Action<string> onOutput,
        CancellationToken cancellationToken = default,
        int timeoutSeconds = GitService.DefaultWriteTimeoutSeconds);
}
