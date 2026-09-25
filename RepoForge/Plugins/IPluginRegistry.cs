using RepoForge.Pipeline;

namespace RepoForge.Plugins;

/// <summary>
/// 插件注册表，由 PluginLoader 实现，供 IPlugin.Activate 使用。
/// </summary>
public interface IPluginRegistry
{
    /// <summary>
    /// 注册一个节点类型（统一入口：元数据 + 默认配置 + 参数面板 + 校验 + 建节点）。
    /// 宿主的工具箱、属性面板与建节点均由此驱动。
    /// </summary>
    void RegisterNodeType(INodeType nodeType);

    /// <summary>注销一个节点类型。</summary>
    void UnregisterNodeType(string nodeTypeId);

    /// <summary>[过渡期] 注册有类型参数的节点工厂，供尚未迁移到 <see cref="INodeType"/> 的节点使用。</summary>
    void RegisterFactory<TParams>(IPipelineNodeFactory<TParams> factory);
}
