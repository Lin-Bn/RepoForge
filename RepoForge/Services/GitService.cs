using System.Diagnostics;
using System.IO;
using System.Text;
using RepoForge.Models;

namespace RepoForge.Services;

public class GitService
{
    /// <summary>
    /// Walk up the directory tree from the project file to find the nearest .git root.
    /// Returns null if no git repository is found.
    /// </summary>
    public static string? FindGitRoot(string projectFilePath)
    {
        // If the path is already a directory, start from it; otherwise start from its parent.
        var dir = Directory.Exists(projectFilePath)
            ? projectFilePath
            : Path.GetDirectoryName(projectFilePath);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir, ".git")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    /// <summary>
    /// Create an annotated or lightweight tag in the given repository.
    /// </summary>
    public async Task<bool> CreateTagAsync(string repoRoot, string tagName,
        string? message, Action<string> onOutput, CancellationToken cancellationToken = default)
    {
        string args = string.IsNullOrWhiteSpace(message)
            ? $"tag \"{tagName}\""
            : $"tag -a \"{tagName}\" -m \"{message}\"";
        return await RunGitAsync(repoRoot, args, onOutput, cancellationToken);
    }

    /// <summary>
    /// Push commits on the current branch to the remote.
    /// </summary>
    public async Task<bool> PushCommitsAsync(string repoRoot,
        Action<string> onOutput, CancellationToken cancellationToken = default)
        => await RunGitAsync(repoRoot, "push", onOutput, cancellationToken);

    /// <summary>
    /// Push a specific tag (or all tags) to the remote.
    /// </summary>
    public async Task<bool> PushTagAsync(string repoRoot, string? tagName,
        Action<string> onOutput, CancellationToken cancellationToken = default)
    {
        string args = tagName is null ? "push --tags" : $"push origin \"{tagName}\"";
        return await RunGitAsync(repoRoot, args, onOutput, cancellationToken);
    }

    /// <summary>
    /// Stage a specific file and commit it with the given message.
    /// Returns true on success. Treats "nothing to commit" as success (exit 0 is not guaranteed
    /// across git versions when the working tree is clean).
    /// </summary>
    public async Task<bool> CommitAsync(string repoRoot, string filePath, string message,
        Action<string> onOutput, CancellationToken cancellationToken = default)
    {
        var relative = Path.GetRelativePath(repoRoot, filePath);
        if (!await RunGitAsync(repoRoot, $"add \"{relative}\"", onOutput, cancellationToken))
            return false;
        return await RunGitAsync(repoRoot, $"commit -m \"{message}\"", onOutput, cancellationToken);
    }

    internal static async Task<bool> RunGitAsync(string repoRoot, string arguments,
        Action<string> onOutput, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process == null) return false;

            process.OutputDataReceived += (_, e) => { if (e.Data != null) onOutput(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) onOutput($"[ERR] {e.Data}"); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            // 取消 / 超时：必须显式结束子进程，否则 git 会在后台继续跑
            try { process?.Kill(entireProcessTree: true); } catch { }
            return false;
        }
        catch (Exception ex)
        {
            onOutput($"[ERR] Failed to run git {arguments.Split(' ')[0]}: {ex.Message}");
            return false;
        }
        finally
        {
            process?.Dispose();
        }
    }

    // ── 分支枚举（供属性面板的 Branch 下拉使用） ────────────────────────────

    /// <summary>一个分支（本地或远端跟踪）。</summary>
    public sealed record GitBranch(string Name, bool IsCurrent);

    /// <summary>
    /// 列出仓库的本地分支与远端跟踪分支（按最近提交时间倒序）。
    /// git 不可用 / 不是仓库 / 路径不存在时返回空列表。
    /// </summary>
    public static IReadOnlyList<GitBranch> ListBranches(string repoRoot)
    {
        if (string.IsNullOrWhiteSpace(repoRoot) || !Directory.Exists(repoRoot))
            return [];

        var lines = new List<string>();
        // %(HEAD) 对当前分支输出 "*"，其余为空格 —— 一次调用同时拿到列表与当前分支
        var ok = RunGitAsync(
            repoRoot,
            "for-each-ref --sort=-committerdate --format=\"%(HEAD)%(refname:short)\" refs/heads refs/remotes",
            lines.Add,
            CancellationToken.None).GetAwaiter().GetResult();

        return ok ? ParseBranches(lines) : [];
    }

    /// <summary>
    /// 解析 <c>for-each-ref --format="%(HEAD)%(refname:short)"</c> 的输出。
    /// 行首 <c>*</c> 表示当前分支；过滤 <c>origin/HEAD</c> 这类符号引用与空行。
    /// </summary>
    internal static IReadOnlyList<GitBranch> ParseBranches(IEnumerable<string> lines)
    {
        var branches = new List<GitBranch>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in lines)
        {
            var line = raw?.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            var isCurrent = line.StartsWith('*');
            var name = isCurrent ? line[1..].Trim() : line;
            if (name.Length == 0) continue;

            // origin/HEAD 之类的符号引用不是可用分支
            if (name.EndsWith("/HEAD", StringComparison.OrdinalIgnoreCase)) continue;

            if (seen.Add(name)) branches.Add(new GitBranch(name, isCurrent));
        }

        return branches;
    }
}
