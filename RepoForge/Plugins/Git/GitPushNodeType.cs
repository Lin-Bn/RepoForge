using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

namespace RepoForge.Plugins.Git;

/// <summary>Git Push 节点类型：推送提交，可选同时推送标签。</summary>
public sealed class GitPushNodeType : INodeType
{
    public const string TypeId = "GitPush";

    public string NodeTypeId => TypeId;
    public string DisplayName => "Git Push";
    public string Category => "Git";
    public string Color => "#0D47A1";
    public PipelineNodeKind Kind => PipelineNodeKind.GitPush;

    public NodeConfig CreateDefaultConfig() => new GitPushNodeConfig
    {
        NodeTypeId = TypeId,
        PushTags = true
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
                    Key = nameof(GitPushNodeConfig.RepoRoot),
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
            GroupName = "Push",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(GitPushNodeConfig.PushTags),
                    DisplayName = "Push Tag",
                    ValueType = PropertyValueType.CheckBox,
                    Order = 0
                },
                new ParameterDef
                {
                    Key = nameof(GitPushNodeConfig.TagName),
                    DisplayName = "Tag Name",
                    Description = "仅当勾选 Push Tag 且填写了标签名时才推送",
                    ValueType = PropertyValueType.TextBox,
                    Order = 1
                }
            ]
        }
    ];

    public ValidationResult Validate(NodeConfig config)
        => config is GitPushNodeConfig c
            ? c.Validate()
            : ValidationResult.Fail($"Git Push 节点需要 {nameof(GitPushNodeConfig)}，实际为 {config.GetType().Name}。");

    public string? GetNodeTitle(NodeConfig config)
        => config is GitPushNodeConfig cfg && !string.IsNullOrWhiteSpace(cfg.RepoRoot)
            ? GitNodeType.RepoFolderName(cfg.RepoRoot)
            : null;

    /// <summary>
    /// 旧模板升级：旧编辑器路径固定 <c>PushTags = true</c>，标签名取自 <c>VersionTagName</c>。
    /// </summary>
    public NodeConfig? MigrateLegacy(PipelineNodeModel node) => new GitPushNodeConfig
    {
        NodeTypeId = TypeId,
        RepoRoot = node.RepoRoot ?? string.Empty,
        TagName = node.VersionTagName,
        PushTags = true
    };

    public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
    {
        if (config is not GitPushNodeConfig cfg)
            throw new ArgumentException(
                $"需要 {nameof(GitPushNodeConfig)}，实际为 {config.GetType().Name}。", nameof(config));

        return new GitPushNode(new GitPushNodeParams
        {
            RepoRoot = cfg.RepoRoot,
            TagName = cfg.TagName,
            PushTags = cfg.PushTags
        });
    }
}
