using RepoForge.Pipeline;

namespace RepoForge.Plugins.Version;

/// <summary>
/// 内置 Version 插件：提供版本文件的读 / 写 / 递增能力。
/// </summary>
public sealed class VersionPlugin : IPlugin
{
    public string Id => "RepoForge.Plugins.Version";
    public string DisplayName => "Version";

    public void Activate(IPluginRegistry registry)
    {
        registry.RegisterNodeType(new VersionSaveNodeType());
        registry.RegisterNodeType(new VersionReadNodeType());
        registry.RegisterNodeType(new VersionBumpNodeType());
    }
}
