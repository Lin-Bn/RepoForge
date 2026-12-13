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
