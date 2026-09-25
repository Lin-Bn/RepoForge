using RepoForge.Pipeline;

namespace RepoForge.Plugins.Git;

public sealed class GitCommitNodeFactory : IPipelineNodeFactory<GitCommitNodeParams>
{
    public string NodeTypeId => "GitCommit";
    public IPipelineNode Create(GitCommitNodeParams p) => new GitCommitNode(p);
}
