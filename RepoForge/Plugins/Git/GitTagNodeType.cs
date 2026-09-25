using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

namespace RepoForge.Plugins.Git;

/// <summary>Git Tag 节点类型：在指定仓库创建标签。</summary>
public sealed class GitTagNodeType : INodeType
{
    public const string TypeId = "GitTag";

    public string NodeTypeId => TypeId;
    public string DisplayName => "Git Tag";
    public string Category => "Git";
    public string Color => "#1565C0";
    public PipelineNodeKind Kind => PipelineNodeKind.GitTag;

    public NodeConfig CreateDefaultConfig() => new GitTagNodeConfig { NodeTypeId = TypeId };

    public IReadOnlyList<ParameterGroup> ParameterGroups { get; } =
    [
        new ParameterGroup
        {
            GroupName = "Repository",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(GitTagNodeConfig.RepoRoot),
                    DisplayName = "Repo Root",
                    Description = "git 仓库根目录",
                    ValueType = PropertyValueType.DirectoryPicker,
                    IsRequired = true,
                    Order = 0
                }
            ]
        },
        new ParameterGroup
        {
            GroupName = "Tag",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(GitTagNodeConfig.TagName),
                    DisplayName = "Tag Name",
                    Description = "如 v1.0.0",
                    ValueType = PropertyValueType.TextBox,
                    IsRequired = true,
                    Order = 0
                },
                new ParameterDef
                {
                    Key = nameof(GitTagNodeConfig.Message),
                    DisplayName = "Message",
                    Description = "留空则使用 \"Release {TagName}\"",
                    ValueType = PropertyValueType.TextBox,
                    Order = 1
                }
            ]
        }
    ];

    public ValidationResult Validate(NodeConfig config)
        => config is GitTagNodeConfig c
            ? c.Validate()
            : ValidationResult.Fail($"Git Tag 节点需要 {nameof(GitTagNodeConfig)}，实际为 {config.GetType().Name}。");

    public string? GetNodeTitle(NodeConfig config)
        => config is GitTagNodeConfig cfg && !string.IsNullOrWhiteSpace(cfg.RepoRoot)
            ? GitNodeType.RepoFolderName(cfg.RepoRoot)
            : null;

    /// <summary>旧模板升级：旧编辑器路径把 <c>VersionTagName</c> 当标签名、<c>Message</c> 当标签信息。</summary>
    public NodeConfig? MigrateLegacy(PipelineNodeModel node) => new GitTagNodeConfig
    {
        NodeTypeId = TypeId,
        RepoRoot = node.RepoRoot ?? string.Empty,
        TagName = node.VersionTagName ?? string.Empty,
        Message = node.Message ?? string.Empty
    };

    public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
    {
        if (config is not GitTagNodeConfig cfg)
            throw new ArgumentException(
                $"需要 {nameof(GitTagNodeConfig)}，实际为 {config.GetType().Name}。", nameof(config));

        return new GitTagNode(new GitTagNodeParams
        {
            RepoRoot = cfg.RepoRoot,
            TagName = cfg.TagName,
            Message = cfg.Message
        });
    }
}
