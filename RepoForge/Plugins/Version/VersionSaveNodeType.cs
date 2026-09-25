using System.IO;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

namespace RepoForge.Plugins.Version;

/// <summary>
/// Version Save 节点类型：把版本号写入版本模板文件（可作用于单个仓库）。
/// </summary>
public sealed class VersionSaveNodeType : INodeType
{
    public const string TypeId = "VersionSave";

    public string NodeTypeId => TypeId;
    public string DisplayName => "Version Save";
    public string Category => "Version";
    public string Color => "#9C27B0";
    public PipelineNodeKind Kind => PipelineNodeKind.VersionSave;
    public IReadOnlyList<PipelineNodeKind> AliasKinds { get; } = [PipelineNodeKind.Version];

    public NodeConfig CreateDefaultConfig() => new VersionSaveNodeConfig
    {
        NodeTypeId = TypeId,
        Major = 0,
        Minor = 0,
        Patch = 1
    };

    public IReadOnlyList<ParameterGroup> ParameterGroups { get; } =
    [
        new ParameterGroup
        {
            GroupName = "Version File",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(VersionSaveNodeConfig.VersionFilePath),
                    DisplayName = "Version File Path",
                    Description = "版本模板 / 输出文件（如 version.h）",
                    ValueType = PropertyValueType.FilePicker,
                    IsRequired = true,
                    Order = 0,
                    FileFilter = "Version files (*.h;*.json;*.cs;*.txt;*.md)|*.h;*.json;*.cs;*.txt;*.md|All files (*.*)|*.*"
                },
                new ParameterDef
                {
                    Key = nameof(VersionSaveNodeConfig.RepoRoot),
                    DisplayName = "Repo Root",
                    Description = "可选：指定后节点标题跟随仓库名",
                    ValueType = PropertyValueType.DirectoryPicker,
                    Order = 1
                }
            ]
        },
        new ParameterGroup
        {
            GroupName = "Version",
            Parameters =
            [
                Number(nameof(VersionSaveNodeConfig.Major), "Major", 0),
                Number(nameof(VersionSaveNodeConfig.Minor), "Minor", 1),
                Number(nameof(VersionSaveNodeConfig.Patch), "Patch", 2)
            ]
        }
    ];

    private static ParameterDef Number(string key, string display, int order) => new()
    {
        Key = key,
        DisplayName = display,
        Description = "留空表示沿用版本文件中的当前值",
        ValueType = PropertyValueType.Number,
        Order = order,
        DefaultValue = 0,
        MinValue = 0,
        MaxValue = 9999,
        Step = 1
    };

    public ValidationResult Validate(NodeConfig config)
        => config is VersionSaveNodeConfig c
            ? c.Validate()
            : ValidationResult.Fail($"Version Save 节点需要 {nameof(VersionSaveNodeConfig)}，实际为 {config.GetType().Name}。");

    /// <summary>画布节点标题跟随仓库目录名（未指定仓库时保持类型名）。</summary>
    public string? GetNodeTitle(NodeConfig config)
        => config is VersionSaveNodeConfig cfg && !string.IsNullOrWhiteSpace(cfg.RepoRoot)
            ? FolderName(cfg.RepoRoot)
            : null;

    /// <summary>取路径的最后一段目录名。各个节点类型各自保留，不跨插件引用。</summary>
    private static string FolderName(string path)
    {
        var trimmed = path.Trim();
        var name = Path.GetFileName(
            trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    /// <summary>
    /// 旧模板升级：扁平字段里只有 RepoRoot / VersionFilePath
    ///（旧版本号三件套在扁平模型上不存在，旧行为固定为 0.0.0）。
    /// </summary>
    public NodeConfig? MigrateLegacy(PipelineNodeModel node) => new VersionSaveNodeConfig
    {
        NodeTypeId = TypeId,
        RepoRoot = node.RepoRoot,
        VersionFilePath = node.VersionFilePath ?? string.Empty
    };

    public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
    {
        if (config is not VersionSaveNodeConfig cfg)
            throw new ArgumentException(
                $"需要 {nameof(VersionSaveNodeConfig)}，实际为 {config.GetType().Name}。", nameof(config));

        // 程序化路径优先复用运行时的仓库版本信息；编辑器路径则由配置合成一个
        var repo = context.ResolveRepo(cfg.RepoRoot) ?? new RepoVersionInfo
        {
            RepoRoot = cfg.RepoRoot ?? string.Empty,
            VersionFilePath = cfg.VersionFilePath,
            TemplatePath = cfg.VersionFilePath,
            IsGitRepo = !string.IsNullOrWhiteSpace(cfg.RepoRoot)
        };

        // 三项各自独立：null = 沿用仓库/模板中的当前值，避免「设了不生效」或误清零
        if (cfg.Major.HasValue) repo.Major = cfg.Major.Value;
        if (cfg.Minor.HasValue) repo.Minor = cfg.Minor.Value;
        if (cfg.Patch.HasValue) repo.Patch = cfg.Patch.Value;

        return new VersionNode(new VersionNodeParams { Repos = [repo] });
    }
}
