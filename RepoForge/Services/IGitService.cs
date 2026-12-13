namespace RepoForge.Services;

/// <summary>
/// <see cref="GitService"/> 中版本页批量操作会用到的写操作。
/// 抽成接口是为了让 <c>VersionManagerViewModel</c> 可以在测试里注入记录调用顺序的假实现。
/// </summary>
public interface IGitService
{
    Task<bool> CommitAsync(string repoRoot, string filePath, string message,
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
