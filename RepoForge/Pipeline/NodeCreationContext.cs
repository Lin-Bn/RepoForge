using RepoForge.Models;
using RepoForge.Models.Pipeline;
using RepoForge.Services;

namespace RepoForge.Pipeline;

/// <summary>
/// 建节点时由宿主注入的运行时上下文。
/// 编辑器路径只提供输出回调；程序化路径额外提供 <see cref="Projects"/> / <see cref="Repos"/>，
/// 供节点按配置中的"键"（路径 / 仓库根）解析出运行时对象。
/// </summary>
public sealed class NodeCreationContext
{
    /// <summary>全局输出回调（写入主输出面板）。</summary>
    public required Action<string> OnOutput { get; init; }

    /// <summary>按项目路由的构建输出（可选）。</summary>
    public Action<string, ProjectItem>? OnProjectBuildOutput { get; init; }

    /// <summary>按项目路由的脚本输出（可选）。</summary>
    public Action<string, ProjectItem>? OnProjectScriptOutput { get; init; }

    /// <summary>按项目路由的 Git 输出（可选）。</summary>
    public Action<string, ProjectItem>? OnProjectGitOutput { get; init; }

    /// <summary>项目级状态回调（可选）。</summary>
    public Action<ProjectItem, OperationStatus>? OnProjectStatus { get; init; }

    /// <summary>运行时项目集合（程序化路径由 MainViewModel 提供）。</summary>
    public IReadOnlyList<ProjectItem> Projects { get; init; } = [];

    /// <summary>运行时仓库版本信息集合。</summary>
    public IReadOnlyList<RepoVersionInfo> Repos { get; init; } = [];

    /// <summary>按项目文件路径解析运行时项目对象（大小写不敏感）。</summary>
    public ProjectItem? ResolveProject(string? filePath)
        => string.IsNullOrWhiteSpace(filePath)
            ? null
            : Projects.FirstOrDefault(p =>
                string.Equals(p.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>返回位于指定 git 根目录下的项目集合。</summary>
    public IReadOnlyList<ProjectItem> ProjectsInRepo(string? repoRoot)
        => string.IsNullOrWhiteSpace(repoRoot)
            ? []
            : [.. Projects.Where(p => string.Equals(
                    GitService.FindGitRoot(p.FilePath), repoRoot, StringComparison.OrdinalIgnoreCase))];

    /// <summary>按仓库根目录解析版本信息对象。</summary>
    public RepoVersionInfo? ResolveRepo(string? repoRoot)
        => string.IsNullOrWhiteSpace(repoRoot)
            ? null
            : Repos.FirstOrDefault(r =>
                string.Equals(r.RepoRoot, repoRoot, StringComparison.OrdinalIgnoreCase));
}
