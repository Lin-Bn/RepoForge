using RepoForge.Pipeline;

namespace RepoForge.Plugins.Version;

/// <summary>
/// 内置 Version 插件：提供版本文件写入能力。
/// 注册 <see cref="VersionNodeFactory"/> 以允许在 Pipeline 中创建版本写入节点。
/// </summary>
public sealed class VersionPlugin : IPlugin
{
    public string Id => "RepoForge.Plugins.Version";
    public string DisplayName => "Version";

    public void Activate(IPluginRegistry registry)
    {
        registry.RegisterFactory(new VersionNodeFactory());
        registry.RegisterFactory(new VersionReadNodeFactory());
        registry.RegisterFactory(new VersionBumpNodeFactory());
    }
}
