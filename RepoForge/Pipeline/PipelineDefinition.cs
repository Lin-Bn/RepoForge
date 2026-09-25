namespace RepoForge.Pipeline;

/// <summary>
/// Pipeline 定义：描述一次完整执行由哪些阶段组成。
/// 阶段按顺序串行执行；阶段内的节点根据各自的 <see cref="PipelineStage.ExecutionMode"/> 决定。
/// </summary>
public sealed class PipelineDefinition
{
    /// <summary>Pipeline 名称，用于 Summary 树中运行条目的标题。</summary>
    public string Name { get; }

    /// <summary>阶段列表（有序）。</summary>
    public IReadOnlyList<PipelineStage> Stages { get; }

    public PipelineDefinition(string name, IEnumerable<PipelineStage> stages)
    {
        Name = name;
        Stages = [.. stages];
    }
}
