namespace RepoForge.Plugins;

/// <summary>
/// 插件契约。每个插件向宿主注册自己能够创建的节点类型。
/// </summary>
public interface IPlugin
{
    /// <summary>插件唯一标识（如 "RepoForge.Plugins.Build"）。</summary>
    string Id { get; }

    /// <summary>插件显示名称。</summary>
    string DisplayName { get; }

    /// <summary>
    /// 插件激活时由宿主调用，插件在此向 <see cref="IPluginRegistry"/> 注册节点工厂。
    /// </summary>
    void Activate(IPluginRegistry registry);
}
