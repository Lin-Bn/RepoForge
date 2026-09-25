using RepoForge.Models.Pipeline;

namespace RepoForge.Plugins;

/// <summary>
/// 插件注册表，由 PluginLoader 实现，供 IPlugin.Activate 使用。
/// </summary>
public interface IPluginRegistry
{
    /// <summary>注册一个有类型参数的节点工厂。</summary>
    void RegisterFactory<TParams>(IPipelineNodeFactory<TParams> factory);

    /// <summary>注册一个节点描述器（工具箱、属性面板自动发现）。</summary>
    void RegisterDescriptor(INodeDescriptor descriptor);

    /// <summary>卸载一个节点描述器。</summary>
    void UnregisterDescriptor(string nodeTypeId);
}
