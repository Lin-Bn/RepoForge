using System.Diagnostics;
using System.IO;
using System.Text;
using RepoForge.Models;

namespace RepoForge.Services;

public class GitService : IGitService
{
    /// <summary>
    /// commit / tag / push 这类写操作的默认超时。
    /// 它们此前完全没有超时：一次凭据弹窗或网络卡住就能让整条流水线永久挂起。
    /// </summary>
    public const int DefaultWriteTimeoutSeconds = 300;

    /// <summary>
    /// 分支 / 远端枚举的超时。属性面板会在 UI 线程上同步等待它（见 ListBranches），
    /// 没有上限时一个卡住的仓库就能把界面永久冻住。
    /// </summary>
    internal const int EnumerationTimeoutSeconds = 5;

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
    /// 转义要放进**双引号参数**里的文本（外层引号由调用方加）。
    /// <para>
    /// git 走 CRT 命令行解析：反斜杠**只在引号前特殊** —— <c>2n</c> 个反斜杠后跟引号会被解析成
    /// <c>n</c> 个反斜杠 + 一个字面引号。因此要翻倍的只有「紧邻字面引号」和「紧邻参数末尾（即调用方那个收尾引号）」
    /// 的反斜杠：否则以 <c>\</c> 结尾的文本会连着收尾引号一起被吃掉，<c>\"</c> 这类文本会丢字符；
    /// 而普通 Windows 路径里的单个反斜杠**不能**翻倍，不然消息里的路径会被写坏。
    /// </para>
    /// </summary>
    internal static string EscapeArg(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        var backslashes = 0;

        foreach (var c in value)
        {
            switch (c)
            {
                case '\\':
                    backslashes++;
                    continue;

                case '"':
                    sb.Append('\\', backslashes * 2 + 1).Append('"');
                    backslashes = 0;
                    continue;

                default:
                    sb.Append('\\', backslashes).Append(c);
                    backslashes = 0;
                    continue;
            }
        }

        return sb.Append('\\', backslashes * 2).ToString();
    }

    /// <summary>
    /// Create an annotated or lightweight tag in the given repository.
    /// </summary>
    public async Task<bool> CreateTagAsync(string repoRoot, string tagName,
        string? message, Action<string> onOutput, CancellationToken cancellationToken = default,
        int timeoutSeconds = DefaultWriteTimeoutSeconds)
    {
        string args = string.IsNullOrWhiteSpace(message)
            ? $"tag \"{EscapeArg(tagName)}\""
            : $"tag -a \"{EscapeArg(tagName)}\" -m \"{EscapeArg(message)}\"";
        return await RunGitAsync(repoRoot, args, onOutput, cancellationToken, timeoutSeconds).ConfigureAwait(false);
    }

    /// <summary>
    /// Push commits on the current branch to the remote.
    /// </summary>
    public async Task<bool> PushCommitsAsync(string repoRoot,
        Action<string> onOutput, CancellationToken cancellationToken = default,
        int timeoutSeconds = DefaultWriteTimeoutSeconds)
        => await RunGitAsync(repoRoot, "push", onOutput, cancellationToken, timeoutSeconds).ConfigureAwait(false);

    /// <summary>
    /// Push a specific tag (or all tags) to the remote.
    /// </summary>
    public async Task<bool> PushTagAsync(string repoRoot, string? tagName,
        Action<string> onOutput, CancellationToken cancellationToken = default,
        int timeoutSeconds = DefaultWriteTimeoutSeconds)
    {
        string args = tagName is null ? "push --tags" : $"push origin \"{EscapeArg(tagName)}\"";
        return await RunGitAsync(repoRoot, args, onOutput, cancellationToken, timeoutSeconds).ConfigureAwait(false);
    }

    /// <summary>
    /// Stage a specific file and commit it with the given message.
    /// Returns true on success. “Nothing to commit” 也算成功（例如版本号本来就没变），
    /// 否则 pipeline 会在这里中断，后面的 Tag / Push 都不会执行。
    /// <para>
    /// 提交只包含**这一个路径**：`git add` 之后用 `<c>-- &lt;path&gt;</c>` 限定提交范围。
    /// 早先的 `git commit -m` 没有 pathspec，会把用户先前 `git add` 过的无关文件一起提交。
    /// </para>
    /// </summary>
    public async Task<GitCommitResult> CommitAsync(string repoRoot, string filePath, string message,
        Action<string> onOutput, CancellationToken cancellationToken = default,
        int timeoutSeconds = DefaultWriteTimeoutSeconds)
    {
        var relative = Path.GetRelativePath(repoRoot, filePath);
        if (!await RunGitAsync(repoRoot, $"add \"{EscapeArg(relative)}\"", onOutput, cancellationToken, timeoutSeconds).ConfigureAwait(false))
            return GitCommitResult.Failed;

        // git diff --cached --quiet -- <path>：退出码 0 = 该文件相对 HEAD 无变化（没什么可提交），1 = 有变化。
        // 限定到本文件：否则暂存区里**别的**文件有变化时会被误判成"本文件有变化"。
        if (await RunGitAsync(repoRoot, $"diff --cached --quiet -- \"{EscapeArg(relative)}\"",
                onOutput, cancellationToken, timeoutSeconds).ConfigureAwait(false))
        {
            onOutput($"No staged changes in '{relative}', skipping commit.");
            return GitCommitResult.NothingToCommit;
        }

        var committed = await RunGitAsync(repoRoot, $"commit -m \"{EscapeArg(message)}\" -- \"{EscapeArg(relative)}\"",
            onOutput, cancellationToken, timeoutSeconds).ConfigureAwait(false);
        return committed ? GitCommitResult.Committed : GitCommitResult.Failed;
    }

    /// <summary>
    /// 关闭一切交互式提示：无人值守的流水线里，等用户输入等于永久挂起。
    /// </summary>
    internal static void ApplyNonInteractiveEnvironment(ProcessStartInfo psi)
    {
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";   // 不向终端要凭据，直接失败
        psi.Environment["GCM_INTERACTIVE"] = "never";   // Git Credential Manager 不弹窗
        psi.Environment["GIT_PAGER"] = "cat";           // 不启动分页器
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";    // 并行阶段下避免可选索引锁竞争
    }

    internal static async Task<bool> RunGitAsync(string repoRoot, string arguments,
        Action<string> onOutput, CancellationToken cancellationToken, int timeoutSeconds = 0)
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
        ApplyNonInteractiveEnvironment(psi);

        CancellationTokenSource? timeoutCts = null;
        var token = cancellationToken;
        if (timeoutSeconds > 0)
        {
            timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            token = timeoutCts.Token;
        }

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process == null) return false;
            ChildProcessRegistry.Track(process);

            var stdoutDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stderrDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null) onOutput(e.Data);
                else stdoutDone.TrySetResult(true);   // null 行 = 流 EOF
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null) onOutput($"[ERR] {e.Data}");
                else stderrDone.TrySetResult(true);
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            // ConfigureAwait(false) 是**必需的**：ListBranches 会在 UI 线程上同步等待这个方法
            //（属性面板的选项是同步 API）。若这里捕获了 SynchronizationContext，
            // 被阻塞的 UI 线程永远无法执行续体 → 整个界面死锁。
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            // WaitForExitAsync 只保证进程退出，不保证重定向流已读到 EOF。无参 WaitForExit 会等 EOF，
            // 但孙进程持有管道时会永久挂住；这里改为**有上限**地等两条流的 EOF（最多 2s），
            // 既尽量排空最后几行（往往是失败原因），又不会让调用方（及其 in-flight 标记）永久等待。
            await Task.WhenAny(
                    Task.WhenAll(stdoutDone.Task, stderrDone.Task),
                    Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None))
                .ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            // 取消 / 超时：必须显式结束子进程，否则 git 会在后台继续跑
            try { process?.Kill(entireProcessTree: true); } catch { }
            var command = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "git";
            onOutput(cancellationToken.IsCancellationRequested
                ? $"⏹  git {command} — cancelled."
                : $"✘  git {command} — timed out after {timeoutSeconds}s.");
            return false;
        }
        catch (Exception ex)
        {
            onOutput($"[ERR] Failed to run git {arguments.Split(' ')[0]}: {ex.Message}");
            return false;
        }
        finally
        {
            timeoutCts?.Dispose();
            if (process != null) ChildProcessRegistry.Untrack(process);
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
        var gate = new object();
        void Collect(string line) { lock (gate) lines.Add(line); }

        // %(HEAD) 对当前分支输出 "*"，其余为空格 —— 一次调用同时拿到列表与当前分支
        var ok = RunGitAsync(
            repoRoot,
            "for-each-ref --sort=-committerdate --format=\"%(HEAD)%(refname:short)\" refs/heads refs/remotes",
            Collect,
            CancellationToken.None,
            EnumerationTimeoutSeconds).GetAwaiter().GetResult();

        if (!ok) return [];
        // 取快照再解析：迟到的输出回调可能仍在追加（有上限的 EOF 等待之后亦然）
        lock (gate) return ParseBranches([.. lines]);
    }

    /// <summary>列出仓库的远端名（<c>git remote</c>）；git 不可用 / 不是仓库时返回空列表。</summary>
    public static IReadOnlyList<string> ListRemotes(string repoRoot)
    {
        if (string.IsNullOrWhiteSpace(repoRoot) || !Directory.Exists(repoRoot))
            return [];

        var lines = new List<string>();
        var gate = new object();
        void Collect(string line) { lock (gate) lines.Add(line); }

        var ok = RunGitAsync(repoRoot, "remote", Collect, CancellationToken.None, EnumerationTimeoutSeconds)
            .GetAwaiter().GetResult();

        if (!ok) return [];
        lock (gate) return [.. lines.Select(l => l.Trim()).Where(l => l.Length > 0)];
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
            // stderr 也走同一个回调（"[ERR] ..."），分支名本身不含空白 → 一并过滤，
            // 否则 git 的 warning 会变成一个"分支"。
            if (line.StartsWith("[ERR]", StringComparison.Ordinal)) continue;
            if (line.IndexOfAny([' ', '\t']) >= 0) continue;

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
