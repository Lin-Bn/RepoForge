using System.IO;
using RepoForge.Models;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Git;

/// <summary>合并 GitPull + GitFetch 的参数化节点。由 <see cref="GitNodeType"/> 组装。</summary>
internal sealed class GitNodeParams
{
    public required string RepoRoot { get; init; }
    public string Operation { get; init; } = "pull"; // "pull" | "fetch"

    /// <summary>远端名（如 origin）。仅当 <see cref="Branch"/> 是本地分支名时才用得上。</summary>
    public string Remote { get; init; } = "origin";

    public string? Branch { get; init; }
    public bool Prune { get; init; } = true;
    public bool FetchTags { get; init; }
    public int TimeoutSeconds { get; init; } = 120;
    public IReadOnlyList<ProjectItem> Projects { get; init; } = [];
    public Action<string, ProjectItem>? OnProjectGitOutput { get; init; }
    public Action<ProjectItem, OperationStatus>? OnProjectStatus { get; init; }
}

internal sealed class GitNode : IPipelineNode, IOperationTypeProvider, IStepNamesProvider
{
    private readonly GitNodeParams _p;

    /// <summary>远端名列表，仅在需要区分 “远端跟踪分支 / 带斜杠的本地分支” 时才惰性查询。</summary>
    private IReadOnlyList<string>? _remotes;

    public string Name => _p.Projects.Count == 1
        ? _p.Projects[0].Name
        : $"{_p.Projects[0].Name} (+{_p.Projects.Count - 1})";

    public string OperationType => _p.Operation == "fetch" ? "GitFetch" : "GitPull";

    public IEnumerable<string> StepNames => [$"git {_p.Operation}"];

    public GitNode(GitNodeParams parameters) => _p = parameters;

    public async Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events)
    {
        void output(string line)
        {
            context.OnOutput(line);
            foreach (var p in _p.Projects)
                _p.OnProjectGitOutput?.Invoke(line, p);
        }

        if (context.IsCancelled)
        {
            foreach (var p in _p.Projects)
            {
                p.GitStatus = GitStatus.Idle;
                _p.OnProjectStatus?.Invoke(p, OperationStatus.Cancelled);
            }
            return NodeResult.Cancelled();
        }

        foreach (var p in _p.Projects)
        {
            p.GitStatus = GitStatus.Pulling;
            _p.OnProjectStatus?.Invoke(p, OperationStatus.Running);
        }

        // 指定带斜杠的分支时会查一次 `git remote`（见 IsRemoteQualified）：
        // 流水线是在 UI 线程上启动的，同步等子进程会把界面卡住，因此挪到线程池。
        var args = await Task.Run(BuildArguments);

        var stepName = $"git {_p.Operation}";
        events?.StepRunning(stepName);
        output($"🔄  {_p.RepoRoot}  ({_p.Operation})");

        // 超时（与 MSBuild 同构）：超时后 GitService 会结束 git 子进程
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        if (_p.TimeoutSeconds > 0)
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_p.TimeoutSeconds));

        bool ok = await GitService.RunGitAsync(_p.RepoRoot, args, output, timeoutCts.Token);

        if (ok == false && timeoutCts.IsCancellationRequested && !context.IsCancelled)
            output($"[ERR] git {_p.Operation} timed out after {_p.TimeoutSeconds}s — process killed.");

        if (context.IsCancelled)
        {
            events?.StepCancelled(stepName);
            foreach (var p in _p.Projects)
            {
                p.GitStatus = GitStatus.Idle;
                _p.OnProjectStatus?.Invoke(p, OperationStatus.Cancelled);
            }
            return NodeResult.Cancelled();
        }

        var gitStatus = ok ? GitStatus.Success : GitStatus.Failed;
        var opStatus = ok ? OperationStatus.Succeeded : OperationStatus.Failed;
        foreach (var p in _p.Projects)
        {
            p.GitStatus = gitStatus;
            _p.OnProjectStatus?.Invoke(p, opStatus);
        }

        if (ok) events?.StepSucceeded(stepName); else events?.StepFailed(stepName);
        output(ok ? $"✔  Success." : $"✘  FAILED.");
        output(string.Empty);
        return ok ? NodeResult.Ok() : NodeResult.Fail();
    }

    /// <summary>
    /// 拼 git 命令行。
    /// <para>
    /// 关键：<c>git pull|fetch</c> 的位置参数是 <c>[&lt;repository&gt; [&lt;refspec&gt;...]]</c> —— 只给一个裸分支名
    /// 会被当成**仓库名**，报 “… does not appear to be a git repository”。
    /// 因此指定分支时必须给出 <c>remote branch</c> 两段；选项一律排在位置参数之前。
    /// </para>
    /// </summary>
    internal string BuildArguments()
    {
        var isFetch = _p.Operation == "fetch";
        var args = isFetch ? "fetch" : "pull";

        if (isFetch)
        {
            if (_p.Prune) args += " --prune";
            if (_p.FetchTags) args += " --tags";
        }

        if (ResolveUpstream() is { } upstream)
            args += $" {upstream}";

        return args;
    }

    /// <summary>
    /// 把面板选中的分支名规范成 <c>remote branch</c> 两段；空白分支返回 null（即跟随当前分支）。
    /// </summary>
    internal string? ResolveUpstream()
    {
        var branch = _p.Branch?.Trim();
        if (string.IsNullOrWhiteSpace(branch)) return null;

        var slash = branch.IndexOf('/');
        if (slash > 0 && slash < branch.Length - 1 && IsRemoteQualified(branch[..slash]))
            return $"{branch[..slash]} {branch[(slash + 1)..]}";

        // 其余（含 feature/x 这类带斜杠的**本地**分支）都当作本地分支名，补上远端
        return $"{DefaultRemote()} {branch}";
    }

    private string DefaultRemote() => string.IsNullOrWhiteSpace(_p.Remote) ? "origin" : _p.Remote.Trim();

    /// <summary>
    /// 判断分支名的前缀是不是真的远端名。
    /// <c>feature/x</c> 与 <c>origin/main</c> 形状完全一样，不能靠“有斜杠”猜 ——
    /// 前缀等于配置的 Remote 就直接认定，否则查一次 <c>git remote</c>（仅在跨远端分支上发生）。
    /// </summary>
    private bool IsRemoteQualified(string prefix)
    {
        if (string.Equals(prefix, DefaultRemote(), StringComparison.OrdinalIgnoreCase))
            return true;

        _remotes ??= GitService.ListRemotes(_p.RepoRoot);
        return _remotes.Any(r => string.Equals(r, prefix, StringComparison.OrdinalIgnoreCase));
    }
}
