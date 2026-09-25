using RepoForge.Pipeline;

namespace RepoForge.Plugins.Git;

public sealed class GitNodeFactory : IPipelineNodeFactory<GitNodeParams>
{
    public string NodeTypeId => "Git";
    public IPipelineNode Create(GitNodeParams parameters) => new GitNode(parameters);
}
