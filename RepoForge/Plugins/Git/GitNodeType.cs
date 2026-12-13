using System.IO;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Git;

/// <summary>
/// Git 节点类型（pull / fetch）。
/// 一个类型覆盖 <see cref="AliasKinds"/> 声明的三个画布种类：<c>Git</c> / <c>GitPull</c> / <c>GitFetch</c>，
/// 因此旧模板里独立的 GitPull / GitFetch 节点会升级到本类型（Operation 由 Kind 决定）。
/// </summary>
public sealed class GitNodeType : INodeType
{
    public const string TypeId = "Git";

    public const string OperationPull = "pull";
    public const string OperationFetch = "fetch";

    public string NodeTypeId => TypeId;
    public string DisplayName => "Git";
    public string Category => "Git";
    public string Color => "#2196F3";
    public PipelineNodeKind Kind => PipelineNodeKind.Git;
    public IReadOnlyList<PipelineNodeKind> AliasKinds { get; } =
        [PipelineNodeKind.GitPull, PipelineNodeKind.GitFetch];

    public NodeConfig CreateDefaultConfig() => new GitNodeConfig
    {
        NodeTypeId = TypeId,
        Remote = "origin",
        Operation = OperationPull,
        Prune = true,
        TimeoutSeconds = 300
    };

    public IReadOnlyList<ParameterGroup> ParameterGroups { get; } =
    [
        new ParameterGroup
        {
            GroupName = "Repository",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(GitNodeConfig.RepoRoot),
                    DisplayName = "Repo Root",
                    Description = "git 仓库根目录",
                    ValueType = PropertyValueType.DirectoryPicker,
                    IsRequired = true,
                    Order = 0
                },
                new ParameterDef
                {
                    Key = nameof(GitNodeConfig.Operation),
                    DisplayName = "Operation",
                    ValueType = PropertyValueType.ComboBox,
                    Order = 1,
                    Options =
                    [
                        new SelectOption { Value = OperationPull,  Display = "pull" },
                        new SelectOption { Value = OperationFetch, Display = "fetch" }
                    ]
                }
            ]
        },
        new ParameterGroup
        {
            GroupName = "Remote",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(GitNodeConfig.Remote),
                    DisplayName = "Remote",
                    Description = "远端名（如 origin）。Branch 选本地分支时用它拼成 \"remote branch\"",
                    ValueType = PropertyValueType.TextBox,
                    Order = 0
                },
                new ParameterDef
                {
                    Key = nameof(GitNodeConfig.Branch),
                    DisplayName = "Branch",
                    Description = "留空 = 跟随当前分支；选项来自仓库（本地 + 远端跟踪），解析不到仓库时退回手输",
                    ValueType = PropertyValueType.ComboBox,
                    AllowEmptyValue = true,   // 空值有语义：跟随当前分支
                    Order = 1
                },
                new ParameterDef
                {
                    Key = nameof(GitNodeConfig.Prune),
                    DisplayName = "Prune (fetch only)",
                    ValueType = PropertyValueType.CheckBox,
                    Order = 2
                },
                new ParameterDef
                {
                    Key = nameof(GitNodeConfig.FetchTags),
                    DisplayName = "Fetch Tags (fetch only)",
                    ValueType = PropertyValueType.CheckBox,
                    Order = 3
                },
                new ParameterDef
                {
                    Key = nameof(GitNodeConfig.TimeoutSeconds),
                    DisplayName = "Timeout (seconds)",
                    Description = "超时后结束 git 进程（0 = 不超时）",
                    ValueType = PropertyValueType.Number,
                    Order = 4,
                    DefaultValue = 300,
                    MinValue = 0,
                    MaxValue = 3600,
                    // 步长由用户直接输入决定（Number 编辑器是文本框）
                }
            ]
        }
    ];

    public ValidationResult Validate(NodeConfig config)
        => config is GitNodeConfig c
            ? c.Validate()
            : ValidationResult.Fail($"Git 节点需要 {nameof(GitNodeConfig)}，实际为 {config.GetType().Name}。");

    // ── 按 Operation 隐藏无效参数 ───────────────────────────────────────────
    // Prune / FetchTags 只对 fetch 生效（见 GitNode.BuildArguments）；
    // Operation = pull 时显示它们会让用户以为勾了就有效。

    public bool IsParameterVisible(NodeConfig config, ParameterDef def)
    {
        if (config is not GitNodeConfig cfg || cfg.Operation != OperationPull) return true;

        return def.Key is not (nameof(GitNodeConfig.Prune) or nameof(GitNodeConfig.FetchTags));
    }

    // ── 动态选项：Branch 从仓库解析（本地 + 远端跟踪），带失效戳缓存 ─────────

    /// <summary>
    /// 「当前分支」选项：值为**空串**，<see cref="GitNode.BuildArguments"/> 会跳过空分支 → 语义上跟随当前分支。
    /// </summary>
    internal static readonly SelectOption CurrentBranchOption =
        new() { Value = string.Empty, Display = "（当前分支）", IsPlaceholder = true };

    private readonly Dictionary<string, (BranchStamp Stamp, IReadOnlyList<SelectOption> Options)> _branchCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _branchLock = new();
    private readonly Dictionary<string, Task<IReadOnlyList<SelectOption>?>> _inFlight =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Branch 的**同步**选项：只读缓存（或「当前分支」占位），**绝不在 UI 线程 spawn git**。
    /// 未选仓库 / 路径不存在时返回 <c>null</c> → 面板退化为文本框，用户仍可手输。
    /// </summary>
    public IReadOnlyList<SelectOption>? GetOptions(NodeConfig config, ParameterDef def)
    {
        if (!TryGetRepoRoot(config, def, out var repoRoot)) return null;

        // 只读缓存（失效戳校验是文件 IO，留给后台任务）；没有缓存就先给占位，
        // 让下拉框立刻出现，完整列表由异步刷新补上。
        // 注意：占位不是权威值，ParameterItemViewModel 不会据此回退用户已配置的分支。
        lock (_branchLock)
            if (_branchCache.TryGetValue(repoRoot, out var cached))
                return cached.Options;

        return [CurrentBranchOption];
    }

    /// <summary>
    /// Branch 的可选项来自仓库（本地分支 + 远端跟踪分支，当前分支排在最前）。
    /// 在后台线程执行——属性面板不会因为 git 慢而卡住 UI。
    /// </summary>
    public Task<IReadOnlyList<SelectOption>?> GetOptionsAsync(NodeConfig config, ParameterDef def)
    {
        if (!TryGetRepoRoot(config, def, out var repoRoot))
            return Task.FromResult<IReadOnlyList<SelectOption>?>(null);

        lock (_inFlight)
        {
            // 同一仓库已有在跑的枚举：共享同一个 Task——绝不能返回 null/旧缓存，
            // 否则占用最后完成的调度会把下拉清空（而且旧结果被版本号丢弃后不会自愈）。
            if (_inFlight.TryGetValue(repoRoot, out var running))
                return running;

            var task = Task.Run<IReadOnlyList<SelectOption>?>(() =>
            {
                try
                {
                    return Directory.Exists(repoRoot) ? LoadBranchOptions(repoRoot) : null;
                }
                finally
                {
                    lock (_inFlight) _inFlight.Remove(repoRoot);
                }
            });

            _inFlight[repoRoot] = task;
            return task;
        }
    }

    private static bool TryGetRepoRoot(NodeConfig config, ParameterDef def, out string repoRoot)
    {
        repoRoot = string.Empty;
        if (config is not GitNodeConfig cfg) return false;
        if (def.Key != nameof(GitNodeConfig.Branch)) return false;
        if (string.IsNullOrWhiteSpace(cfg.RepoRoot) || !Directory.Exists(cfg.RepoRoot)) return false;

        repoRoot = cfg.RepoRoot;
        return true;
    }

    private IReadOnlyList<SelectOption>? LoadBranchOptions(string repoRoot)
    {
        // 面板每次参数写入都会重算选项（TextBox 是逐字触发的），所以必须缓存：
        // 命中时只有几次 stat，未命中才真正 spawn git。
        var stamp = BranchStamp.For(repoRoot);
        lock (_branchLock)
            if (_branchCache.TryGetValue(repoRoot, out var hit) && hit.Stamp == stamp)
                return hit.Options;

        var branches = GitService.ListBranches(repoRoot);
        if (branches.Count == 0) return null;   // 不是可用仓库 → 保持文本框

        var options = new List<SelectOption> { CurrentBranchOption };
        options.AddRange(branches.Select(b => new SelectOption
        {
            Value = b.Name,
            Display = b.IsCurrent ? $"{b.Name}（当前）" : b.Name
        }));

        lock (_branchLock)
        {
            _branchCache[repoRoot] = (stamp, options);

            // 缓存键是用户逐字输入的路径：加个上限，避免长时间使用后无限增长
            if (_branchCache.Count > MaxCachedRepositories)
            {
                var victim = _branchCache.Keys.FirstOrDefault(k =>
                    !string.Equals(k, repoRoot, StringComparison.OrdinalIgnoreCase));
                if (victim != null) _branchCache.Remove(victim);
            }
        }
        return options;
    }

    /// <summary>分支选项缓存的最大仓库数。</summary>
    internal const int MaxCachedRepositories = 32;

    /// <summary>
    /// 分支列表的失效戳：建 / 删分支会改动 <c>refs/heads</c>（或 <c>refs/remotes</c>）目录的 mtime，
    /// 切换分支改动 <c>HEAD</c>，pack 引用改动 <c>packed-refs</c>。
    /// worktree / submodule 的 <c>.git</c> 是指向真实 git 目录的**文件**，此处会解析其 gitdir。
    /// </summary>
    /// <remarks>
    /// 刻意**不**包含仓库根目录的时间戳 —— 构建等与分支无关的写入会造成无谓失效，
    /// 从而在逐字输入时反复 spawn git。
    /// （linked worktree 的 refs 位于 common dir，其 mtime 不在戳内：极端情况下列表会滞后，
    /// 重新选择一次 Repo Root 即可强制刷新。）
    /// </remarks>
    private readonly record struct BranchStamp(
        DateTime Head, DateTime LocalRefs, DateTime RemoteRefs, DateTime PackedRefs)
    {
        public static BranchStamp For(string repoRoot)
        {
            var gitDir = ResolveGitDir(repoRoot);
            return new BranchStamp(
                LastWrite(Path.Combine(gitDir, "HEAD")),
                LastWrite(Path.Combine(gitDir, "refs", "heads")),
                LastWrite(Path.Combine(gitDir, "refs", "remotes")),
                LastWrite(Path.Combine(gitDir, "packed-refs")));
        }

        /// <summary>常规仓库的 <c>.git</c> 是目录；worktree / submodule 则是指向真实 git 目录的文件。</summary>
        private static string ResolveGitDir(string repoRoot)
        {
            var dotGit = Path.Combine(repoRoot, ".git");
            if (!File.Exists(dotGit)) return dotGit;

            try
            {
                const string prefix = "gitdir:";
                var text = File.ReadAllText(dotGit).Trim();
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var target = text[prefix.Length..].Trim();
                    return Path.IsPathRooted(target)
                        ? target
                        : Path.GetFullPath(Path.Combine(repoRoot, target));
                }
            }
            catch
            {
                // 读不到就退回默认路径，最坏情况是缓存不失效
            }

            return dotGit;
        }

        private static DateTime LastWrite(string path)
        {
            try
            {
                if (Directory.Exists(path)) return Directory.GetLastWriteTimeUtc(path);
                if (File.Exists(path)) return File.GetLastWriteTimeUtc(path);
            }
            catch
            {
                // 无权限等 → 视为无时间戳
            }

            return DateTime.MinValue;
        }
    }

    /// <summary>画布节点标题跟随仓库目录名。</summary>
    public string? GetNodeTitle(NodeConfig config)
    {
        if (config is not GitNodeConfig cfg || string.IsNullOrWhiteSpace(cfg.RepoRoot))
            return null;

        return RepoFolderName(cfg.RepoRoot);
    }

    /// <summary>
    /// 旧模板升级：<c>Git</c> / <c>GitPull</c> / <c>GitFetch</c> 三个 Kind 的扁平字段都映射到这里，
    /// Operation 由原 Kind 决定。旧的扁平 <c>TimeoutSeconds</c> 是 MSBuild 语义的字段（Git 面板从未暴露），
    /// 因此不迁移，沿用本类型的默认值。
    /// </summary>
    public NodeConfig? MigrateLegacy(PipelineNodeModel node) => new GitNodeConfig
    {
        NodeTypeId = TypeId,
        RepoRoot = node.RepoRoot ?? string.Empty,
        Operation = node.Kind == PipelineNodeKind.GitFetch ? OperationFetch : OperationPull,
        Prune = node.Prune ?? true
    };

    public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
    {
        if (config is not GitNodeConfig cfg)
            throw new ArgumentException(
                $"需要 {nameof(GitNodeConfig)}，实际为 {config.GetType().Name}。", nameof(config));

        // 程序化路径：按仓库根把运行时项目分组（它们共享一次 git 操作与状态回调）；
        // 编辑器路径没有运行时项目集合 → 合成一个代表该仓库的项目。
        var projects = context.ProjectsInRepo(cfg.RepoRoot);
        if (projects.Count == 0)
            projects = [new ProjectItem { Name = RepoFolderName(cfg.RepoRoot), FilePath = cfg.RepoRoot }];

        return new GitNode(new GitNodeParams
        {
            RepoRoot = cfg.RepoRoot,
            Operation = cfg.Operation,
            Remote = string.IsNullOrWhiteSpace(cfg.Remote) ? "origin" : cfg.Remote,
            Branch = cfg.Branch,
            Prune = cfg.Prune,
            FetchTags = cfg.FetchTags,
            TimeoutSeconds = cfg.TimeoutSeconds,
            Projects = projects,
            OnProjectGitOutput = context.OnProjectGitOutput,
            OnProjectStatus = context.OnProjectStatus
        });
    }

    /// <summary>取仓库根的最后一段目录名（用于节点标题与合成项目名）。</summary>
    internal static string RepoFolderName(string repoRoot)
    {
        var trimmed = repoRoot.Trim();
        var name = Path.GetFileName(trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }
}
