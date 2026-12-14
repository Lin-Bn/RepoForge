using RepoForge.Models;

namespace RepoForge.Services;

/// <summary>
/// 一次构建/脚本运行的完整规划结果。纯数据，不包含任何 UI 或执行状态。
/// </summary>
/// <param name="ToBuild">参与构建/重建的项目（拓扑排序前）。</param>
/// <param name="Ordered">按依赖关系拓扑排序后的构建项目。</param>
/// <param name="ScriptsOnly">只跑脚本、不参与构建的项目。</param>
/// <param name="ScriptProjects">所有需要执行构建后脚本的项目（含既构建又配脚本的项目）。</param>
/// <param name="Waves">按依赖层次划分的构建波次，同一波内互相无依赖。</param>
public sealed record BuildPlan(
    IReadOnlyList<ProjectItem> ToBuild,
    IReadOnlyList<ProjectItem> Ordered,
    IReadOnlyList<ProjectItem> ScriptsOnly,
    IReadOnlyList<ProjectItem> ScriptProjects,
    IReadOnlyList<IReadOnlyList<ProjectItem>> Waves);

/// <summary>
/// 构建规划的纯函数层：从「全部工程 + 已选工程」推导出构建顺序、波次与脚本集合。
/// 不依赖 <c>MainViewModel</c>，不触碰 UI，方便单测锁住既有语义。
/// </summary>
public static class BuildPlanner
{
    /// <summary>
    /// 生成完整构建计划。<paramref name="allProjects"/> 用于解析依赖名（含同名工程取首个、忽略大小写），
    /// <paramref name="selected"/> 为本次勾选的项目。
    /// </summary>
    /// <exception cref="InvalidOperationException">依赖成环时由拓扑排序抛出（保持原语义）。</exception>
    public static BuildPlan Create(IReadOnlyList<ProjectItem> allProjects, IReadOnlyList<ProjectItem> selected)
    {
        var toBuild = SelectForBuild(selected);
        var ordered = OrderForBuild(allProjects, toBuild);
        var projectMap = ordered
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        return new BuildPlan(
            toBuild,
            ordered,
            ScriptsOnlyFor(selected),
            ScriptProjectsFor(selected),
            BuildWaves(ordered, projectMap));
    }

    /// <summary>需要构建/重建的项目。</summary>
    public static List<ProjectItem> SelectForBuild(IEnumerable<ProjectItem> selected)
        => [.. selected.Where(p => !p.GitOnly && (p.DoBuild || p.DoRebuild))];

    /// <summary>
    /// 只跑脚本的项目：未参与构建、但配置了非空路径的 <c>RunAfterBuild</c> 脚本。
    /// </summary>
    public static List<ProjectItem> ScriptsOnlyFor(IEnumerable<ProjectItem> selected)
        => [.. selected.Where(p => !p.GitOnly && !p.DoBuild && !p.DoRebuild &&
                                   p.Scripts.Any(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath)))];

    /// <summary>
    /// 需要在本次运行中执行 <c>RunAfterBuild</c> 脚本的项目（与是否参与构建无关）。
    /// 单独抽成纯函数以便锁住「既构建又配脚本的项目必须执行脚本」这一行为。
    /// </summary>
    public static List<ProjectItem> ScriptProjectsFor(IEnumerable<ProjectItem> selected)
        => [.. selected.Where(p => !p.GitOnly &&
                                   p.Scripts.Any(s => s.RunAfterBuild && !string.IsNullOrWhiteSpace(s.ScriptPath)))];

    /// <summary>
    /// 对构建项目做拓扑排序。依赖按 <see cref="ProjectItem.DependencyNames"/> 匹配
    /// <paramref name="allProjects"/> 中的同名工程（同名取首个、忽略大小写），
    /// 且只保留同样在 <paramref name="toBuild"/> 中的依赖。
    /// </summary>
    /// <exception cref="InvalidOperationException">依赖成环时抛出。</exception>
    public static List<ProjectItem> OrderForBuild(
        IReadOnlyList<ProjectItem> allProjects,
        IReadOnlyList<ProjectItem> toBuild)
    {
        // 同名工程（不同目录）不应让构建直接崩溃：按名字分组取首个，依赖关系按名字匹配
        var projectMap = allProjects
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var buildSet = new HashSet<ProjectItem>(toBuild);

        return TopologicalSorter.Sort(toBuild, p =>
            p.DependencyNames
                .Where(d => projectMap.ContainsKey(d))
                .Select(d => projectMap[d])
                .Where(buildSet.Contains));
    }

    /// <summary>
    /// 将已拓扑排序的项目列表再分层：每一波内的项目互相无依赖，可并行执行。
    /// </summary>
    public static List<List<ProjectItem>> BuildWaves(
        IReadOnlyList<ProjectItem> ordered,
        IReadOnlyDictionary<string, ProjectItem> projectMap)
    {
        var waves = new List<List<ProjectItem>>();
        var assigned = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in ordered)
        {
            int waveIndex = p.DependencyNames
                .Where(dep => assigned.ContainsKey(dep))
                .Select(dep => assigned[dep])
                .DefaultIfEmpty(-1)
                .Max() + 1;

            if (waveIndex >= waves.Count)
                waves.Add([]);
            waves[waveIndex].Add(p);
            assigned[p.Name] = waveIndex;
        }
        return waves;
    }

    /// <summary>脚本节点的项目级状态 → 左列表使用的 <see cref="BuildStatus"/>。</summary>
    public static void ApplyBuildStatus(ProjectItem project, OperationStatus status)
        => project.BuildStatus = status switch
        {
            OperationStatus.Pending => BuildStatus.Pending,
            OperationStatus.Running => BuildStatus.Building,
            OperationStatus.Succeeded => BuildStatus.Success,
            OperationStatus.Failed => BuildStatus.Failed,
            OperationStatus.Cancelled => BuildStatus.Skipped,
            _ => project.BuildStatus
        };
}
