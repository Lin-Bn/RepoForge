using RepoForge.Pipeline;

namespace RepoForge.Plugins.Git;

public sealed class GitTagNodeFactory : IPipelineNodeFactory<GitTagNodeParams>
{
    public string NodeTypeId => "GitTag";
    public IPipelineNode Create(GitTagNodeParams p) => new GitTagNode(p);
}
