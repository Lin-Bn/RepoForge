using RepoForge.Services;

namespace RepoForge.Plugins.Build;

/// <summary>
/// 内置 Build 插件。向宿主注册 <see cref="MSBuildNodeType"/>。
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
        registry.RegisterNodeType(new MSBuildNodeType(_buildService));
    }
}
