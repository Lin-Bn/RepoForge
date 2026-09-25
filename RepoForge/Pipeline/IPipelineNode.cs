namespace RepoForge.Pipeline;

/// <summary>
/// Pipeline 节点契约。每个节点封装一个独立的操作单元。
/// </summary>
public interface IPipelineNode
{
    /// <summary>节点的显示名称，用于 Summary 树展示。</summary>
    string Name { get; }

    /// <summary>
    /// 节点执行入口。返回 <see cref="NodeResult"/> 表示成功或失败。
    /// 实现应在每步操作前检查 <see cref="PipelineContext.IsCancelled"/>。
    /// <paramref name="events"/> 由执行器注入，用于上报步骤状态；并行节点各自获得独立实例，无竞争。
    /// </summary>
    Task<NodeResult> ExecuteAsync(PipelineContext context, NodeExecutionEvents? events);
}
