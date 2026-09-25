using RepoForge.Pipeline;

namespace RepoForge.Plugins.Git;

public sealed class GitPushNodeFactory : IPipelineNodeFactory<GitPushNodeParams>
{
    public string NodeTypeId => "GitPush";
    public IPipelineNode Create(GitPushNodeParams p) => new GitPushNode(p);
}
