using RepoForge.Models.Pipeline;

namespace RepoForge.Pipeline;

/// <summary>
/// 节点类型契约：一个节点类型"声明一次"，同时提供元数据、默认配置、参数描述、校验与建节点逻辑。
/// 宿主的工具箱、属性面板、建节点与校验全部由此驱动，因此新增节点类型无需改动宿主代码。
/// </summary>
public interface INodeType
{
    /// <summary>节点类型标识（如 "MSBuild"），与 <see cref="NodeConfig.NodeTypeId"/> 对应。</summary>
    string NodeTypeId { get; }

    /// <summary>工具箱 / 画布显示名。</summary>
    string DisplayName { get; }

    /// <summary>工具箱分组名。</summary>
    string Category { get; }

    /// <summary>画布节点主题色（#RRGGBB）。</summary>
    string Color { get; }

    /// <summary>对应的既有节点种类，供画布与摘要复用。</summary>
    PipelineNodeKind Kind { get; }

    /// <summary>
    /// 可选：本类型同时覆盖的**其他**画布节点种类（如 <c>Git</c> 覆盖 <c>GitPull</c>/<c>GitFetch</c>）。
    /// 宿主按 Kind 查类型（工具箱去重、旧模板升级）时会一并命中这些别名。
    /// </summary>
    IReadOnlyList<PipelineNodeKind> AliasKinds => [];

    /// <summary>创建一个该类型的默认配置。</summary>
    NodeConfig CreateDefaultConfig();

    /// <summary>
    /// 可选：本节点类型使用的配置类型（用于模板里 <c>$type</c> 的反序列化注册）。
    /// <para>
    /// 外部插件必须让宿主管道能解析到自己的配置类型；返回 <c>null</c> 时，
    /// <see cref="Plugins.PluginLoader"/> 会用 <see cref="CreateDefaultConfig"/> 的运行时类型兜底登记。
    /// </para>
    /// </summary>
    Type? ConfigType => null;

    /// <summary>属性面板的数据源（参数分组）。</summary>
    IReadOnlyList<ParameterGroup> ParameterGroups { get; }

    /// <summary>
    /// 可选：为某个参数**动态**提供下拉选项（例如按所选工程文件解析 Configuration / Platform）。
    /// 返回 <c>null</c> 表示使用 <see cref="ParameterDef.Options"/> 中声明的静态选项。
    /// </summary>
    IReadOnlyList<SelectOption>? GetOptions(NodeConfig config, ParameterDef def) => null;

    /// <summary>
    /// 可选：动态选项的**异步**版本。属性面板在后台调用它，避免在 UI 线程上等待
    /// 文件系统/子进程（例如 Git 分支枚举）。默认直接返回 <see cref="GetOptions"/> 的结果。
    /// </summary>
    Task<IReadOnlyList<SelectOption>?> GetOptionsAsync(NodeConfig config, ParameterDef def)
        => Task.FromResult(GetOptions(config, def));

    /// <summary>
    /// 可选：某参数在当前配置下是否应当显示（默认显示）。
    /// 用于隐藏对当前 Target 无效的参数，避免用户设置一个不会生效的值。
    /// </summary>
    bool IsParameterVisible(NodeConfig config, ParameterDef def) => true;

    /// <summary>
    /// 可选：按当前配置推导画布上的节点标题（例如跟随所选工程文件名）。
    /// 返回 <c>null</c> / 空白表示保持现有标题不变（不覆盖用户在模板中保存的标题）。
    /// </summary>
    string? GetNodeTitle(NodeConfig config) => null;

    /// <summary>
    /// 可选：把 Step 1 之前的「扁平字段」旧模板节点转成本类型的配置（旧模板自动升级）。
    /// 返回 <c>null</c> 表示该 Kind 尚未迁移或不支持升级，宿主会保留其既有兜底路径。
    /// </summary>
    NodeConfig? MigrateLegacy(PipelineNodeModel node) => null;

    /// <summary>校验配置是否可执行。</summary>
    ValidationResult Validate(NodeConfig config);

    /// <summary>
    /// 用配置 + 运行时上下文创建可执行节点。
    /// 程序化编排时 <see cref="NodeCreationContext"/> 提供运行时对象集合；
    /// 模板/编辑器编排时配置由模板反序列化而来。
    /// </summary>
    IPipelineNode CreateNode(NodeConfig config, NodeCreationContext context);
}
