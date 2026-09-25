using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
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

    public ObservableCollection<PipelineNodeModel> Nodes { get; } = [];
    public ObservableCollection<PipelineEdgeModel> Edges { get; } = [];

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
                RefreshConfigurationsForSelectedNode();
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
                    def => type.IsParameterVisible(config, def));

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

    private System.ComponentModel.PropertyChangedEventHandler? _nodePropertyChanged;

    private void RefreshConfigurationsForSelectedNode()
    {
        // Unsubscribe old
        if (_nodePropertyChanged != null && _selectedNode != null)
            _selectedNode.PropertyChanged -= _nodePropertyChanged;

        AvailableConfigurations.Clear();

        if (_selectedNode == null) return;

        // Subscribe to selected node's property changes
        _nodePropertyChanged = (s, e) =>
        {
            if (e.PropertyName == nameof(PipelineNodeModel.ProjectName)
                && _selectedNode is { Kind: PipelineNodeKind.MSBuild or PipelineNodeKind.Build }
                && _selectedNode.ProjectName is not null
                && File.Exists(_selectedNode.ProjectName))
            {
                LoadConfigurations(_selectedNode.ProjectName);
            }
        };
        _selectedNode.PropertyChanged += _nodePropertyChanged;

        // Initial load
        if (_selectedNode is { Kind: PipelineNodeKind.MSBuild or PipelineNodeKind.Build, ProjectName: not null }
            && File.Exists(_selectedNode.ProjectName))
        {
            LoadConfigurations(_selectedNode.ProjectName);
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

    /// <summary>工具箱条目：由已注册节点类型 + 未迁移节点的内置条目合并而成。</summary>
    public ObservableCollection<ToolboxItem> ToolboxItems { get; } = [];

    /// <summary>尚未迁移到 <c>INodeType</c> 的节点类型的内置工具箱条目。</summary>
    private static readonly ToolboxItem[] LegacyToolboxItems =
    [
        new() { Kind = PipelineNodeKind.Git,         Label = "Git",          Color = "#2196F3" },
        new() { Kind = PipelineNodeKind.GitCommit,   Label = "Git Commit",   Color = "#1976D2" },
        new() { Kind = PipelineNodeKind.GitTag,      Label = "Git Tag",      Color = "#1565C0" },
        new() { Kind = PipelineNodeKind.GitPush,     Label = "Git Push",     Color = "#0D47A1" },
        new() { Kind = PipelineNodeKind.Script,      Label = "Script",       Color = "#FF9800" },
        new() { Kind = PipelineNodeKind.VersionSave, Label = "Version Save", Color = "#9C27B0" },
        new() { Kind = PipelineNodeKind.VersionRead, Label = "Version Read", Color = "#7B1FA2" },
        new() { Kind = PipelineNodeKind.VersionBump, Label = "Version Bump", Color = "#6A1B9A" }
    ];

    /// <summary>注入节点类型目录并刷新工具箱（已迁移类型优先，未迁移类型回退到内置条目）。</summary>
    public void SetNodeTypes(NodeTypeCatalog catalog)
    {
        _nodeTypes = catalog;
        RefreshToolbox();
        RefreshParameterGroups();
    }

    private void RefreshToolbox()
    {
        ToolboxItems.Clear();

        if (_nodeTypes != null)
            foreach (var type in _nodeTypes.All)
                ToolboxItems.Add(new ToolboxItem
                {
                    Kind = type.Kind,
                    Label = type.DisplayName,
                    Color = type.Color
                });

        foreach (var legacy in LegacyToolboxItems)
            if (ToolboxItems.All(t => t.Kind != legacy.Kind))
                ToolboxItems.Add(legacy);
    }

    // ── Commands ──────────────────────────────────────────────────────────

    public ICommand? DeleteSelectedNodeCommand { get; set; }
    public ICommand? ClearCanvasCommand { get; set; }

    // ── MSBuild: Browse project & load configurations ─────────────────────

    public ObservableCollection<string> AvailableConfigurations { get; } = [];
    public ObservableCollection<string> AvailablePlatforms { get; } = ["Any CPU", "x64", "x86", "ARM64"];

    public void BrowseAndLoadProject()
    {
        if (_selectedNode == null) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select MSBuild Project",
            Filter = "Project files (*.csproj;*.sln;*.vbproj;*.fsproj;*.vcxproj)|*.csproj;*.sln;*.vbproj;*.fsproj;*.vcxproj|All files (*.*)|*.*"
        };

        if (dlg.ShowDialog() == true)
        {
            _selectedNode.ProjectName = dlg.FileName;
            _selectedNode.DisplayName = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
            LoadConfigurations(dlg.FileName);
        }
    }

    public void BrowseAndLoadScript()
    {
        if (_selectedNode == null) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Script File",
            Filter = "Script files (*.bat;*.cmd;*.ps1;*.py;*.sh;*.exe)|*.bat;*.cmd;*.ps1;*.py;*.sh;*.exe|All files (*.*)|*.*"
        };

        if (dlg.ShowDialog() == true)
        {
            _selectedNode.ScriptPath = dlg.FileName;
            _selectedNode.DisplayName = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
        }
    }

    public void BrowseVersionFile()
    {
        if (_selectedNode == null) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Version File",
            Filter = "Version files (*.h;*.json;*.cs;*.txt;*.md)|*.h;*.json;*.cs;*.txt;*.md|All files (*.*)|*.*"
        };

        if (dlg.ShowDialog() == true)
        {
            _selectedNode.VersionFilePath = dlg.FileName;
        }
    }

    public void LoadConfigurations(string projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath) || !File.Exists(projectPath)) return;

        var allConfigs = Services.ConfigurationReader.Read(projectPath);

        AvailableConfigurations.Clear();
        AvailablePlatforms.Clear();
        var cfgs = new HashSet<string>();
        var plats = new HashSet<string>();

        foreach (var entry in allConfigs)
        {
            var parts = entry.Split('|');
            if (parts.Length == 2)
            {
                cfgs.Add(parts[0].Trim());
                plats.Add(parts[1].Trim());
            }
            else
            {
                cfgs.Add(entry.Trim());
            }
        }

        foreach (var c in cfgs.OrderBy(x => x)) AvailableConfigurations.Add(c);
        foreach (var p in plats.OrderBy(x => x)) AvailablePlatforms.Add(p);

        if (AvailablePlatforms.Count == 0)
            foreach (var p in new[] { "Any CPU", "x64", "x86", "ARM64" })
                AvailablePlatforms.Add(p);

        // Auto-select first match for selected node
        if (_selectedNode != null)
        {
            if (AvailableConfigurations.Count > 0 && !AvailableConfigurations.Contains(_selectedNode.Configuration))
                _selectedNode.Configuration = AvailableConfigurations[0];
            if (AvailablePlatforms.Count > 0 && _selectedNode.Platform == null)
                _selectedNode.Platform = AvailablePlatforms[0];
        }
    }

    // ── Node operations ─────────────────────────────────────────────────────

    public PipelineNodeModel AddNode(PipelineNodeKind kind, double x, double y)
    {
        var node = new PipelineNodeModel
        {
            Kind = kind,
            DisplayName = DefaultName(kind),
            X = x,
            Y = y
        };

        // 已迁移节点：挂上由节点类型提供的默认配置（属性面板随之数据驱动）
        var nodeType = _nodeTypes?.GetByKind(kind);
        if (nodeType != null)
        {
            node.Config = nodeType.CreateDefaultConfig();
            node.DisplayName = nodeType.DisplayName;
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

    public List<List<PipelineNodeModel>> TopologicalStages()
    {
        if (Edges.Count == 0)
        {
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

        // Add any remaining nodes not connected by edges
        var remaining = Nodes.Where(n => !processed.Contains(n.Id)).ToList();
        if (remaining.Count > 0)
        {
            stages.Insert(0, remaining);
        }

        return stages;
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
            TemplateName = TemplateName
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
    }

    public string SerializeToJson()
    {
        return JsonSerializer.Serialize(ToModel(), new JsonSerializerOptions { WriteIndented = true });
    }

    public void DeserializeFromJson(string json)
    {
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
}
