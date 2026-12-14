using RepoForge.Pipeline;

namespace RepoForge.Models;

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
