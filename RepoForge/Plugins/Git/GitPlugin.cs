namespace RepoForge.Plugins.Git;

public sealed class GitPlugin : IPlugin
{
    public string Id => "RepoForge.Plugins.Git";
    public string DisplayName => "Git";

    public void Activate(IPluginRegistry registry)
    {
        registry.RegisterNodeType(new GitNodeType());          // Git / GitPull / GitFetch（别名）
        registry.RegisterNodeType(new GitCommitNodeType());
        registry.RegisterNodeType(new GitTagNodeType());
        registry.RegisterNodeType(new GitPushNodeType());
    }
}
