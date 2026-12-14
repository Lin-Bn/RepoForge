using RepoForge.Pipeline;

namespace RepoForge.Models;

/// <summary>
/// 运行时主题。持久化在 <see cref="AppSettings.ThemeMode"/>，默认 <see cref="ThemeMode.Light"/>。
/// <para>
/// 高对比度使用 RepoForge 自带的高对比色板（黑底 / 白字 / 黄色强调），而不是系统
/// <c>SystemColors</c>：系统高对比色板随 Windows 版本与用户主题变化，无法稳定做 WCAG
/// 对比度回归；自带色板可测试、跨机器一致。
/// </para>
/// </summary>
public enum ThemeMode
{
    Light,
    Dark,
    HighContrast
}

public class ProjectConfig
{
    public List<ProjectEntry> Projects { get; set; } = [];
}

/// <summary>
/// 应用级设置（独立于项目列表持久化），重启后恢复。
/// </summary>
public class AppSettings
{
    public string GlobalConfiguration { get; set; } = "Debug";

    // Build 阶段并行配置
    public StageExecutionMode BuildExecutionMode { get; set; } = StageExecutionMode.Sequential;
    public int BuildMaxParallelism { get; set; } = 4;

    // Git Pull 阶段并行配置
    public StageExecutionMode GitExecutionMode { get; set; } = StageExecutionMode.Parallel;
    public int GitMaxParallelism { get; set; } = 4;

    /// <summary>
    /// 程序化 Git Pull / Fetch 的超时秒数；<c>0</c> = 不超时（默认，保持历史行为）。
    /// 节点编排里的超时来自节点配置，不受此项影响。
    /// </summary>
    public int GitTimeoutSeconds { get; set; }

    /// <summary>
    /// 主窗口程序化构建（MSBuild）的超时秒数；<c>0</c> = 不超时（默认）。
    /// 节点编排里的 MSBuild 节点仍使用自己的 TimeoutSeconds 配置。
    /// </summary>
    public int BuildTimeoutSeconds { get; set; }

    /// <summary>
    /// 载入 projects.json 时是否自动把重名工程改成唯一名字（并重映射依赖）。
    /// 默认开启；设为 false 可保留旧名字（依赖仍可能按名字串台）。
    /// </summary>
    public bool AutoMigrateDuplicateProjectNames { get; set; } = true;

    /// <summary>运行前是否弹出确认表格；默认关闭（高频操作不应被确认打断）。</summary>
    public bool ConfirmBeforeRun { get; set; }

    /// <summary>
    /// 运行完成后是否在窗口不在前台（或已最小化）时弹出系统通知；默认关闭。
    /// 按工作区持久化，与其他设置一起写入 settings.json。
    /// </summary>
    public bool NotifyOnRunComplete { get; set; }

    /// <summary>左侧工程列表是否展开每行的明细（构建方式 / 脚本勾选）；默认紧凑。</summary>
    public bool ExpandProjectDetails { get; set; }

    /// <summary>底部日志/问题面板是否展开；默认折叠，失败时自动展开。</summary>
    public bool ExpandBottomPanel { get; set; }

    /// <summary>
    /// 运行时主题：浅色 / 深色 / 高对比度。默认浅色；未知值（旧版/手改 JSON）按浅色处理。
    /// </summary>
    public ThemeMode ThemeMode { get; set; } = ThemeMode.Light;
}

public class ProjectEntry
{
    public string Name { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public bool IsSelected { get; set; } = true;
    public string SelectedConfiguration { get; set; } = "Debug|Any CPU";
    public List<string> DependencyNames { get; set; } = [];
    public bool DoBuild { get; set; } = true;
    public bool DoRebuild { get; set; } = false;
    public List<ScriptEntry> Scripts { get; set; } = [];
}
