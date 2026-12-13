using System.IO;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;
using RepoForge.Services;

namespace RepoForge.Plugins.Build;

/// <summary>
/// MSBuild 节点类型：一个文件声明"元数据 + 默认配置 + 参数面板 + 校验 + 建节点"。
/// 宿主（工具箱 / 属性面板 / 建节点 / 校验）全部由本类型驱动，宿主中不再有 MSBuild 专属代码。
/// </summary>
public sealed class MSBuildNodeType : INodeType
{
    public const string TypeId = "MSBuild";

    private readonly BuildService _buildService;

    public MSBuildNodeType(BuildService buildService) => _buildService = buildService;

    public string NodeTypeId => TypeId;
    public string DisplayName => "MSBuild";
    public string Category => "Build";
    public string Color => "#4CAF50";
    public PipelineNodeKind Kind => PipelineNodeKind.MSBuild;

    public NodeConfig CreateDefaultConfig() => new MSBuildNodeConfig
    {
        NodeTypeId = TypeId,
        Configuration = "Debug",
        Platform = "Any CPU",
        Target = "Build",
        Verbosity = "minimal",
        TimeoutSeconds = 300
    };

    public IReadOnlyList<ParameterGroup> ParameterGroups { get; } =
    [
        new ParameterGroup
        {
            GroupName = "Project",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(MSBuildNodeConfig.ProjectPath),
                    DisplayName = "Project Path",
                    Description = "Path to a .csproj / .sln / .vcxproj file",
                    ValueType = PropertyValueType.FilePicker,
                    IsRequired = true,
                    Order = 0,
                    FileFilter = "Project files (*.csproj;*.sln;*.vbproj;*.fsproj;*.vcxproj)|*.csproj;*.sln;*.vbproj;*.fsproj;*.vcxproj|All files (*.*)|*.*"
                },
                new ParameterDef
                {
                    Key = nameof(MSBuildNodeConfig.Configuration),
                    DisplayName = "Configuration",
                    ValueType = PropertyValueType.ComboBox,
                    Order = 1,
                    Options =
                    [
                        new SelectOption { Value = "Debug",   Display = "Debug" },
                        new SelectOption { Value = "Release", Display = "Release" }
                    ]
                },
                new ParameterDef
                {
                    Key = nameof(MSBuildNodeConfig.Platform),
                    DisplayName = "Platform",
                    ValueType = PropertyValueType.ComboBox,
                    Order = 2,
                    Options =
                    [
                        new SelectOption { Value = "Any CPU", Display = "Any CPU" },
                        new SelectOption { Value = "x64",     Display = "x64" },
                        new SelectOption { Value = "x86",     Display = "x86" },
                        new SelectOption { Value = "ARM64",   Display = "ARM64" }
                    ]
                }
            ]
        },
        new ParameterGroup
        {
            GroupName = "Build Options",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(MSBuildNodeConfig.Target),
                    DisplayName = "Target",
                    ValueType = PropertyValueType.ComboBox,
                    Order = 0,
                    Options =
                    [
                        new SelectOption { Value = "Build",   Display = "Build" },
                        new SelectOption { Value = "Rebuild", Display = "Rebuild" },
                        new SelectOption { Value = "Clean",   Display = "Clean" },
                        new SelectOption { Value = "Publish", Display = "Publish" },
                        new SelectOption { Value = "Pack",    Display = "Pack" },
                        new SelectOption { Value = "Restore", Display = "Restore" }
                    ]
                },
                new ParameterDef
                {
                    Key = nameof(MSBuildNodeConfig.Verbosity),
                    DisplayName = "Verbosity",
                    ValueType = PropertyValueType.ComboBox,
                    Order = 1,
                    Options =
                    [
                        new SelectOption { Value = "minimal",    Display = "minimal" },
                        new SelectOption { Value = "normal",     Display = "normal" },
                        new SelectOption { Value = "detailed",   Display = "detailed" },
                        new SelectOption { Value = "diagnostic", Display = "diagnostic" }
                    ]
                },
                new ParameterDef
                {
                    Key = nameof(MSBuildNodeConfig.Switches),
                    DisplayName = "Common Switches",
                    Description = "常用的 MSBuild 布尔开关（可多选）",
                    ValueType = PropertyValueType.CheckBoxList,
                    Order = 2,
                    Options =
                    [
                        new SelectOption { Value = "/m",              Display = "/m  (parallel build)" },
                        new SelectOption { Value = "/restore",        Display = "/restore  (restore before build)" },
                        new SelectOption { Value = "/bl",             Display = "/bl  (binary log)" },
                        new SelectOption { Value = "/warnAsError",    Display = "/warnAsError" },
                        new SelectOption { Value = "/nodeReuse:false", Display = "/nodeReuse:false" },
                        new SelectOption { Value = "/detailedsummary", Display = "/detailedsummary" }
                    ]
                },
                new ParameterDef
                {
                    Key = nameof(MSBuildNodeConfig.ExtraArguments),
                    DisplayName = "Extra Arguments (advanced)",
                    Description = "自由输入的原生参数，用于无界场景，如 /p:WarningLevel=4、/p:PlatformToolset=v143",
                    ValueType = PropertyValueType.MultiLineText,
                    Order = 3
                },
                new ParameterDef
                {
                    Key = nameof(MSBuildNodeConfig.OutputDirectory),
                    DisplayName = "Output Directory",
                    ValueType = PropertyValueType.DirectoryPicker,
                    Order = 4
                },
                new ParameterDef
                {
                    Key = nameof(MSBuildNodeConfig.TimeoutSeconds),
                    DisplayName = "Timeout (seconds)",
                    ValueType = PropertyValueType.Number,
                    Order = 5,
                    DefaultValue = 300,
                    MinValue = 10,
                    MaxValue = 3600,
                    // 步长由用户直接输入决定（Number 编辑器是文本框）
                }
            ]
        }
    ];

    public ValidationResult Validate(NodeConfig config)
        => config is MSBuildNodeConfig c
            ? c.Validate()
            : ValidationResult.Fail($"MSBuild 节点需要 {nameof(MSBuildNodeConfig)}，实际为 {config.GetType().Name}。");

    // ── 画布节点标题：跟随所选工程文件名（与旧版“浏览并载入”的行为一致） ──

    /// <summary>
    /// 已选工程 / 解决方案时，画布节点标题取文件名（不含扩展名）；
    /// 未选时返回 <c>null</c>，由宿主保持原标题不变。
    /// </summary>
    public string? GetNodeTitle(NodeConfig config)
    {
        if (config is not MSBuildNodeConfig cfg || string.IsNullOrWhiteSpace(cfg.ProjectPath))
            return null;

        return Path.GetFileNameWithoutExtension(cfg.ProjectPath.Trim());
    }

    /// <summary>
    /// 旧模板升级：Step 1 之前 MSBuild 节点的配置存放在 <see cref="PipelineNodeModel"/> 的扁平字段上。
    /// 不升级会导致这类模板变成「无 Config」节点 —— 而 MSBuild 已不再有 legacy 兜底分支。
    /// </summary>
    public NodeConfig? MigrateLegacy(PipelineNodeModel node) => new MSBuildNodeConfig
    {
        NodeTypeId = TypeId,
        ProjectPath = node.ProjectName ?? string.Empty,
        Configuration = string.IsNullOrWhiteSpace(node.Configuration) ? "Debug" : node.Configuration,
        Platform = node.Platform,
        Target = string.IsNullOrWhiteSpace(node.Target) ? "Build" : node.Target,
        ExtraArguments = node.ExtraArgs,
        Verbosity = string.IsNullOrWhiteSpace(node.Verbosity) ? "minimal" : node.Verbosity,
        TimeoutSeconds = node.TimeoutSeconds is > 0 ? node.TimeoutSeconds.Value : 300
    };

    // ── 动态选项：Configuration / Platform 由所选工程文件解析（不写死） ──────

    private sealed record ProjectOptions(
        IReadOnlyList<SelectOption> Configurations,
        IReadOnlyList<SelectOption> Platforms);

    private readonly Dictionary<string, (DateTime Stamp, ProjectOptions Options)> _optionsCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _optionsLock = new();

    /// <summary>
    /// Configuration / Platform 的可选项从所选工程文件（.sln / .csproj / .vcproj / .vcxproj）解析；
    /// 未选工程或解析失败时返回 <c>null</c>，面板回退到 <see cref="ParameterDef.Options"/> 的静态默认值。
    /// </summary>
    public IReadOnlyList<SelectOption>? GetOptions(NodeConfig config, ParameterDef def)
    {
        if (config is not MSBuildNodeConfig cfg) return null;
        if (string.IsNullOrWhiteSpace(cfg.ProjectPath)) return null;

        bool wantConfigurations = def.Key == nameof(MSBuildNodeConfig.Configuration);
        bool wantPlatforms = def.Key == nameof(MSBuildNodeConfig.Platform);
        if (!wantConfigurations && !wantPlatforms) return null;

        var options = LoadProjectOptions(cfg.ProjectPath);
        if (options == null) return null;

        return wantConfigurations ? options.Configurations : options.Platforms;
    }

    /// <summary>按路径缓存解析结果；文件修改时间变化时自动失效。</summary>
    private ProjectOptions? LoadProjectOptions(string projectPath)
    {
        if (!File.Exists(projectPath)) return null;

        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(projectPath); }
        catch { return null; }

        lock (_optionsLock)
        {
            if (_optionsCache.TryGetValue(projectPath, out var cached) && cached.Stamp == stamp)
                return cached.Options;

            var configurations = new List<SelectOption>();
            var platforms = new List<SelectOption>();

            foreach (var entry in ConfigurationReader.Read(projectPath))   // 形如 "Debug|x64"
            {
                var parts = entry.Split('|');
                var configuration = parts[0].Trim();
                var platform = parts.Length > 1 ? parts[1].Trim() : "Any CPU";

                if (configuration.Length > 0 && !configurations.Any(o => o.Value == configuration))
                    configurations.Add(new SelectOption { Value = configuration, Display = configuration });
                if (platform.Length > 0 && !platforms.Any(o => o.Value == platform))
                    platforms.Add(new SelectOption { Value = platform, Display = platform });
            }

            if (configurations.Count == 0) return null;
            if (platforms.Count == 0)
                platforms.Add(new SelectOption { Value = "Any CPU", Display = "Any CPU" });

            var options = new ProjectOptions(configurations, platforms);
            _optionsCache[projectPath] = (stamp, options);
            return options;
        }
    }

    /// <summary>
    /// 目标为 Restore 时不需要配置 / 平台 / 构建选项，隐藏这些参数以免用户设置无效值。
    /// </summary>
    public bool IsParameterVisible(NodeConfig config, ParameterDef def)
    {
        if (config is not MSBuildNodeConfig cfg) return true;
        if (!string.Equals(cfg.Target, "Restore", StringComparison.OrdinalIgnoreCase)) return true;

        return def.Key is nameof(MSBuildNodeConfig.ProjectPath)
                      or nameof(MSBuildNodeConfig.Target)
                      or nameof(MSBuildNodeConfig.TimeoutSeconds);
    }

    public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
    {
        if (config is not MSBuildNodeConfig cfg)
            throw new ArgumentException(
                $"MSBuildNodeType 需要 {nameof(MSBuildNodeConfig)}。", nameof(config));

        var project = ResolveProject(cfg, context);

        return new MSBuildNode(_buildService, new SingleProjectBuildNodeParams
        {
            Project = project,
            Request = new MSBuildRequest
            {
                FilePath = project.FilePath,
                Configuration = cfg.Configuration,
                Platform = cfg.Platform ?? "Any CPU",
                Target = string.IsNullOrWhiteSpace(cfg.Target) ? "Build" : cfg.Target,
                Verbosity = cfg.Verbosity,
                Switches = cfg.Switches,
                ExtraArguments = cfg.ExtraArguments,
                OutputDirectory = cfg.OutputDirectory,
                TimeoutSeconds = cfg.TimeoutSeconds
            },
            OnBuildOutput = context.OnProjectBuildOutput,
            // 脚本输出由独立的 Script 节点负责；构建节点只转发构建输出
        });
    }

    /// <summary>
    /// P1-b：配置若携带运行时活对象（程序化编排）则直接使用，保留其勾选/依赖等状态；
    /// 否则（模板/编辑器路径）按 <see cref="MSBuildNodeConfig.ProjectPath"/> 构造等价对象。
    /// </summary>
    private static ProjectItem ResolveProject(MSBuildNodeConfig cfg, NodeCreationContext context)
    {
        if (cfg.Project != null) return cfg.Project;

        var existing = context.ResolveProject(cfg.ProjectPath);
        if (existing != null) return existing;

        bool rebuild = string.Equals(cfg.Target, "Rebuild", StringComparison.OrdinalIgnoreCase);
        return new ProjectItem
        {
            Name = string.IsNullOrWhiteSpace(cfg.ProjectPath)
                ? "(unconfigured)"
                : Path.GetFileNameWithoutExtension(cfg.ProjectPath),
            FilePath = cfg.ProjectPath,
            DoBuild = !rebuild,
            DoRebuild = rebuild,
            SelectedConfiguration = $"{cfg.Configuration}|{cfg.Platform ?? "Any CPU"}"
        };
    }
}
