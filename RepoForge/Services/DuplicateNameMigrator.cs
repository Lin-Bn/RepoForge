using System.IO;
using RepoForge.Models;

namespace RepoForge.Services;

/// <summary>一次重命名（旧名字 → 唯一新名字）。</summary>
public sealed record NameRename(ProjectEntry Entry, string OldName, string NewName);

/// <summary>一次依赖重映射（旧引用名 → 新名字）。</summary>
public sealed record DependencyRemap(ProjectEntry Entry, string OldValue, string NewValue, string? Note);

/// <summary>迁移计划：<see cref="DuplicateNameMigrator.Plan"/> 只计算，<see cref="DuplicateNameMigrator.Apply"/> 才改数据。</summary>
public sealed class MigrationResult
{
    internal Dictionary<ProjectEntry, string> NewNames { get; } = [];
    internal Dictionary<ProjectEntry, List<string>> NewDependencies { get; } = [];
    internal bool DependencyListsChanged { get; set; }

    public bool Changed => Renames.Count > 0 || Remaps.Count > 0 || DependencyListsChanged;
    public List<NameRename> Renames { get; } = [];
    public List<DependencyRemap> Remaps { get; } = [];
    public List<string> Warnings { get; } = [];

    /// <summary>给输出面板用的逐行说明（不带日志级别前缀）。</summary>
    public IReadOnlyList<string> Describe()
    {
        var lines = new List<string>();
        foreach (var rename in Renames)
            lines.Add($"  · {rename.OldName} → {rename.NewName}   ({rename.Entry.FilePath})");
        foreach (var remap in Remaps)
            lines.Add($"  · 依赖 \"{remap.OldValue}\" → \"{remap.NewValue}\"   ({remap.Entry.FilePath})");
        foreach (var warning in Warnings)
            lines.Add($"  ⚠ {warning}");
        return lines;
    }
}

/// <summary>
/// 旧数据迁移：把 projects.json 里重名的工程改成唯一名字，并同步重映射依赖引用。
/// 规则：同目录优先 → 最长公共路径前缀 → 文件顺序（确定性），无法判定时保留未知依赖并告警。
/// </summary>
public static class DuplicateNameMigrator
{
    private const int MaxNameLength = 180;

    public static bool HasDuplicates(IReadOnlyList<ProjectEntry> entries)
        => entries
            .GroupBy(e => Normalize(e.Name), StringComparer.OrdinalIgnoreCase)
            .Any(g => g.Count() > 1);

    public static MigrationResult Plan(IReadOnlyList<ProjectEntry> entries)
    {
        var result = new MigrationResult();

        // 按**原始名字**分组：改名后仍要能被依赖引用解析到正确的工程
        var groups = entries
            .GroupBy(e => Normalize(e.Name), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var baseName = Normalize(entry.Name);
            if (baseName.Length > MaxNameLength)
            {
                baseName = baseName[..MaxNameLength];
                result.Warnings.Add($"{entry.FilePath} 的名字过长，已截断为 {MaxNameLength} 字符。");
            }

            var candidate = baseName;
            var index = 2;
            while (!used.Add(candidate))
                candidate = $"{baseName} ({index++})";

            result.NewNames[entry] = candidate;
            if (!string.Equals(candidate, entry.Name, StringComparison.Ordinal))
                result.Renames.Add(new NameRename(entry, entry.Name, candidate));
        }

        foreach (var entry in entries)
        {
            var newDependencies = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in entry.DependencyNames)
            {
                var dependency = raw?.Trim() ?? string.Empty;
                if (dependency.Length == 0)
                {
                    result.Warnings.Add($"{entry.FilePath} 含空依赖名，已移除。");
                    continue;
                }

                if (!groups.TryGetValue(dependency, out var candidates))
                {
                    result.Warnings.Add($"未知依赖 \"{dependency}\"（{entry.FilePath}），已保留。");
                    if (seen.Add(dependency)) newDependencies.Add(dependency);
                    continue;
                }

                // 先排除自依赖：同名工程里"自己"不是合法的依赖目标
                var pool = candidates.Where(c => !ReferenceEquals(c, entry)).ToList();
                if (pool.Count == 0)
                {
                    result.Warnings.Add($"自依赖 \"{dependency}\"（{entry.FilePath}），已移除。");
                    continue;
                }

                var chosen = pool.Count == 1 ? pool[0] : ChooseNearest(pool, entry);
                if (candidates.Count > 1)
                {
                    result.Warnings.Add(
                        $"依赖 \"{dependency}\" 有 {candidates.Count} 个同名工程，已映射到 {chosen.FilePath}（{entry.FilePath}）。");
                }

                var newName = result.NewNames[chosen];
                if (!string.Equals(newName, dependency, StringComparison.Ordinal))
                    result.Remaps.Add(new DependencyRemap(entry, dependency, newName, null));

                if (seen.Add(newName)) newDependencies.Add(newName);
            }

            result.NewDependencies[entry] = newDependencies;
            if (!entry.DependencyNames.SequenceEqual(newDependencies, StringComparer.OrdinalIgnoreCase))
                result.DependencyListsChanged = true;
        }

        return result;
    }

    public static void Apply(MigrationResult result)
    {
        foreach (var (entry, name) in result.NewNames) entry.Name = name;
        foreach (var (entry, dependencies) in result.NewDependencies) entry.DependencyNames = dependencies;
    }

    private static string Normalize(string? name)
        => string.IsNullOrWhiteSpace(name) ? "Project" : name.Trim();

    /// <summary>歧义依赖的确定性选择：同目录 → 最长公共前缀 → 原顺序。</summary>
    private static ProjectEntry ChooseNearest(IReadOnlyList<ProjectEntry> candidates, ProjectEntry owner)
    {
        var ownerDirectory = DirectoryOf(owner.FilePath);
        var sameDirectory = candidates.FirstOrDefault(c =>
            string.Equals(DirectoryOf(c.FilePath), ownerDirectory, StringComparison.OrdinalIgnoreCase));
        if (sameDirectory != null) return sameDirectory;

        // OrderByDescending 是稳定排序：并列时保留 projects.json 中的原始顺序
        return candidates
            .OrderByDescending(c => CommonPrefixLength(NormalizePath(c.FilePath), NormalizePath(owner.FilePath)))
            .First();
    }

    private static string DirectoryOf(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        return Directory.Exists(path)
            ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : Path.GetDirectoryName(path) ?? path;
    }

    private static string NormalizePath(string path)
        => (path ?? string.Empty).Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();

    private static int CommonPrefixLength(string a, string b)
    {
        var max = Math.Min(a.Length, b.Length);
        for (var i = 0; i < max; i++)
            if (a[i] != b[i]) return i;

        return max;
    }
}
