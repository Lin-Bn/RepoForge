using RepoForge.Pipeline;

namespace RepoForge.Plugins.Git;

/// <summary>
/// GitFetchNode 工厂，由 GitPlugin 注册到 PluginLoader。
/// </summary>
public sealed class GitFetchNodeFactory : IPipelineNodeFactory<GitFetchNodeParams>
{
    public string NodeTypeId => "GitFetch";

    public IPipelineNode Create(GitFetchNodeParams parameters)
        => new GitFetchNode(parameters);
}
