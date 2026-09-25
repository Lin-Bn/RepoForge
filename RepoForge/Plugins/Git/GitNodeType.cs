using System.IO;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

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
                    Key = nameof(GitNodeConfig.Branch),
                    DisplayName = "Branch",
                    Description = "留空表示使用当前分支",
                    ValueType = PropertyValueType.TextBox,
                    Order = 0
                },
                new ParameterDef
                {
                    Key = nameof(GitNodeConfig.Prune),
                    DisplayName = "Prune (fetch only)",
                    ValueType = PropertyValueType.CheckBox,
                    Order = 1
                },
                new ParameterDef
                {
                    Key = nameof(GitNodeConfig.FetchTags),
                    DisplayName = "Fetch Tags (fetch only)",
                    ValueType = PropertyValueType.CheckBox,
                    Order = 2
                },
                new ParameterDef
                {
                    Key = nameof(GitNodeConfig.TimeoutSeconds),
                    DisplayName = "Timeout (seconds)",
                    Description = "超时后结束 git 进程（0 = 不超时）",
                    ValueType = PropertyValueType.Number,
                    Order = 3,
                    DefaultValue = 300,
                    MinValue = 0,
                    MaxValue = 3600,
                    Step = 30
                }
            ]
        }
    ];

    public ValidationResult Validate(NodeConfig config)
        => config is GitNodeConfig c
            ? c.Validate()
            : ValidationResult.Fail($"Git 节点需要 {nameof(GitNodeConfig)}，实际为 {config.GetType().Name}。");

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
        Prune = node.Prune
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
