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
}
