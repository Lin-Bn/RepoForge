using System.IO;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

namespace RepoForge.Plugins.Version;

/// <summary>Version Read 节点类型：从版本文件读出版本号并写入 PipelineContext。</summary>
public sealed class VersionReadNodeType : INodeType
{
    public const string TypeId = "VersionRead";

    public string NodeTypeId => TypeId;
    public string DisplayName => "Version Read";
    public string Category => "Version";
    public string Color => "#7B1FA2";
    public PipelineNodeKind Kind => PipelineNodeKind.VersionRead;

    public NodeConfig CreateDefaultConfig() => new VersionReadNodeConfig
    {
        NodeTypeId = TypeId,
        OutputKey = "CurrentVersion"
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
                    Key = nameof(VersionReadNodeConfig.FilePath),
                    DisplayName = "File Path",
                    Description = "版本文件（如 version.h）",
                    ValueType = PropertyValueType.FilePicker,
                    IsRequired = true,
                    Order = 0,
                    FileFilter = "Version files (*.h;*.json;*.cs;*.txt;*.md)|*.h;*.json;*.cs;*.txt;*.md|All files (*.*)|*.*"
                },
                new ParameterDef
                {
                    Key = nameof(VersionReadNodeConfig.OutputKey),
                    DisplayName = "Output Key",
                    Description = "读出的版本号写入 PipelineContext 的键名（供 Version Bump 等后续节点读取）",
                    ValueType = PropertyValueType.TextBox,
                    Order = 1,
                    DefaultValue = "CurrentVersion"
                }
            ]
        }
    ];

    public ValidationResult Validate(NodeConfig config)
        => config is VersionReadNodeConfig c
            ? c.Validate()
            : ValidationResult.Fail($"Version Read 节点需要 {nameof(VersionReadNodeConfig)}，实际为 {config.GetType().Name}。");

    /// <summary>画布节点标题跟随版本文件名。</summary>
    public string? GetNodeTitle(NodeConfig config)
        => config is VersionReadNodeConfig cfg && !string.IsNullOrWhiteSpace(cfg.FilePath)
            ? Path.GetFileName(cfg.FilePath.Trim())
            : null;

    /// <summary>旧模板升级：旧编辑器路径把版本文件存在 <c>VersionFilePath</c> 上。</summary>
    public NodeConfig? MigrateLegacy(PipelineNodeModel node) => new VersionReadNodeConfig
    {
        NodeTypeId = TypeId,
        FilePath = node.VersionFilePath ?? string.Empty,
        OutputKey = "CurrentVersion"
    };

    public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
    {
        if (config is not VersionReadNodeConfig cfg)
            throw new ArgumentException(
                $"需要 {nameof(VersionReadNodeConfig)}，实际为 {config.GetType().Name}。", nameof(config));

        return new VersionReadNode(new VersionReadNodeParams
        {
            FilePath = cfg.FilePath,
            OutputKey = cfg.OutputKey
        });
    }
}
