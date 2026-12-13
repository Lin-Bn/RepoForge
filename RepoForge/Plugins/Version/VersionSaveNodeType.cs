using System.IO;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Services;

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
                Number(nameof(VersionSaveNodeConfig.Patch), "Patch", 2),
                new ParameterDef
                {
                    Key = nameof(VersionSaveNodeConfig.VersionInputKey),
                    DisplayName = "Version Key",
                    Description = "可选：从流水线上下文取版本号（如 BumpedVersion）；留空则用上面的 Major/Minor/Patch",
                    ValueType = PropertyValueType.TextBox,
                    Order = 3
                }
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
        // 步长由用户直接输入决定（Number 编辑器是文本框）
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

        // 程序化路径优先复用运行时的仓库版本信息；编辑器路径则由配置合成一个。
        // 复制一份：下面会按配置覆盖版本号，绝不能改到版本页正在用的共享实例。
        var repo = (context.ResolveRepo(cfg.RepoRoot) ?? BuildRepoFromConfig(cfg)).Clone();

        // 三项各自独立：null = 沿用仓库/模板中的当前值，避免「设了不生效」或误清零
        if (cfg.Major.HasValue) repo.Major = cfg.Major.Value;
        if (cfg.Minor.HasValue) repo.Minor = cfg.Minor.Value;
        if (cfg.Patch.HasValue) repo.Patch = cfg.Patch.Value;

        return new VersionNode(new VersionNodeParams
        {
            Repos = [repo],
            InputKey = string.IsNullOrWhiteSpace(cfg.VersionInputKey) ? null : cfg.VersionInputKey.Trim()
        });
    }

    /// <summary>
    /// 编辑器路径：由配置合成仓库版本信息。
    /// 若仓库根下存在 <c>.repoforge-template.json</c>，沿用「模板只读 + 写入输出文件」的约定，
    /// 避免把用户选中的 .j2 模板原地渲染成死文件；没有该配置时退回单文件原地写。
    /// </summary>
    private static RepoVersionInfo BuildRepoFromConfig(VersionSaveNodeConfig cfg)
    {
        var repoRoot = cfg.RepoRoot?.Trim() ?? string.Empty;
        var outputPath = cfg.VersionFilePath;
        string? templatePath = null;

        if (repoRoot.Length > 0 && File.Exists(Path.Combine(repoRoot, ".repoforge-template.json")))
        {
            try
            {
                var profile = TemplateProfileService.Load(repoRoot);
                templatePath = VersionService.FindVersionFile(repoRoot, profile);
            }
            catch
            {
                // 仓库不可读 / 目录枚举失败 → 退回单文件模式，由执行期报错
                templatePath = null;
            }
        }

        templatePath ??= outputPath;   // 没有模板配置：选中文件既是模板也是输出（原地写）

        int major = 0, minor = 0, patch = 0;
        try
        {
            if (File.Exists(outputPath) &&
                VersionService.TryParseVersion(File.ReadAllText(outputPath), out var current))
                (major, minor, patch) = current;
        }
        catch
        {
            // 读不到当前版本 → 0.0.0（与 LoadRepoVersion 的既有行为一致）
        }

        return new RepoVersionInfo
        {
            RepoRoot = repoRoot,
            TemplatePath = templatePath,
            VersionFilePath = outputPath,
            Major = major,
            Minor = minor,
            Patch = patch,
            IsGitRepo = repoRoot.Length > 0 && Directory.Exists(Path.Combine(repoRoot, ".git"))
        };
    }
}
