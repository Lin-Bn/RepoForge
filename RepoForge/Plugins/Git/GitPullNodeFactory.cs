using RepoForge.Pipeline;

namespace RepoForge.Plugins.Git;

/// <summary>
/// GitPullNode 工厂，由 GitPlugin 注册到 PluginLoader。
/// </summary>
public sealed class GitPullNodeFactory : IPipelineNodeFactory<GitPullNodeParams>
{
    public string NodeTypeId => "GitPull";

    public IPipelineNode Create(GitPullNodeParams parameters)
        => new GitPullNode(parameters);
}
