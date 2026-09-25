namespace RepoForge.Plugins.Git;

public sealed class GitPlugin : IPlugin
{
    public string Id => "RepoForge.Plugins.Git";
    public string DisplayName => "Git";

    public void Activate(IPluginRegistry registry)
    {
        registry.RegisterFactory(new GitPullNodeFactory());
        registry.RegisterFactory(new GitFetchNodeFactory());
        registry.RegisterFactory(new GitNodeFactory());
        registry.RegisterFactory(new GitCommitNodeFactory());
        registry.RegisterFactory(new GitTagNodeFactory());
        registry.RegisterFactory(new GitPushNodeFactory());
    }
}
