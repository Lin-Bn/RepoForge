using System.Text.Json.Serialization;

namespace RepoForge.Pipeline;

/// <summary>
/// 执行模式：节点在同一阶段内如何运行。
/// </summary>
/// <remarks>
/// 以字符串落盘（settings.json / 模板里的执行设置）；旧版本写下的数字仍可读入。
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StageExecutionMode
{
    /// <summary>节点按序串行执行，任意节点失败则停止。</summary>
    Sequential,

    /// <summary>节点全部并发执行，等待所有完成。</summary>
    Parallel,

    /// <summary>并发执行，但最多同时运行 <see cref="PipelineStage.MaxParallelism"/> 个。</summary>
    ParallelBounded
}

/// <summary>
/// Pipeline 阶段：包含一组节点，可配置串/并行模式。
/// </summary>
public sealed class PipelineStage
{
    /// <summary>阶段名称，用于 Summary 树展示。</summary>
    public string Name { get; }

    /// <summary>该阶段内的节点列表（有序）。</summary>
    public IReadOnlyList<IPipelineNode> Nodes { get; }

    /// <summary>节点执行模式，默认串行。</summary>
    public StageExecutionMode ExecutionMode { get; init; } = StageExecutionMode.Sequential;

    /// <summary>当 <see cref="ExecutionMode"/> 为 <see cref="StageExecutionMode.ParallelBounded"/> 时生效，默认 4。</summary>
    public int MaxParallelism { get; init; } = 4;

    /// <summary>
    /// 当某节点失败时，是否继续执行其余节点（仅对并行模式有意义）。默认 false。
    /// <para>
    /// 注意：<see cref="StageExecutionMode.Parallel"/> 是无界并发——所有节点在第一次失败能被观察到之前
    /// 就已经全部启动了，因此该选项实际上只在 <see cref="StageExecutionMode.ParallelBounded"/>
    /// （以及串行）下能真正拦住后续节点。
    /// </para>
    /// </summary>
    public bool ContinueOnFailure { get; init; } = false;

    public PipelineStage(string name, IEnumerable<IPipelineNode> nodes)
    {
        Name = name;
        Nodes = [.. nodes];
    }
}
