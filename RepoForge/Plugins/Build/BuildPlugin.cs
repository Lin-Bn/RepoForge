using RepoForge.Services;

namespace RepoForge.Plugins.Build;

/// <summary>
/// 内置 Build 插件。向宿主注册 BuildNodeFactory。
/// </summary>
public sealed class BuildPlugin : IPlugin
{
    private readonly BuildService _buildService;

    public string Id => "RepoForge.Plugins.Build";
    public string DisplayName => "Build";

    public BuildPlugin(BuildService buildService)
    {
        _buildService = buildService;
    }

    public void Activate(IPluginRegistry registry)
    {
        registry.RegisterFactory(new BuildNodeFactory(_buildService));
    }
}
