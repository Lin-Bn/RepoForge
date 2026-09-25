using RepoForge.Pipeline;

namespace RepoForge.Plugins;

/// <summary>
/// 节点工厂契约。插件通过工厂创建具体的 <see cref="IPipelineNode"/> 实例。
/// </summary>
/// <typeparam name="TParams">节点参数类型。</typeparam>
public interface IPipelineNodeFactory<in TParams>
{
    /// <summary>工厂标识，对应 Pipeline 定义中的节点类型名称。</summary>
    string NodeTypeId { get; }

    /// <summary>根据参数创建节点实例。</summary>
    IPipelineNode Create(TParams parameters);
}
