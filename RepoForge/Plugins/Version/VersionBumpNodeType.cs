using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

namespace RepoForge.Plugins.Version;

/// <summary>Version Bump 节点类型：按策略递增 PipelineContext 中的版本号。</summary>
public sealed class VersionBumpNodeType : INodeType
{
    public const string TypeId = "VersionBump";

    public string NodeTypeId => TypeId;
    public string DisplayName => "Version Bump";
    public string Category => "Version";
    public string Color => "#6A1B9A";
    public PipelineNodeKind Kind => PipelineNodeKind.VersionBump;

    public NodeConfig CreateDefaultConfig() => new VersionBumpNodeConfig
    {
        NodeTypeId = TypeId,
        InputKey = "CurrentVersion",
        Strategy = "patch",
        OutputKey = "BumpedVersion"
    };

    public IReadOnlyList<ParameterGroup> ParameterGroups { get; } =
    [
        new ParameterGroup
        {
            GroupName = "Version",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(VersionBumpNodeConfig.InputKey),
                    DisplayName = "Input Key",
                    Description = "从 PipelineContext 读取版本号的键名（通常来自 Version Read）",
                    ValueType = PropertyValueType.TextBox,
                    Order = 0,
                    DefaultValue = "CurrentVersion"
                },
                new ParameterDef
                {
                    Key = nameof(VersionBumpNodeConfig.Strategy),
                    DisplayName = "Strategy",
                    ValueType = PropertyValueType.ComboBox,
                    Order = 1,
                    Options =
                    [
                        new SelectOption { Value = "major", Display = "major" },
                        new SelectOption { Value = "minor", Display = "minor" },
                        new SelectOption { Value = "patch", Display = "patch" }
                    ]
                },
                new ParameterDef
                {
                    Key = nameof(VersionBumpNodeConfig.OutputKey),
                    DisplayName = "Output Key",
                    Description = "递增后的版本号写入 PipelineContext 的键名",
                    ValueType = PropertyValueType.TextBox,
                    Order = 2,
                    DefaultValue = "BumpedVersion"
                }
            ]
        }
    ];

    public ValidationResult Validate(NodeConfig config)
        => config is VersionBumpNodeConfig c
            ? c.Validate()
            : ValidationResult.Fail($"Version Bump 节点需要 {nameof(VersionBumpNodeConfig)}，实际为 {config.GetType().Name}。");

    /// <summary>旧模板升级：旧的 VersionBump 面板无任何可编辑字段，全部用默认值。</summary>
    public NodeConfig? MigrateLegacy(PipelineNodeModel node) => new VersionBumpNodeConfig
    {
        NodeTypeId = TypeId,
        InputKey = "CurrentVersion",
        Strategy = "patch",
        OutputKey = "BumpedVersion"
    };

    public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
    {
        if (config is not VersionBumpNodeConfig cfg)
            throw new ArgumentException(
                $"需要 {nameof(VersionBumpNodeConfig)}，实际为 {config.GetType().Name}。", nameof(config));

        return new VersionBumpNode(new VersionBumpNodeParams
        {
            InputKey = cfg.InputKey,
            Strategy = cfg.Strategy,
            OutputKey = cfg.OutputKey
        });
    }
}
