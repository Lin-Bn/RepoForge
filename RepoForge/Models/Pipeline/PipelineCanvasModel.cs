using RepoForge.Pipeline;

namespace RepoForge.Models.Pipeline;

/// <summary>整个画布状态的可序列化快照。</summary>
public sealed class PipelineCanvasModel
{
    public List<PipelineNodeModel> Nodes { get; set; } = [];
    public List<PipelineEdgeModel> Edges { get; set; } = [];
    public double ViewportX { get; set; }
    public double ViewportY { get; set; }
    public double ViewportZoom { get; set; } = 1.0;
    public string TemplateName { get; set; } = string.Empty;

    /// <summary>模板级执行设置：每个拓扑层生成的阶段都按这一组值执行。</summary>
    public StageExecutionMode ExecutionMode { get; set; } = StageExecutionMode.Sequential;

    public int MaxParallelism { get; set; } = 4;

    public bool ContinueOnFailure { get; set; }
}
