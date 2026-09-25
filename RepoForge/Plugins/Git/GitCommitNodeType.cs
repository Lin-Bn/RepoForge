using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

namespace RepoForge.Plugins.Git;

/// <summary>Git Commit 节点类型：提交指定文件（留空则提交整个仓库）。</summary>
public sealed class GitCommitNodeType : INodeType
{
    public const string TypeId = "GitCommit";

    public string NodeTypeId => TypeId;
    public string DisplayName => "Git Commit";
    public string Category => "Git";
    public string Color => "#1976D2";
    public PipelineNodeKind Kind => PipelineNodeKind.GitCommit;

    public NodeConfig CreateDefaultConfig() => new GitCommitNodeConfig
    {
        NodeTypeId = TypeId,
        Message = "Bump version"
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
                    Key = nameof(GitCommitNodeConfig.RepoRoot),
                    DisplayName = "Repo Root",
                    Description = "git 仓库根目录",
                    ValueType = PropertyValueType.DirectoryPicker,
                    IsRequired = true,
                    Order = 0
                },
                new ParameterDef
                {
                    Key = nameof(GitCommitNodeConfig.FilePath),
                    DisplayName = "File to Commit",
                    Description = "留空表示提交整个仓库",
                    ValueType = PropertyValueType.FilePicker,
                    Order = 1,
                    FileFilter = "All files (*.*)|*.*"
                },
                new ParameterDef
                {
                    Key = nameof(GitCommitNodeConfig.Message),
                    DisplayName = "Message",
                    Description = "留空则使用 \"Bump version\"",
                    ValueType = PropertyValueType.TextBox,
                    Order = 2
                }
            ]
        }
    ];

    public ValidationResult Validate(NodeConfig config)
        => config is GitCommitNodeConfig c
            ? c.Validate()
            : ValidationResult.Fail($"Git Commit 节点需要 {nameof(GitCommitNodeConfig)}，实际为 {config.GetType().Name}。");

    public string? GetNodeTitle(NodeConfig config)
        => config is GitCommitNodeConfig cfg && !string.IsNullOrWhiteSpace(cfg.RepoRoot)
            ? GitNodeType.RepoFolderName(cfg.RepoRoot)
            : null;

    /// <summary>旧模板升级：旧编辑器路径把 <c>VersionFilePath</c> 当提交目标、<c>Message</c> 当提交信息。</summary>
    public NodeConfig? MigrateLegacy(PipelineNodeModel node) => new GitCommitNodeConfig
    {
        NodeTypeId = TypeId,
        RepoRoot = node.RepoRoot ?? string.Empty,
        FilePath = node.VersionFilePath ?? string.Empty,
        Message = node.Message ?? string.Empty
    };

    public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
    {
        if (config is not GitCommitNodeConfig cfg)
            throw new ArgumentException(
                $"需要 {nameof(GitCommitNodeConfig)}，实际为 {config.GetType().Name}。", nameof(config));

        // 旧编辑器路径的兜底：未指定提交目标时用仓库根（等价于提交全部改动）
        var filePath = string.IsNullOrWhiteSpace(cfg.FilePath) ? cfg.RepoRoot : cfg.FilePath;

        return new GitCommitNode(new GitCommitNodeParams
        {
            RepoRoot = cfg.RepoRoot,
            FilePath = filePath,
            Message = cfg.Message
        });
    }
}
