using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RepoForge.Models.Pipeline;
using RepoForge.Pipeline;

namespace RepoForge.ViewModels.Pipeline;

public class PipelineCanvasViewModel : ViewModelBase
{
    public const double NodeW = 152;   // Grid width
    public const double NodeH = 82;    // Grid height
    public const double NodeBodyW = 140;
    public const double NodeBodyH = 70;
    public const double NodeMargin = 6;
    public double NodeCenterY => NodeH / 2;  // 41
    public double NodeOutputX => NodeW;      // 152 (right edge = output port X)

    private PipelineNodeModel? _selectedNode;
    private double _viewportX;
    private double _viewportY;
    private double _zoom = 1.0;
    private string _templateName = string.Empty;
    private StageExecutionMode _executionMode = StageExecutionMode.Sequential;
    private int _maxParallelism = 4;
    private bool _continueOnFailure;

    public ObservableCollection<PipelineNodeModel> Nodes { get; } = [];
    public ObservableCollection<PipelineEdgeModel> Edges { get; } = [];

    // ── 模板级执行设置（随模板保存/载入） ──────────────────────────────────

    /// <summary>每个拓扑层的执行模式。默认串行（与历史行为一致）。</summary>
    public StageExecutionMode ExecutionMode
    {
        get => _executionMode;
        set => SetField(ref _executionMode, value);
    }

    /// <summary>ParallelBounded 时的最大并发数。</summary>
    public int MaxParallelism
    {
        get => _maxParallelism;
        set => SetField(ref _maxParallelism, value > 0 ? value : 1);
    }

    /// <summary>某节点失败后是否继续执行同层其余节点。</summary>
    public bool ContinueOnFailure
    {
        get => _continueOnFailure;
        set => SetField(ref _continueOnFailure, value);
    }

    public IReadOnlyList<StageExecutionMode> AvailableExecutionModes { get; } =
        [StageExecutionMode.Sequential, StageExecutionMode.Parallel, StageExecutionMode.ParallelBounded];

    public PipelineNodeModel? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (_selectedNode != value)
            {
                if (_selectedNode != null) _selectedNode.IsSelected = false;
                _selectedNode = value;
                if (_selectedNode != null) _selectedNode.IsSelected = true;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelection));
                RefreshParameterGroups();
            }
        }
    }

    // ── 数据驱动参数面板（已迁移节点） ──────────────────────────────────────

    /// <summary>当前选中节点的参数分组（数据驱动属性面板的内容）。</summary>
    public ObservableCollection<ParameterGroupViewModel> SelectedParameterGroups { get; } = [];

    /// <summary>当前选中节点是否由节点类型驱动。</summary>
    public bool HasDataDrivenParams => _selectedNode?.Config != null;

    private void RefreshParameterGroups()
    {
        SelectedParameterGroups.Clear();

        var config = _selectedNode?.Config;
        var type = config == null ? null : _nodeTypes?.Get(config.NodeTypeId);
        if (config != null && type != null)
            foreach (var group in type.ParameterGroups)
            {
                var groupVm = new ParameterGroupViewModel(
                    group, config,
                    def => type.GetOptions(config, def),
                    def => type.IsParameterVisible(config, def),
                    def => type.GetOptionsAsync(config, def));

                // 面板级联动：任一参数写入后刷新**所有**分组的动态选项与可见性
                //（例如 Target 位于 "Build Options" 组，却决定 "Project" 组参数的显示与否）
                foreach (var parameter in groupVm.Parameters)
                    parameter.ValueCommitted = _ => OnParameterCommitted();

                SelectedParameterGroups.Add(groupVm);
            }

        OnPropertyChanged(nameof(HasDataDrivenParams));
    }

    /// <summary>
    /// 参数写入后的宿主联动：先刷新跨分组的动态选项 / 可见性，再同步画布节点标题。
    /// </summary>
    private void OnParameterCommitted()
    {
        RefreshParameterDynamicState();
        ApplyDerivedNodeTitle();
    }

    /// <summary>
    /// 已迁移节点：用节点类型按当前配置推导的标题更新画布节点名
    ///（例如选定工程后 MSBuild 节点显示为工程文件名）。
    /// 推导结果为 <c>null</c> / 空白时保持原标题，以免覆盖模板中已保存的标题。
    /// </summary>
    private void ApplyDerivedNodeTitle()
    {
        var node = _selectedNode;
        var config = node?.Config;
        if (node == null || config == null) return;

        var title = _nodeTypes?.Get(config.NodeTypeId)?.GetNodeTitle(config);
        if (!string.IsNullOrWhiteSpace(title))
            node.DisplayName = title;
    }

    private bool _refreshingParameterState;

    /// <summary>跨分组刷新参数的动态选项与可见性（带重入保护）。</summary>
    private void RefreshParameterDynamicState()
    {
        if (_refreshingParameterState) return;
        _refreshingParameterState = true;
        try
        {
            foreach (var group in SelectedParameterGroups)
                group.RefreshOptions();
        }
        finally
        {
            _refreshingParameterState = false;
        }
    }

    public bool HasSelection => _selectedNode != null;

    public double ViewportX
    {
        get => _viewportX;
        set { SetField(ref _viewportX, value); OnPropertyChanged(nameof(ViewportTransform)); }
    }

    public double ViewportY
    {
        get => _viewportY;
        set { SetField(ref _viewportY, value); OnPropertyChanged(nameof(ViewportTransform)); }
    }

    public double Zoom
    {
        get => _zoom;
        set
        {
            if (SetField(ref _zoom, Math.Clamp(value, 0.2, 3.0)))
                OnPropertyChanged(nameof(ViewportTransform));
        }
    }

    public string TemplateName
    {
        get => _templateName;
        set => SetField(ref _templateName, value);
    }

    public string ViewportTransform => $"translate({ViewportX:F1},{ViewportY:F1}) scale({Zoom:F2})";

    // ── Toolbox ──────────────────────────────────────────────────────────────

    private NodeTypeCatalog? _nodeTypes;

    /// <summary>工具箱条目：完全由已注册的节点类型驱动。</summary>
    public ObservableCollection<ToolboxItem> ToolboxItems { get; } = [];

    /// <summary>注入节点类型目录并刷新工具箱。</summary>
    public void SetNodeTypes(NodeTypeCatalog catalog)
    {
        _nodeTypes = catalog;
        RefreshToolbox();
        RefreshParameterGroups();
    }

    private void RefreshToolbox()
    {
        ToolboxItems.Clear();

        if (_nodeTypes == null) return;

        foreach (var type in _nodeTypes.All)
            ToolboxItems.Add(new ToolboxItem
            {
                Kind = type.Kind,
                Label = type.DisplayName,
                Color = type.Color,
                Background = Lighten(type.Color)
            });
    }

    // ── Commands ──────────────────────────────────────────────────────────

    // ── Node operations ─────────────────────────────────────────────────────

    public PipelineNodeModel AddNode(PipelineNodeKind kind, double x, double y)
    {
        var node = new PipelineNodeModel
        {
            Kind = kind,
            DisplayName = DefaultName(kind),
            Color = ColorForKind(kind),
            X = x,
            Y = y
        };

        // 已迁移节点：挂上由节点类型提供的默认配置（属性面板随之数据驱动）
        var nodeType = _nodeTypes?.GetByKind(kind);
        if (nodeType != null)
        {
            node.Config = nodeType.CreateDefaultConfig();
            node.DisplayName = nodeType.DisplayName;
            node.Color = nodeType.Color;
        }

        Nodes.Add(node);
        SelectedNode = node;
        return node;
    }

    public void MoveNode(string nodeId, double x, double y)
    {
        var node = FindNode(nodeId);
        if (node == null) return;
        node.X = Math.Max(0, x);
        node.Y = Math.Max(0, y);
    }

    public PipelineEdgeModel? Connect(string sourceId, string targetId)
    {
        if (sourceId == targetId) return null;
        if (Edges.Any(e => e.SourceNodeId == sourceId && e.TargetNodeId == targetId)) return null;
        if (WouldCreateCycle(sourceId, targetId)) return null;

        var edge = new PipelineEdgeModel { SourceNodeId = sourceId, TargetNodeId = targetId };
        Edges.Add(edge);
        return edge;
    }

    public void DeleteSelected()
    {
        if (_selectedNode == null) return;
        var id = _selectedNode.Id;
        Edges.Where(e => e.SourceNodeId == id || e.TargetNodeId == id)
            .ToList().ForEach(e => Edges.Remove(e));
        Nodes.Remove(_selectedNode);
        SelectedNode = null;
    }

    public void DeleteEdge(string edgeId)
    {
        var edge = Edges.FirstOrDefault(e => e.Id == edgeId);
        if (edge != null) Edges.Remove(edge);
    }

    public void ClearAll()
    {
        Edges.Clear();
        Nodes.Clear();
        SelectedNode = null;
    }

    // ── Topological order from edges ────────────────────────────────────────

    public List<List<PipelineNodeModel>> TopologicalStages() => TopologicalStages(out _);

    /// <summary>
    /// 按连线做拓扑分层。
    /// <paramref name="unordered"/> 返回**因循环依赖（或依赖了环中节点）而无法排序**的节点。
    /// </summary>
    /// <remarks>
    /// 旧实现把这类节点当作「没连线」直接插到第 0 阶段，会让它们先于自己的依赖执行；
    /// 现在交给调用方明确报错，绝不静默改变执行顺序。
    /// </remarks>
    public List<List<PipelineNodeModel>> TopologicalStages(out List<PipelineNodeModel> unordered)
    {
        if (Edges.Count == 0)
        {
            unordered = [];
            return Nodes.Count > 0
                ? [Nodes.ToList()]
                : [];
        }

        var inDegree = Nodes.ToDictionary(n => n.Id, _ => 0);
        var adj = Nodes.ToDictionary(n => n.Id, _ => new List<string>());

        foreach (var e in Edges)
        {
            if (!adj.ContainsKey(e.SourceNodeId) || !inDegree.ContainsKey(e.TargetNodeId))
                continue;
            adj[e.SourceNodeId].Add(e.TargetNodeId);
            inDegree[e.TargetNodeId]++;
        }

        var nodeMap = Nodes.ToDictionary(n => n.Id);
        var stages = new List<List<PipelineNodeModel>>();

        // Kahn-based wave grouping
        var queue = new Queue<string>(inDegree.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        var processed = new HashSet<string>();

        while (queue.Count > 0)
        {
            var wave = new List<PipelineNodeModel>();
            var nextQueue = new Queue<string>();
            while (queue.TryDequeue(out var id))
            {
                processed.Add(id);
                nodeMap.TryGetValue(id, out var node);
                if (node != null) wave.Add(node);

                if (adj.TryGetValue(id, out var deps))
                {
                    foreach (var dep in deps)
                    {
                        if (--inDegree[dep] == 0)
                            nextQueue.Enqueue(dep);
                    }
                }
            }
            if (wave.Count > 0) stages.Add(wave);
            queue = nextQueue;
        }

        // 未被 Kahn 处理到的节点 = 存在循环依赖（或其上游有环）—— 位置无法确定，不得当成「无连线」前置
        unordered = Nodes.Where(n => !processed.Contains(n.Id)).ToList();

        return stages;
    }

    /// <summary>从指定节点出发（含自身）沿连线可达的全部节点 Id。</summary>
    public HashSet<string> DownstreamNodeIds(string startNodeId)
    {
        var reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        queue.Enqueue(startNodeId);

        while (queue.TryDequeue(out var id))
        {
            if (!reached.Add(id)) continue;
            foreach (var edge in Edges.Where(e =>
                         string.Equals(e.SourceNodeId, id, StringComparison.OrdinalIgnoreCase)))
                queue.Enqueue(edge.TargetNodeId);
        }

        return reached;
    }

    /// <summary>
    /// 按拓扑分层；给定 <paramref name="startNodeId"/> 时只保留该节点及其下游（部分运行）。
    /// 空阶段会被剔除，避免把"只跑选中"变成一堆空阶段。
    /// </summary>
    public List<List<PipelineNodeModel>> TopologicalStagesFor(string? startNodeId, out List<PipelineNodeModel> unordered)
    {
        var stages = TopologicalStages(out unordered);
        if (string.IsNullOrWhiteSpace(startNodeId)) return stages;

        var keep = DownstreamNodeIds(startNodeId);
        return [.. stages
            .Select(stage => stage.Where(n => keep.Contains(n.Id)).ToList())
            .Where(stage => stage.Count > 0)];
    }

    // ── Serialization ───────────────────────────────────────────────────────

    public PipelineCanvasModel ToModel()
    {
        return new PipelineCanvasModel
        {
            Nodes = Nodes.Select(n => n.Clone()).ToList(),
            Edges = Edges.ToList(),
            ViewportX = ViewportX,
            ViewportY = ViewportY,
            ViewportZoom = Zoom,
            TemplateName = TemplateName,
            ExecutionMode = ExecutionMode,
            MaxParallelism = MaxParallelism,
            ContinueOnFailure = ContinueOnFailure
        };
    }

    public void FromModel(PipelineCanvasModel model)
    {
        ClearAll();
        foreach (var n in model.Nodes) Nodes.Add(n.Clone());
        foreach (var e in model.Edges) Edges.Add(new PipelineEdgeModel { Id = e.Id, SourceNodeId = e.SourceNodeId, TargetNodeId = e.TargetNodeId });
        ViewportX = model.ViewportX;
        ViewportY = model.ViewportY;
        Zoom = model.ViewportZoom;
        TemplateName = model.TemplateName;
        ExecutionMode = model.ExecutionMode;
        MaxParallelism = model.MaxParallelism;
        ContinueOnFailure = model.ContinueOnFailure;

        // 旧模板（扁平字段、无 Config）自动升级为 Config 驱动；未迁移的 Kind 保持原样
        LegacyNodeUpgrader.UpgradeAll(Nodes, _nodeTypes);
        foreach (var node in Nodes)
            node.Color = ResolveColor(node);
    }

    public string SerializeToJson()
    {
        return JsonSerializer.Serialize(ToModel(), new JsonSerializerOptions { WriteIndented = true });
    }

    public void DeserializeFromJson(string json)
    {
        // 先确认确实是流水线模板 **再** 动现有画布 ——
        // 否则载入一个普通 JSON（projects.json 等）会把用户未保存的画布静默清空
        using (var probe = JsonDocument.Parse(json))
        {
            if (probe.RootElement.ValueKind != JsonValueKind.Object ||
                !probe.RootElement.TryGetProperty("Nodes", out var nodes) ||
                nodes.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("不是有效的流水线模板（缺少 Nodes 数组）。");
            }
        }

        var model = JsonSerializer.Deserialize<PipelineCanvasModel>(json);
        if (model != null) FromModel(model);
    }

    // ── Internals ───────────────────────────────────────────────────────────

    private PipelineNodeModel? FindNode(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    private bool WouldCreateCycle(string fromId, string toId)
    {
        // BFS from toId — if we can reach fromId, adding fromId→toId creates cycle
        var visited = new HashSet<string>();
        var queue = new Queue<string>();
        visited.Add(toId);
        queue.Enqueue(toId);
        while (queue.TryDequeue(out var cur))
        {
            if (cur == fromId) return true;
            foreach (var e in Edges.Where(e => e.SourceNodeId == cur))
            {
                if (visited.Add(e.TargetNodeId))
                    queue.Enqueue(e.TargetNodeId);
            }
        }
        return false;
    }

    private static string DefaultName(PipelineNodeKind kind) => kind switch
    {
        PipelineNodeKind.MSBuild    => "MSBuild",
        PipelineNodeKind.Git        => "Git",
        PipelineNodeKind.GitPull    => "Git Pull",
        PipelineNodeKind.GitFetch   => "Git Fetch",
        PipelineNodeKind.GitCommit  => "Git Commit",
        PipelineNodeKind.GitTag     => "Git Tag",
        PipelineNodeKind.GitPush    => "Git Push",
        PipelineNodeKind.Script     => "Script",
        PipelineNodeKind.VersionSave => "Version Save",
        PipelineNodeKind.VersionRead => "Version Read",
        PipelineNodeKind.VersionBump => "Version Bump",
        _ => "Node"
    };

    /// <summary>已迁移节点用类型元数据；旧节点按 Kind 回退。</summary>
    private string ResolveColor(PipelineNodeModel node)
        => _nodeTypes?.Get(node.Config?.NodeTypeId)?.Color ?? ColorForKind(node.Kind);

    private static string ColorForKind(PipelineNodeKind kind) => kind switch
    {
        PipelineNodeKind.MSBuild => "#4CAF50",
        PipelineNodeKind.Git or PipelineNodeKind.GitPull => "#2196F3",
        PipelineNodeKind.GitFetch or PipelineNodeKind.GitTag => "#1565C0",
        PipelineNodeKind.GitCommit => "#1976D2",
        PipelineNodeKind.GitPush => "#0D47A1",
        PipelineNodeKind.Script => "#FF9800",
        PipelineNodeKind.Version => "#9C27B0",
        PipelineNodeKind.VersionRead => "#7B1FA2",
        PipelineNodeKind.VersionBump => "#6A1B9A",
        _ => "#4CAF50"
    };

    /// <summary>把颜色向白色混合，供工具箱浅色背景使用；解析失败时回退中性灰。</summary>
    private static string Lighten(string color, double whiteRatio = 0.72)
    {
        try
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
            var c = brush.Color;
            byte Mix(byte value) => (byte)(value + (255 - value) * whiteRatio);
            return $"#{Mix(c.R):X2}{Mix(c.G):X2}{Mix(c.B):X2}";
        }
        catch
        {
            return "#EEEEEE";
        }
    }
}
