using System.IO;
using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

namespace RepoForge.Plugins.Script;

/// <summary>
/// Script 节点类型：一个文件声明「元数据 + 默认配置 + 参数面板 + 校验 + 建节点」。
/// 两条路径（与 MSBuild 同构）：
///   编辑器 —— 由 <see cref="ScriptNodeConfig.ScriptPath"/> 合成一个项目 + 一个脚本项；
///   程序化 —— 由 <see cref="ScriptNodeConfig.ProjectPaths"/> 经 <see cref="NodeCreationContext"/>
///             解析出运行时项目，取其自身的脚本列表。
/// </summary>
public sealed class ScriptNodeType : INodeType
{
    public const string TypeId = "Script";

    public string NodeTypeId => TypeId;
    public string DisplayName => "Script";
    public string Category => "Script";
    public string Color => "#FF9800";
    public PipelineNodeKind Kind => PipelineNodeKind.Script;

    public NodeConfig CreateDefaultConfig() => new ScriptNodeConfig { NodeTypeId = TypeId };

    public IReadOnlyList<ParameterGroup> ParameterGroups { get; } =
    [
        new ParameterGroup
        {
            GroupName = "Script",
            Parameters =
            [
                new ParameterDef
                {
                    Key = nameof(ScriptNodeConfig.ScriptPath),
                    DisplayName = "Script Path",
                    Description = "Path to a script file (.bat / .cmd / .ps1 / .py / .sh / .exe, ...)",
                    ValueType = PropertyValueType.FilePicker,
                    IsRequired = true,
                    Order = 0,
                    FileFilter = "Script files (*.bat;*.cmd;*.ps1;*.py;*.sh;*.exe)|*.bat;*.cmd;*.ps1;*.py;*.sh;*.exe|All files (*.*)|*.*"
                },
                new ParameterDef
                {
                    Key = nameof(ScriptNodeConfig.Arguments),
                    DisplayName = "Arguments",
                    Description = "追加到脚本命令行的参数（按当前构建配置生效）",
                    ValueType = PropertyValueType.TextBox,
                    Order = 1
                }
            ]
        }
    ];

    public ValidationResult Validate(NodeConfig config)
        => config is ScriptNodeConfig c
            ? c.Validate()
            : ValidationResult.Fail($"Script 节点需要 {nameof(ScriptNodeConfig)}，实际为 {config.GetType().Name}。");

    /// <summary>画布节点标题跟随所选脚本文件名（与旧版「浏览并载入脚本」的行为一致）。</summary>
    public string? GetNodeTitle(NodeConfig config)
    {
        if (config is not ScriptNodeConfig cfg || string.IsNullOrWhiteSpace(cfg.ScriptPath))
            return null;

        return DeriveName(cfg);
    }

    /// <summary>
    /// 旧模板升级：Step 1 之前 Script 节点的配置存放在 <see cref="PipelineNodeModel"/> 的扁平字段上。
    /// <c>ScriptArgs</c> 过去从未被读取，迁移后变为真正生效的脚本参数。
    /// </summary>
    public NodeConfig? MigrateLegacy(PipelineNodeModel node) => new ScriptNodeConfig
    {
        NodeTypeId = TypeId,
        ScriptPath = node.ScriptPath ?? string.Empty,
        Arguments = node.ScriptArgs
    };

    public IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context)
    {
        if (config is not ScriptNodeConfig cfg)
            throw new ArgumentException(
                $"需要 {nameof(ScriptNodeConfig)}，实际为 {config.GetType().Name}。", nameof(config));

        var projectScripts = cfg.ProjectPaths.Count > 0
            ? ResolveFromContext(cfg, context)
            : Synthesize(cfg);

        return new ScriptNode(new ScriptNodeParams
        {
            ProjectScripts = projectScripts,
            OnProjectScriptOutput = context.OnProjectScriptOutput,
            OnProjectStatus = context.OnProjectStatus
        });
    }

    // ── 程序化路径：项目文件路径（键） → 运行时项目 + 其脚本 ────────────────

    internal static List<(ProjectItem Project, IReadOnlyList<ScriptEntry> Scripts)> ResolveFromContext(
        ScriptNodeConfig cfg, NodeCreationContext context)
    {
        var result = new List<(ProjectItem, IReadOnlyList<ScriptEntry>)>();

        foreach (var path in cfg.ProjectPaths)
        {
            var project = context.ResolveProject(path);
            if (project == null) continue;

            // 与旧 MainViewModel 的筛选规则保持一致
            var scripts = project.Scripts
                .Where(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath))
                .ToList();

            if (scripts.Count > 0) result.Add((project, scripts));
        }

        return result;
    }

    // ── 编辑器路径：由配置合成一个项目 + 一个脚本项 ──────────────────────────

    internal static List<(ProjectItem Project, IReadOnlyList<ScriptEntry> Scripts)> Synthesize(ScriptNodeConfig cfg)
    {
        var project = new ProjectItem { Name = DeriveName(cfg) };
        var script = new ScriptEntry
        {
            Name = project.Name,
            ScriptPath = cfg.ScriptPath?.Trim() ?? string.Empty,
            RunAfterBuild = true
        };

        // ScriptService 按 ProjectItem.SelectedConfiguration 作为键去 ScriptEntry.Arguments 取参数，
        // 因此把配置里的单一参数串映到该键上即可生效。
        if (!string.IsNullOrWhiteSpace(cfg.Arguments))
            script.Arguments[project.SelectedConfiguration] = cfg.Arguments;

        return [(project, (IReadOnlyList<ScriptEntry>)[script])];
    }

    /// <summary>由脚本文件名推导节点/项目名；路径为空（如模板里写成 null）时退回 "Script"。</summary>
    private static string DeriveName(ScriptNodeConfig cfg)
    {
        var path = cfg.ScriptPath?.Trim();
        if (string.IsNullOrEmpty(path)) return "Script";

        var name = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrWhiteSpace(name) ? "Script" : name;
    }
}
